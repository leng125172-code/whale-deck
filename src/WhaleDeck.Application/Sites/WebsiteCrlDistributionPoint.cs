using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace WhaleDeck.Application.Sites;

internal static class WebsiteCrlDistributionPoint
{
    // Accept full-name URI distribution points only. Reasons or cRLIssuer require separate scope handling.
    internal static Uri? Select(X509Certificate2 certificate, bool single = false)
    {
        var extension = certificate.Extensions["2.5.29.31"];
        if (extension is null || extension.RawData.Length > 16384 || certificate.Extensions["2.5.29.46"] is not null) return null;
        try
        {
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            var points = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            Uri? selected = null;
            var count = 0;
            while (points.HasData)
            {
                var point = points.ReadSequence();
                var name = point.ReadSequence(tag);
                var names = name.ReadSequence(tag);
                point.ThrowIfNotEmpty();
                name.ThrowIfNotEmpty();
                if (!names.HasData) return null;
                while (names.HasData)
                {
                    if (++count > 8) return null;
                    var text = names.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6));
                    if (text.Length > 2048 || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
                    if (uri.Scheme == "https" || selected is null && uri.Scheme == "http") selected = uri;
                }
            }
            return single && count != 1 ? null : selected;
        }
        catch (AsnContentException) { return null; }
    }
}
