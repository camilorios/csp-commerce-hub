using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace CspCommerce.Api.Tests;

/// <summary>
/// Diagnóstico BE-09: the committed OpenAPI contract (apps/api/openapi/v1.json) must match the code, because the
/// portal's TypeScript types are generated from it. Run with UPDATE_OPENAPI=1 to regenerate after an API change.
/// </summary>
public sealed class OpenApiContractTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static string ContractPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CspCommerceHub.slnx")))
        {
            dir = dir.Parent;
        }
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Repository root not found."), "apps", "api", "openapi", "v1.json");
    }

    [Fact]
    public async Task CommittedContract_MatchesTheApi()
    {
        _ = _factory.CreateClient(); // starts the host
        var provider = _factory.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1");
        var document = await provider.GetOpenApiDocumentAsync();
        using var writer = new StringWriter();
        await document.SerializeAsync(new OpenApiJsonWriter(writer), OpenApiSpecVersion.OpenApi3_1);
        var generated = writer.ToString().Replace("\r\n", "\n") + "\n";
        var path = ContractPath();

        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI") == "1" || !File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, generated);
        }

        var committed = (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n");
        Assert.True(committed == generated, "apps/api/openapi/v1.json is out of date: run the tests with UPDATE_OPENAPI=1 and regenerate the web types (npm run api:types).");
        Assert.Contains("\"/api/v1/organizations/{organizationId}/orders/draft\"", generated);
    }
}
