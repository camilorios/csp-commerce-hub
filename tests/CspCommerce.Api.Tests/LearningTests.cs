using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Learning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>LEARN-01: Microsoft Learn catalog cached in the API, filters and the partner's recommendations.</summary>
public sealed class LearningTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly ApiFactory _factory = new()
    {
        Settings = { ["Learning:Enabled"] = "true", ["Learning:StartupDelay"] = "01:00:00" },
    };

    public LearningTests()
    {
        var learn = _factory.LearnCatalog;
        learn.Set("azure",
            ("exams", FakeLearnCatalog.Item("exam.az-305", "Diseño de infraestructura de Azure", "https://learn.microsoft.com/es-es/credentials/exams/az-305/?wt.mc_id=x", 50, ["advanced"], ["solution-architect"])),
            ("modules", FakeLearnCatalog.Item("learn.azure.intro", "Introducción a Azure", "https://learn.microsoft.com/es-es/training/modules/intro-azure/", 90, ["beginner"], ["administrator"], 30, "2026-01-01T00:00:00Z")),
            ("modules", FakeLearnCatalog.Item("learn.evil", "Enlace externo", "https://evil.example/phish", 99)),
            ("learningPaths", FakeLearnCatalog.Item("learn.shared", "Identidad en Microsoft Entra", "https://learn.microsoft.com/es-es/training/paths/entra/", 70, ["intermediate"], ["identity-access-administrator"])));
        learn.Set("m365",
            ("exams", FakeLearnCatalog.Item("exam.ms-102", "Administrador de Microsoft 365", "https://learn.microsoft.com/es-es/credentials/exams/ms-102/", 80, ["intermediate"], ["administrator"])),
            ("certifications", FakeLearnCatalog.Item("cert.m365", "Microsoft 365 Certified: Administrator Expert", "http://learn.microsoft.com/insecure", 60)));
        learn.Set("office-teams",
            ("learningPaths", FakeLearnCatalog.Item("learn.shared", "Identidad en Microsoft Entra", "https://learn.microsoft.com/es-es/training/paths/entra/", 70, ["intermediate"], ["identity-access-administrator"])),
            ("modules", FakeLearnCatalog.Item("learn.teams", "Teams para administradores", "https://learn.microsoft.com/es-es/training/modules/teams/", 40, ["beginner"], ["administrator"], 45, "2026-11-01T00:00:00Z")));
    }

    public void Dispose() => _factory.Dispose();

    private async Task<bool> RefreshAsync() => await _factory.Services.GetRequiredService<LearnCatalogWorker>().RefreshAsync(CancellationToken.None);

    private Task<LearnCatalogPageDto?> GetAsync(string query = "") =>
        _factory.CreateClientAs(TestUser.Customer()).GetFromJsonAsync<LearnCatalogPageDto>($"/api/v1/learning/catalog{query}", Json);

    [Fact]
    public async Task BeforeTheFirstRead_TheCatalogIsNotReady()
    {
        var page = await GetAsync();
        Assert.True(page!.Enabled);
        Assert.False(page.Ready);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task Refresh_MergesProducts_KeepsOnlyHttpsLearnLinks_AndRanksByPopularity()
    {
        Assert.True(await RefreshAsync());
        var page = await GetAsync();

        Assert.True(page!.Ready);
        Assert.NotNull(page.UpdatedAt);
        Assert.Equal(["learn.azure.intro", "exam.ms-102", "learn.shared", "exam.az-305", "learn.teams"], page.Items.Select(i => i.Uid));
        var shared = page.Items.Single(i => i.Uid == "learn.shared");
        Assert.True(shared.Azure && shared.Microsoft365); // read under azure and office-teams
        Assert.Equal("https://learn.microsoft.com/es-es/credentials/exams/az-305/", page.Items.Single(i => i.Uid == "exam.az-305").Url); // tracking removed
        Assert.All(_factory.LearnCatalog.Requests, u => Assert.Contains("locale=es-es", u.Query));
        Assert.Equal(1 + LearnCatalogReader.Microsoft365Products.Length, _factory.LearnCatalog.Requests.Count);
        // Recommended (Learning/recomendadas.json): MS-102 and AZ-305 on the first page without filters.
        Assert.Equal(["exam.ms-102", "exam.az-305"], page.Recommended.Select(r => r.Uid));
    }

    [Fact]
    public async Task Filters_ByTechnologyTypeLevelRoleAndSearch_SortAndPaging()
    {
        await RefreshAsync();

        Assert.Equal(["exam.ms-102", "learn.shared", "learn.teams"], (await GetAsync("?technology=m365"))!.Items.Select(i => i.Uid));
        var azure = await GetAsync("?technology=azure");
        Assert.Equal(["exam.az-305"], azure!.Recommended.Select(r => r.Uid));
        Assert.Equal(["learn.azure.intro", "learn.teams"], (await GetAsync("?type=module"))!.Items.Select(i => i.Uid));
        Assert.Equal(["exam.ms-102", "learn.shared"], (await GetAsync("?level=intermediate"))!.Items.Select(i => i.Uid));
        Assert.Equal(["exam.az-305"], (await GetAsync("?role=solution-architect"))!.Items.Select(i => i.Uid));
        var search = await GetAsync("?q=TEAMS");
        Assert.Equal(["learn.teams"], search!.Items.Select(i => i.Uid));
        Assert.Empty(search.Recommended); // only without filters
        Assert.Equal("learn.teams", (await GetAsync("?sort=recent"))!.Items[0].Uid);
        var paged = await GetAsync("?pageSize=2&page=3");
        Assert.Equal((3, 5), (paged!.Page, paged.TotalCount));
        Assert.Equal(["learn.teams"], paged.Items.Select(i => i.Uid));
        // Unknown values are ignored.
        Assert.Equal(5, (await GetAsync("?technology=x&type=y&level=z&role=nope"))!.TotalCount);
        Assert.Contains("identity-access-administrator", paged.Roles);
    }

    [Fact]
    public async Task FailedProduct_KeepsTheLastGoodCatalog()
    {
        await RefreshAsync();
        var before = (await GetAsync())!.UpdatedAt;
        _factory.LearnCatalog.Failing["m365"] = true;
        _factory.LearnCatalog.Products.Clear();

        Assert.False(await RefreshAsync());

        var page = await GetAsync();
        Assert.Equal(before, page!.UpdatedAt);
        Assert.Equal(5, page.TotalCount);
    }

    [Fact]
    public async Task RequiresSignIn()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/learning/catalog")).StatusCode);
    }

    [Fact]
    public void Recommendations_AreVersionedData()
    {
        var r = new LearnRecommendations();
        Assert.Equal(["exam.ms-102"], r.ByTechnology[LearnRecommendations.M365]);
        Assert.Equal(["exam.az-305"], r.ByTechnology[LearnRecommendations.Azure]);
    }

    [Theory]
    [InlineData("https://learn.microsoft.com/es-es/training/x/?wt.mc_id=1", "https://learn.microsoft.com/es-es/training/x/")]
    [InlineData("http://learn.microsoft.com/x", null)]
    [InlineData("https://learn.microsoft.com.evil.example/x", null)]
    [InlineData("javascript:alert(1)", null)]
    public void CleanUrl_OnlyHttpsLearn(string url, string? expected) => Assert.Equal(expected, LearnCatalogReader.CleanUrl(url));
}
