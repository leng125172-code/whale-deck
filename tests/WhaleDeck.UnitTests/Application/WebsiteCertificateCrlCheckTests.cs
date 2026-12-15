using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

[CollectionDefinition("Website CRL resource bounds", DisableParallelization = true)]
public sealed class WebsiteCertificateCrlResourceBudget;

[Collection("Website CRL resource bounds")]
public sealed class WebsiteCertificateCrlCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private static WebsiteCertificateCrlResult Check(Fixture fixture, byte[] crl) =>
        new WebsiteCertificateCrlCheck(new Clock()).Check(crl, fixture.Leaf, fixture.Root);

    [Theory]
    [InlineData(false, "SHA256")][InlineData(false, "SHA384")][InlineData(false, "SHA512")]
    [InlineData(true, "SHA256")][InlineData(true, "SHA384")][InlineData(true, "SHA512")]
    public void FreshCompleteIssuerListsAreVerifiedWithRealSignatures(bool rsa, string hash)
    {
        using var fixture = new Fixture(rsa, new(hash)); var crl = fixture.List(); var result = Check(fixture, crl);
        Assert.Equal("NotListed", result.Status); Assert.Null(result.ErrorCode);
        Assert.Equal(Now.AddHours(-1), result.ThisUpdateUtc); Assert.Equal(Now.AddHours(1), result.NextUpdateUtc);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(crl)), result.CrlSha256);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void AListedHighBitSerialIsRevokedAndAnotherSerialDoesNotMatch(bool rsa)
    {
        using var fixture = new Fixture(rsa); var crl = fixture.List(revoked: true);
        Assert.Equal("Revoked", Check(fixture, crl).Status);
        var builder = new CertificateRevocationListBuilder();
        builder.AddEntry(new byte[] { 0x00, 0x80, 0x00, 0x12 }, Now.AddMinutes(-90));
        Assert.Equal("NotListed", Check(fixture, fixture.Build(builder)).Status);
    }

    [Fact]
    public void VerificationNeedsOnlyPublicCertificatesAndDoesNotChangeInput()
    {
        using var fixture = new Fixture(); var crl = fixture.List(revoked: true); var copy = crl.ToArray();
        using var root = X509CertificateLoader.LoadCertificate(fixture.Root.RawData);
        using var leaf = X509CertificateLoader.LoadCertificate(fixture.Leaf.RawData);
        Assert.False(root.HasPrivateKey); Assert.False(leaf.HasPrivateKey);
        Assert.Equal("Revoked", new WebsiteCertificateCrlCheck(new Clock()).Check(crl, leaf, root).Status);
        Assert.Equal(copy, crl);
    }

    [Fact]
    public void ASignatureBitFlipNeverBecomesANotListedResult()
    {
        using var fixture = new Fixture(); var crl = fixture.List(); crl[^1] ^= 1;
        Unknown(Check(fixture, crl), "CRL_SIGNATURE_INVALID");
    }

    [Fact]
    public void SameIssuerNameWithAnotherKeyCannotValidateTheTargetOrTheList()
    {
        using var fixture = new Fixture(); using var other = new Fixture();
        Unknown(new WebsiteCertificateCrlCheck(new Clock()).Check(fixture.List(), fixture.Leaf, other.Root), "CRL_SIGNATURE_INVALID");
        Unknown(Check(fixture, other.List()), "CRL_SIGNATURE_INVALID");
    }

    [Fact]
    public void ATargetWithATamperedSignatureIsNotCheckedAgainstAnotherwiseValidList()
    {
        using var fixture = new Fixture(); var der = fixture.Leaf.RawData; der[^1] ^= 1;
        using var leaf = X509CertificateLoader.LoadCertificate(der);
        Unknown(new WebsiteCertificateCrlCheck(new Clock()).Check(fixture.List(), leaf, fixture.Root), "CRL_SIGNATURE_INVALID");
    }

    [Theory]
    [InlineData("expired")][InlineData("expires-now")][InlineData("future")][InlineData("reversed")][InlineData("missing-next")]
    public void UnusableOrMissingUpdateTimesReturnUnknown(string variant)
    {
        using var fixture = new Fixture(); var crl = fixture.List();
        crl = fixture.Rewrite(crl, parts => variant switch
        {
            "expired" => Replace(parts, 4, Time(Now.AddSeconds(-1))),
            "expires-now" => Replace(parts, 4, Time(Now)),
            "future" => Replace(parts, 3, Time(Now.AddSeconds(1))),
            "reversed" => Replace(parts, 4, Time(Now.AddHours(-2))),
            _ => parts.Where((_, index) => index != 4).ToArray()
        });
        Unknown(Check(fixture, crl), "CRL_TIME_INVALID");
    }

    [Theory]
    [InlineData("2.5.29.27", true)][InlineData("2.5.29.27", false)]
    [InlineData("2.5.29.28", true)][InlineData("2.5.29.28", false)]
    [InlineData("2.5.29.46", false)][InlineData("1.2.3.4", true)]
    public void DeltaPartitionIndirectAndUnknownCriticalListsCannotEstablishAbsence(string oid, bool critical)
    {
        using var fixture = new Fixture();
        var crl = fixture.RewriteExtensions(fixture.List(), values => [.. values, Extension(oid, new byte[] { 5, 0 }, critical)]);
        Assert.Equal("Unknown", Check(fixture, crl).Status);
    }

    private const string Point = "http://issuer.example/shard/41.crl";

    private static byte[] Scope(string? uri, params int[] flags)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.PushSequence();
        if (uri is not null)
        {
            var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            writer.PushSequence(tag);
            writer.PushSequence(tag);
            writer.WriteCharacterString(UniversalTagNumber.IA5String, uri, new Asn1Tag(TagClass.ContextSpecific, 6));
            writer.PopSequence(tag);
            writer.PopSequence(tag);
        }
        foreach (var flag in flags)
            writer.WriteBoolean(true, new Asn1Tag(TagClass.ContextSpecific, flag));
        writer.PopSequence();
        return writer.Encode();
    }

    [Theory]
    [InlineData(false, false)][InlineData(false, true)]
    [InlineData(true, false)][InlineData(true, true)]
    public void SignedScopeMustApplyForBothRevocationAndAbsence(bool ca, bool listed)
    {
        using var fixture = new Fixture(ca: ca, points: [Point]);
        var list = fixture.List(listed);
        var flag = ca ? 2 : 1;
        foreach (var scope in new[] { Scope(Point, flag), Scope(null, flag), Scope(Point) })
        {
            var crl = fixture.RewriteExtensions(list, values => [.. values, Extension("2.5.29.28", scope, true)]);
            Assert.Equal(listed ? "Revoked" : "NotListed", Check(fixture, crl).Status);
        }
        foreach (var scope in new[] { Scope(null), Scope(Point, ca ? 1 : 2), Scope(Point, 1, 2),
            Scope(Point, 3), Scope(null, 4), Scope(null, 5), Scope(Point, flag, 4),
            Scope("http://issuer.example/shard/42.crl", flag), Scope("http://issuer.example/shard/./41.crl") })
        {
            var crl = fixture.RewriteExtensions(list, values => [.. values, Extension("2.5.29.28", scope, true)]);
            Unknown(Check(fixture, crl), "CRL_SCOPE_UNSUPPORTED");
        }
        var noncritical = fixture.RewriteExtensions(list, values => [.. values, Extension("2.5.29.28", Scope(Point), false)]);
        Unknown(Check(fixture, noncritical), "CRL_SCOPE_UNSUPPORTED");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void NamedShardRequiresASingleCertificateDistributionPoint(bool multiple)
    {
        using var fixture = new Fixture(points: multiple ? [Point, "https://issuer.example/other"] : null);
        var crl = fixture.RewriteExtensions(fixture.List(), values => [.. values, Extension("2.5.29.28", Scope(Point, 1), true)]);
        Unknown(Check(fixture, crl), "CRL_SCOPE_UNSUPPORTED");
    }

    [Fact]
    public void UnknownNoncriticalExtensionsDoNotChangeACompleteList()
    {
        using var fixture = new Fixture();
        var crl = fixture.RewriteExtensions(fixture.List(), values => [.. values, Extension("1.2.3.4", new byte[] { 5, 0 })]);
        Assert.Equal("NotListed", Check(fixture, crl).Status);
    }

    [Theory]
    [InlineData("missing-authority")][InlineData("missing-number")][InlineData("duplicate")][InlineData("wrong-authority")]
    public void RequiredAndUniqueIssuerExtensionsAreEnforced(string variant)
    {
        using var fixture = new Fixture();
        var crl = fixture.RewriteExtensions(fixture.List(), values => variant switch
        {
            "missing-authority" => values.Where(value => Oid(value) != "2.5.29.35").ToArray(),
            "missing-number" => values.Where(value => Oid(value) != "2.5.29.20").ToArray(),
            "duplicate" => [.. values, values[0]],
            _ => values.Select(value => Oid(value) == "2.5.29.35" ? Extension("2.5.29.35", Authority()) : value).ToArray()
        });
        Assert.Equal("Unknown", Check(fixture, crl).Status);
    }

    [Fact]
    public void InnerAndOuterAlgorithmsMustMatchEvenWhenTheOuterSignatureIsValid()
    {
        using var fixture = new Fixture();
        var algorithm = new AsnWriter(AsnEncodingRules.DER); algorithm.PushSequence(); algorithm.WriteObjectIdentifier("1.2.840.10045.4.3.3"); algorithm.PopSequence();
        var crl = fixture.Rewrite(fixture.List(), parts => Replace(parts, 1, algorithm.Encode()));
        Unknown(Check(fixture, crl), "CRL_ALGORITHM_MISMATCH");
    }

    [Fact]
    public void RevokedEntriesCannotContainFutureDatesOrDuplicateSerials()
    {
        using var fixture = new Fixture(); var crl = fixture.List(revoked: true);
        var duplicate = fixture.Rewrite(crl, parts =>
        {
            var entries = new AsnReader(parts[5], AsnEncodingRules.DER).ReadSequence(); var entry = entries.ReadEncodedValue();
            var writer = new AsnWriter(AsnEncodingRules.DER); writer.PushSequence(); writer.WriteEncodedValue(entry.Span); writer.WriteEncodedValue(entry.Span); writer.PopSequence();
            return Replace(parts, 5, writer.Encode());
        });
        Unknown(Check(fixture, duplicate), "CRL_DUPLICATE_SERIAL");
        var builder = new CertificateRevocationListBuilder(); builder.AddEntry(fixture.Leaf, Now.AddMinutes(1));
        Unknown(Check(fixture, fixture.Build(builder)), "CRL_ENTRY_TIME_INVALID");
    }

    [Fact]
    public void RemoveFromCrlAndIndirectEntryExtensionsCannotBecomeNotListed()
    {
        using var fixture = new Fixture(); var crl = fixture.List(revoked: true);
        foreach (var extension in new[] { Extension("2.5.29.29", new byte[] { 0x30, 0 }), Extension("2.5.29.21", new byte[] { 0x0a, 1, 8 }) })
        {
            var rewritten = fixture.Rewrite(crl, parts =>
            {
                var entries = new AsnReader(parts[5], AsnEncodingRules.DER).ReadSequence().ReadSequence();
                var serial = entries.ReadEncodedValue(); var time = entries.ReadEncodedValue();
                var writer = new AsnWriter(AsnEncodingRules.DER); writer.PushSequence(); writer.PushSequence();
                writer.WriteEncodedValue(serial.Span); writer.WriteEncodedValue(time.Span); writer.PushSequence(); writer.WriteEncodedValue(extension); writer.PopSequence();
                writer.PopSequence(); writer.PopSequence(); return Replace(parts, 5, writer.Encode());
            });
            Assert.Equal("Unknown", Check(fixture, rewritten).Status);
        }
    }

    [Fact]
    public void MalformedTrailingOversizedAndCancelledInputsDoNotProduceAReport()
    {
        using var fixture = new Fixture(); var checker = new WebsiteCertificateCrlCheck(new Clock());
        foreach (var bytes in new[] { Array.Empty<byte>(), new byte[] { 0x30, 0 }, fixture.List()[..^1], [.. fixture.List(), 0], new byte[WebsiteCertificateCrlCheck.MaximumBytes + 1] })
            Assert.Equal("Unknown", Check(fixture, bytes).Status);
        using var stop = new CancellationTokenSource(); stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => checker.Check(fixture.List(), fixture.Leaf, fixture.Root, stop.Token));
    }

    [Theory]
    [InlineData(false, X509KeyUsageFlags.KeyCertSign)]
    [InlineData(true, X509KeyUsageFlags.KeyCertSign)]
    [InlineData(true, X509KeyUsageFlags.CrlSign)]
    public void IssuerMustBeACaAllowedToSignCertificatesAndLists(bool ca, X509KeyUsageFlags usage)
    {
        using var fixture = new Fixture(); using var key = fixture.Root.GetECDsaPrivateKey();
        var request = new CertificateRequest(fixture.Root.SubjectName, key!, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        using var issuer = request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        Unknown(new WebsiteCertificateCrlCheck(new Clock()).Check(fixture.List(), fixture.Leaf, issuer), "CRL_ISSUER_USAGE_INVALID");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ExpiredOrFutureIssuerCannotAuthorizeAList(bool future)
    {
        using var fixture = new Fixture(); using var key = fixture.Root.GetECDsaPrivateKey();
        var request = new CertificateRequest(fixture.Root.SubjectName, key!, HashAlgorithmName.SHA256);
        using var issuer = request.CreateSelfSigned(future ? Now.AddDays(1) : Now.AddDays(-2), future ? Now.AddDays(2) : Now.AddDays(-1));
        Unknown(new WebsiteCertificateCrlCheck(new Clock()).Check(fixture.List(), fixture.Leaf, issuer), "CRL_ISSUER_TIME_INVALID");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void EntryLimitAcceptsTheBoundaryAndRefusesOneMoreEntry(bool exceeds)
    {
        using var fixture = new Fixture();
        var crl = fixture.Rewrite(fixture.List(), parts =>
        {
            var entries = new AsnWriter(AsnEncodingRules.DER); entries.PushSequence();
            for (var index = 1; index <= WebsiteCertificateCrlCheck.MaximumEntries + (exceeds ? 1 : 0); index++)
            {
                entries.PushSequence(); entries.WriteInteger(index); entries.WriteUtcTime(Now.AddHours(-2)); entries.PopSequence();
            }
            entries.PopSequence(); return [.. parts[..5], entries.Encode(), parts[5]];
        });
        Assert.True(crl.Length < WebsiteCertificateCrlCheck.MaximumBytes);
        if (exceeds) Unknown(Check(fixture, crl), "CRL_ENTRY_LIMIT");
        else Assert.Equal("NotListed", Check(fixture, crl).Status);
    }

    [Fact]
    public void ExtensionLimitIsEnforcedBeforeReadingMoreUnrecognizedValues()
    {
        using var fixture = new Fixture();
        var crl = fixture.RewriteExtensions(fixture.List(), values =>
            [.. values, .. Enumerable.Range(1, 64).Select(index => Extension($"1.2.3.{index}", new byte[] { 5, 0 }))]);
        Unknown(Check(fixture, crl), "CRL_EXTENSION_LIMIT");
    }

    [Theory]
    [InlineData("zero")][InlineData("negative")][InlineData("oversized")]
    public void InvalidSerialsNeverProduceACleanAbsence(string kind)
    {
        using var fixture = new Fixture();
        var crl = fixture.Rewrite(fixture.List(), parts =>
        {
            var entries = new AsnWriter(AsnEncodingRules.DER); entries.PushSequence(); entries.PushSequence();
            if (kind == "zero") entries.WriteInteger(0);
            else if (kind == "negative") entries.WriteInteger(-1);
            else entries.WriteInteger(new System.Numerics.BigInteger(Enumerable.Repeat((byte)1, 21).ToArray(), isUnsigned: true));
            entries.WriteUtcTime(Now.AddHours(-2)); entries.PopSequence(); entries.PopSequence();
            return [.. parts[..5], entries.Encode(), parts[5]];
        });
        Unknown(Check(fixture, crl), "CRL_SERIAL_INVALID");
    }

    [Theory]
    [InlineData("negative")][InlineData("oversized")]
    public void CrlNumbersMustBeBoundedNonnegativeIntegers(string kind)
    {
        using var fixture = new Fixture(); var writer = new AsnWriter(AsnEncodingRules.DER);
        writer.WriteInteger(kind == "negative" ? -1 : new System.Numerics.BigInteger(Enumerable.Repeat((byte)1, 21).ToArray(), isUnsigned: true));
        var crl = fixture.RewriteExtensions(fixture.List(), values => values.Select(value => Oid(value) == "2.5.29.20" ? Extension("2.5.29.20", writer.Encode()) : value).ToArray());
        Unknown(Check(fixture, crl), "CRL_NUMBER_INVALID");
    }

    [Fact]
    public void ValidRsaPssListsRemainUnknownUntilThatAlgorithmIsSupported()
    {
        using var fixture = new Fixture(rsa: true); var builder = new CertificateRevocationListBuilder();
        var crl = builder.Build(fixture.Root, 1, Now.AddHours(1), HashAlgorithmName.SHA256, RSASignaturePadding.Pss, Now.AddHours(-1));
        Unknown(Check(fixture, crl), "CRL_SIGNATURE_ALGORITHM_UNSUPPORTED");
    }

    [Theory]
    [InlineData(0)][InlineData(2)]
    public void OnlyTheSupportedV2ProfileCanEstablishAbsence(int version)
    {
        using var fixture = new Fixture(); var writer = new AsnWriter(AsnEncodingRules.DER); writer.WriteInteger(version);
        var crl = fixture.Rewrite(fixture.List(), parts => Replace(parts, 0, writer.Encode()));
        Unknown(Check(fixture, crl), "CRL_VERSION_UNSUPPORTED");
    }

    [Fact]
    public void ASignedListWithAnotherIssuerNameIsNotApplicable()
    {
        using var fixture = new Fixture();
        var crl = fixture.Rewrite(fixture.List(), parts => Replace(parts, 2, new X500DistinguishedName("CN=another issuer").RawData));
        Unknown(Check(fixture, crl), "CRL_ISSUER_MISMATCH");
    }

    [Fact]
    public void ATargetRequiringDeltaProcessingDoesNotUseACompleteListAlone()
    {
        using var fixture = new Fixture(); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rootKey = fixture.Root.GetECDsaPrivateKey();
        var request = new CertificateRequest("CN=delta.test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509Extension("2.5.29.46", new byte[] { 0x30, 0 }, false));
        using var target = request.Create(fixture.Root.SubjectName, X509SignatureGenerator.CreateForECDsa(rootKey!),
            Now.AddDays(-1), Now.AddDays(1), new byte[] { 1, 2, 3 });
        Unknown(new WebsiteCertificateCrlCheck(new Clock()).Check(fixture.List(), target, fixture.Root), "CRL_SCOPE_UNSUPPORTED");
    }

    private sealed class CancellingClock(CancellationTokenSource stop) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() { stop.Cancel(); return Now; }
    }
    [Fact]
    public void CancellationAfterTheCheckStartedPropagatesInsteadOfBecomingUnknown()
    {
        using var fixture = new Fixture(); using var stop = new CancellationTokenSource();
        var checker = new WebsiteCertificateCrlCheck(new CancellingClock(stop));
        Assert.Throws<OperationCanceledException>(() => checker.Check(fixture.List(), fixture.Leaf, fixture.Root, stop.Token));
    }

    private static void Unknown(WebsiteCertificateCrlResult result, string error)
    {
        Assert.Equal("Unknown", result.Status); Assert.Equal(error, result.ErrorCode);
        Assert.Null(result.ThisUpdateUtc); Assert.Null(result.NextUpdateUtc); Assert.Null(result.CrlSha256);
    }
    private static byte[][] Replace(byte[][] values, int index, byte[] value) => values.Select((item, i) => i == index ? value : item).ToArray();
    private static string Oid(byte[] value) => new AsnReader(value, AsnEncodingRules.DER).ReadSequence().ReadObjectIdentifier();
    private static byte[] Time(DateTimeOffset value) { var writer = new AsnWriter(AsnEncodingRules.DER); writer.WriteUtcTime(value); return writer.Encode(); }
    private static byte[] Authority()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER); writer.PushSequence(); writer.WriteOctetString(new byte[20], new Asn1Tag(TagClass.ContextSpecific, 0)); writer.PopSequence(); return writer.Encode();
    }
    private static byte[] Extension(string oid, byte[] value, bool critical = false)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER); writer.PushSequence(); writer.WriteObjectIdentifier(oid);
        if (critical) writer.WriteBoolean(true);
        writer.WriteOctetString(value); writer.PopSequence(); return writer.Encode();
    }

    private sealed class Fixture : IDisposable
    {
        internal X509Certificate2 Root { get; }
        internal X509Certificate2 Leaf { get; }
        private readonly HashAlgorithmName hash;
        private readonly bool rsa;
        internal Fixture(bool rsa = false, HashAlgorithmName hash = default, bool ca = false, string[]? points = null)
        {
            this.rsa = rsa; this.hash = hash.Name is null ? HashAlgorithmName.SHA256 : hash;
            using var rootRsa = rsa ? RSA.Create(2048) : null; using var rootEc = rsa ? null : ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = rsa ? new CertificateRequest("CN=CRL issuer", rootRsa!, this.hash, RSASignaturePadding.Pkcs1) : new CertificateRequest("CN=CRL issuer", rootEc!, this.hash);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            Root = request.CreateSelfSigned(Now.AddDays(-30), Now.AddDays(90));
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var leaf = new CertificateRequest("CN=crl-check.test", key, this.hash);
            leaf.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
            if (points is not null)
                leaf.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(points, false));
            var generator = rsa ? X509SignatureGenerator.CreateForRSA(rootRsa!, RSASignaturePadding.Pkcs1) : X509SignatureGenerator.CreateForECDsa(rootEc!);
            Leaf = leaf.Create(Root.SubjectName, generator, Now.AddDays(-1), Now.AddDays(30), new byte[] { 0x80, 0x00, 0x11 });
        }
        internal byte[] List(bool revoked = false)
        {
            var builder = new CertificateRevocationListBuilder();
            if (revoked) builder.AddEntry(Leaf, Now.AddMinutes(-90), X509RevocationReason.KeyCompromise);
            return Build(builder);
        }
        internal byte[] Build(CertificateRevocationListBuilder builder) =>
            builder.Build(Root, 1, Now.AddHours(1), hash, rsa ? RSASignaturePadding.Pkcs1 : null, Now.AddHours(-1));
        internal byte[] Rewrite(byte[] crl, Func<byte[][], byte[][]> change)
        {
            var reader = new AsnReader(crl, AsnEncodingRules.DER).ReadSequence();
            var body = new AsnReader(reader.ReadEncodedValue(), AsnEncodingRules.DER).ReadSequence(); var parts = new List<byte[]>();
            while (body.HasData) parts.Add(body.ReadEncodedValue().ToArray());
            var algorithm = reader.ReadEncodedValue(); var writer = new AsnWriter(AsnEncodingRules.DER); writer.PushSequence();
            foreach (var value in change(parts.ToArray())) writer.WriteEncodedValue(value);
            writer.PopSequence(); var data = writer.Encode();
            using var rsaKey = Root.GetRSAPrivateKey(); using var ecKey = Root.GetECDsaPrivateKey();
            var generator = rsa ? X509SignatureGenerator.CreateForRSA(rsaKey!, RSASignaturePadding.Pkcs1) : X509SignatureGenerator.CreateForECDsa(ecKey!);
            var signature = generator.SignData(data, hash);
            var signed = new AsnWriter(AsnEncodingRules.DER); signed.PushSequence(); signed.WriteEncodedValue(data); signed.WriteEncodedValue(algorithm.Span);
            signed.WriteBitString(signature); signed.PopSequence(); return signed.Encode();
        }
        internal byte[] RewriteExtensions(byte[] crl, Func<byte[][], byte[][]> change) => Rewrite(crl, parts =>
        {
            var wrapper = new AsnReader(parts[^1], AsnEncodingRules.DER).ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
            var values = wrapper.ReadSequence(); var items = new List<byte[]>(); while (values.HasData) items.Add(values.ReadEncodedValue().ToArray());
            var writer = new AsnWriter(AsnEncodingRules.DER); var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true); writer.PushSequence(tag); writer.PushSequence();
            foreach (var value in change(items.ToArray())) writer.WriteEncodedValue(value);
            writer.PopSequence(); writer.PopSequence(tag); return Replace(parts, parts.Length - 1, writer.Encode());
        });
        public void Dispose() { Leaf.Dispose(); Root.Dispose(); }
    }
}
