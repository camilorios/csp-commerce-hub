using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>PC-MODE-BADGE-01: the console's read-only view of the Partner Center write mode.</summary>
public sealed class PartnerCenterWriteModeTests
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private const string Path = "/api/v1/partner-center/write-mode";

    [Fact]
    public async Task DefaultsToDisabled_ForEveryPartnerRole()
    {
        using var factory = new ApiFactory();
        foreach (var user in new[] { TestUser.Admin(), TestUser.Operator(), TestUser.Finance() })
        {
            var mode = await factory.CreateClientAs(user).GetFromJsonAsync<PartnerCenterWriteModeDto>(Path, Json);
            Assert.Equal(new PartnerCenterWriteModeDto(PartnerCenterWriteMode.Disabled, true, 0, false, false, false, false, 0, 0), mode);
        }
    }

    [Fact]
    public async Task DryRun_IsReportedAsSimulated()
    {
        using var factory = new ApiFactory { Settings = new() { ["PartnerCenter:Writes:Mode"] = "DryRun" } };
        var mode = await factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<PartnerCenterWriteModeDto>(Path, Json);
        Assert.Equal(PartnerCenterWriteMode.DryRun, mode!.Mode);
        Assert.Equal(0, mode.AllowlistedTenants);
    }

    [Fact]
    public async Task Live_CountsTheAllowlist_WithoutExposingTenantIdsOrSecrets()
    {
        var tenants = new[] { Guid.NewGuid(), Guid.NewGuid() };
        using var factory = new ApiFactory
        {
            Settings = new()
            {
                ["PartnerCenter:Writes:Mode"] = "Live",
                ["PartnerCenter:Writes:TenantAllowlist:0"] = tenants[0].ToString(),
                ["PartnerCenter:Writes:TenantAllowlist:1"] = tenants[1].ToString(),
                ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
                ["PartnerCenter:Writes:AutoProvision"] = "true",
                ["PartnerCenter:ClientSecret"] = "do-not-leak-this-secret",
            },
        };
        var response = await factory.CreateClientAs(TestUser.Finance()).GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var mode = System.Text.Json.JsonSerializer.Deserialize<PartnerCenterWriteModeDto>(body, Json)!;

        Assert.Equal(new PartnerCenterWriteModeDto(PartnerCenterWriteMode.Live, true, 2, true, true, false, false, 2, 0), mode);
        Assert.DoesNotContain(tenants[0].ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(tenants[1].ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("do-not-leak", body, StringComparison.Ordinal);
        Assert.DoesNotContain("00000000-0000-0000-0000-00000000000", body, StringComparison.Ordinal); // partner tenant and client IDs
    }

    [Fact]
    public async Task Customers_AndAnonymousCallers_AreRefused()
    {
        using var factory = new ApiFactory();
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateClientAs(TestUser.Customer()).GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Path)).StatusCode);
    }

    [Fact]
    public void Allowlist_IsCountedOncePerValidTenant()
    {
        var tenant = Guid.NewGuid().ToString();
        var options = new PartnerCenterOptions
        {
            Writes = new PartnerCenterWriteOptions { Mode = PartnerCenterWriteMode.Live, TenantAllowlist = [tenant, tenant.ToUpperInvariant(), "not-a-guid"] },
        };
        Assert.Equal(1, PartnerCenterEndpoints.WriteModeOf(options).AllowlistedTenants);
    }
}
