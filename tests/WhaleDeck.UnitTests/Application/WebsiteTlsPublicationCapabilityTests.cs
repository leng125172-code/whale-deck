using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteTlsPublicationCapabilityTests
{
    [Theory]
    [InlineData(103, false, false)]
    [InlineData(103, true, false)]
    [InlineData(104, false, false)]
    [InlineData(104, true, true)]
    public void CertificateStagingCapabilityAloneCannotQualifyForTlsPublication(uint minor, bool advertised, bool supported)
    {
        var capabilities = new CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = minor };
        capabilities.Capabilities.Add(WebsitePublicationBinding.Capability);
        capabilities.Capabilities.Add(WebsiteCertificateStageBinding.Capability);
        if (advertised) capabilities.Capabilities.Add(WebsiteTlsPublicationBinding.Capability);
        Assert.Equal(supported, WebsiteTlsPublicationBinding.IsSupported(capabilities));
    }

    [Fact]
    public void ACommittedTlsDispatchNeedsTheExplicitRuntimePolicy()
    {
        using var fixture = new WebsitePublicationCertificateStageTests.Fixture();
        Assert.Throws<InvalidOperationException>(() => WebsitePublicationDispatch.Create(fixture.Actor, fixture.Lease, fixture.Policy));
        var policy = new WebsitePublicationPolicy(fixture.Policy.Runtime, fixture.Policy.ProtectedListeners, supportsTls: true);
        var dispatch = WebsitePublicationDispatch.Create(fixture.Actor, fixture.Lease, policy);
        Assert.True(dispatch.RequiresTls); Assert.True(dispatch.RequiresCertificateStage);
        Assert.Equal(fixture.Create().Dispatch.TargetGeneration, dispatch.TargetGeneration);
        var wire = WhaleDeck.Infrastructure.Agent.WebsitePublicationWire.Request(dispatch);
        Assert.DoesNotContain("ciphertext", wire.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("delivery", wire.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
