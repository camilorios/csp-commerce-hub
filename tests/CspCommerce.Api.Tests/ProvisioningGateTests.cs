using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;

namespace CspCommerce.Api.Tests;

/// <summary>PROV-AUTO-01: the live-write safeguards shared by manual and automatic provisioning.</summary>
public sealed class ProvisioningGateTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static PartnerCenterOptions Options(PartnerCenterWriteMode mode = PartnerCenterWriteMode.Live, bool enabled = true,
        bool attested = true, bool auto = true, Guid? allowed = null) => new()
        {
            Enabled = enabled,
            Writes = new PartnerCenterWriteOptions
            {
                Mode = mode,
                TenantAllowlist = [(allowed ?? Tenant).ToString()],
                PartnerOnRecordAttestationAccepted = attested,
                AutoProvision = auto,
            },
        };

    [Fact]
    public void Live_AllowlistedAttested_IsAllowed_AndAutomatic()
    {
        Assert.Null(ProvisioningGate.CheckLive(Options(), Tenant));
        var readiness = ProvisioningGate.Readiness(Options(), Tenant);
        Assert.True(readiness.Automatic);
        Assert.Null(readiness.BlockedCode);
    }

    [Fact]
    public void EachMissingSafeguard_HasItsOwnCode()
    {
        Assert.Equal(ProvisioningErrorCodes.WriteDisabled, ProvisioningGate.CheckLive(Options(PartnerCenterWriteMode.Disabled), Tenant));
        Assert.Equal(ProvisioningErrorCodes.WriteDryRun, ProvisioningGate.CheckLive(Options(PartnerCenterWriteMode.DryRun), Tenant));
        Assert.Equal(ProvisioningErrorCodes.PartnerCenterDisabled, ProvisioningGate.CheckLive(Options(enabled: false), Tenant));
        Assert.Equal(ProvisioningErrorCodes.TenantNotLinked, ProvisioningGate.CheckLive(Options(), null));
        Assert.Equal(ProvisioningErrorCodes.TenantNotAllowed, ProvisioningGate.CheckLive(Options(allowed: Guid.NewGuid()), Tenant));
        Assert.Equal(ProvisioningErrorCodes.AttestationMissing, ProvisioningGate.CheckLive(Options(attested: false), Tenant));
    }

    [Fact]
    public void AutoProvisionOff_IsManualEvenWhenLiveIsAllowed()
    {
        var readiness = ProvisioningGate.Readiness(Options(auto: false), Tenant);
        Assert.True(readiness.LiveAllowed);
        Assert.False(readiness.Automatic);
        Assert.Equal(ProvisioningErrorCodes.AutoProvisionOff, readiness.BlockedCode);
    }

    [Fact]
    public void AutoProvision_IsOffByDefault() => Assert.False(new PartnerCenterWriteOptions().AutoProvision);
}
