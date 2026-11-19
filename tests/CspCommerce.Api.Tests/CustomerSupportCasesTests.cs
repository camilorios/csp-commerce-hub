using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// SUPPORT-04: «Mis casos», the customer's read-only view of their cases. A customer user sees the cases they opened; the
/// organization's customer admins see every case of the organization. Nobody outside the partner reads an internal note,
/// and new messages still go through the chat. Runs on SQLite and on PostgreSQL (RLS) in CI.
/// </summary>
public sealed class CustomerSupportCasesTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly NoAssistant _assistant = new();

    public void Dispose() => _factory.Dispose();

    private WebApplicationFactory<Program> Host() => _factory.WithWebHostBuilder(b =>
        b.ConfigureTestServices(services => services.AddSingleton<ISupportAssistant>(_assistant)));

    private static HttpClient As(WebApplicationFactory<Program> host, TestUser user)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ObjectId.ToString());
        if (user.Roles.Length > 0)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', user.Roles));
        }
        return client;
    }

    private static async Task<SupportChatDto> SendAsync(HttpClient client, Guid org, string text)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/organizations/{org}/support/messages", new SendSupportMessageRequest(text), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SupportChatDto>(Json))!;
    }

    [Fact]
    public async Task Requester_SeesTheirCase_AdminsTheWholeOrganization_ColleaguesAndOutsidersNothing_AndNeverInternalNotes()
    {
        var requester = TestUser.Customer();
        var colleague = TestUser.Customer();
        var admin = TestUser.Customer();
        var outsider = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (requester.ObjectId, OrganizationRole.CustomerUser), (colleague.ObjectId, OrganizationRole.CustomerUser), (admin.ObjectId, OrganizationRole.CustomerAdmin));
        var otherOrg = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid(), (outsider.ObjectId, OrganizationRole.CustomerAdmin));
        using var host = Host();
        var op = As(host, TestUser.Operator());

        // Without a model, the first message already opens the case.
        var chat = await SendAsync(As(host, requester), org.Id, "El buzón ventas@ no recibe correo desde ayer.");
        var caseId = chat.Case!.Id;
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest("Revisar la regla de transporte de litigio.", Internal: true), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest("Ya corregimos la regla, ¿puedes probar?"), Json)).StatusCode);

        var mine = await As(host, requester).GetFromJsonAsync<List<CustomerSupportCaseDto>>($"/api/v1/organizations/{org.Id}/support/cases", Json);
        var mineDetail = await As(host, requester).GetFromJsonAsync<CustomerSupportCaseDetailDto>($"/api/v1/organizations/{org.Id}/support/cases/{caseId}", Json);
        var adminList = await As(host, admin).GetFromJsonAsync<List<CustomerSupportCaseDto>>($"/api/v1/organizations/{org.Id}/support/cases", Json);
        var adminDetail = await As(host, admin).GetFromJsonAsync<CustomerSupportCaseDetailDto>($"/api/v1/organizations/{org.Id}/support/cases/{caseId}", Json);
        var colleagueList = await As(host, colleague).GetFromJsonAsync<List<CustomerSupportCaseDto>>($"/api/v1/organizations/{org.Id}/support/cases", Json);
        var colleagueDetail = await As(host, colleague).GetAsync($"/api/v1/organizations/{org.Id}/support/cases/{caseId}");
        var outsiderList = await As(host, outsider).GetAsync($"/api/v1/organizations/{org.Id}/support/cases");
        var outsiderDetail = await As(host, outsider).GetAsync($"/api/v1/organizations/{otherOrg.Id}/support/cases/{caseId}");
        var staffDetail = await op.GetFromJsonAsync<CustomerSupportCaseDetailDto>($"/api/v1/organizations/{org.Id}/support/cases/{caseId}", Json);
        var adminChat = await As(host, admin).GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);

        var listed = Assert.Single(mine!);
        Assert.True(listed.IsMine);
        Assert.Equal((SupportCaseStatus.WaitingCustomer, SupportLevel.L1), (listed.Status, listed.Level));
        Assert.True(mineDetail!.CanContinueInChat);
        Assert.Contains(mineDetail.Messages, m => m.Role == SupportMessageRole.Agent && m.Body.StartsWith("Ya corregimos", StringComparison.Ordinal));

        var seenByAdmin = Assert.Single(adminList!);
        Assert.False(seenByAdmin.IsMine);
        Assert.Equal(listed.Number, seenByAdmin.Number);
        // An admin follows the case; only the requester writes in its chat.
        Assert.False(adminDetail!.CanContinueInChat);
        Assert.Contains(adminDetail.Messages, m => m.Role == SupportMessageRole.Customer);
        // The admin's own chat stays personal: reading a colleague's case does not make its conversation theirs.
        Assert.Null(adminChat!.ConversationId);

        Assert.Empty(colleagueList!);
        Assert.Equal(HttpStatusCode.NotFound, colleagueDetail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outsiderList.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outsiderDetail.StatusCode);

        foreach (var detail in new[] { mineDetail, adminDetail, staffDetail! })
        {
            Assert.DoesNotContain(detail.Messages, m => m.IsInternal || m.Body.Contains("litigio", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task OpenFilter_LevelAndChat_FollowTheCase_AndAClosedConversationIsNoLongerWritable()
    {
        var requester = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (requester.ObjectId, OrganizationRole.CustomerAdmin));
        using var host = Host();
        var client = As(host, requester);
        var op = As(host, TestUser.Operator());

        var first = (await SendAsync(client, org.Id, "La VPN hacia Azure no levanta.")).Case!.Id;
        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/v1/support/cases/{first}/escalate", new EscalateCaseRequest(SupportLevel.L2, "Requiere revisión del gateway."), Json)).StatusCode);
        var chat = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        // The chat shows the case's state and level as they change.
        Assert.Equal((SupportCaseStatus.InProgress, SupportLevel.L2), (chat!.Case!.Status, chat.Case.Level));

        Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync($"/api/v1/support/cases/{first}/status", new UpdateCaseStatusRequest(SupportCaseStatus.Closed), Json)).StatusCode);
        var second = (await SendAsync(client, org.Id, "Necesito un buzón compartido.")).Case!.Id;

        var all = await client.GetFromJsonAsync<List<CustomerSupportCaseDto>>($"/api/v1/organizations/{org.Id}/support/cases", Json);
        var open = await client.GetFromJsonAsync<List<CustomerSupportCaseDto>>($"/api/v1/organizations/{org.Id}/support/cases?open=true", Json);
        var closedDetail = await client.GetFromJsonAsync<CustomerSupportCaseDetailDto>($"/api/v1/organizations/{org.Id}/support/cases/{first}", Json);

        Assert.Equal([second, first], all!.Select(c => c.Id));
        Assert.Equal(SupportLevel.L2, all.Single(c => c.Id == first).Level);
        Assert.Equal([second], open!.Select(c => c.Id));
        Assert.Equal(SupportCaseStatus.Closed, closedDetail!.Case.Status);
        Assert.False(closedDetail.CanContinueInChat);
        // The escalation's internal note stays inside the partner; the customer-facing notice is there.
        Assert.DoesNotContain(closedDetail.Messages, m => m.Body.Contains("gateway", StringComparison.Ordinal));
        Assert.Contains(closedDetail.Messages, m => m.Role == SupportMessageRole.System && m.Body.Contains("nivel 2", StringComparison.Ordinal));
    }

    private sealed class NoAssistant : ISupportAssistant
    {
        public bool IsAvailable => false;

        public Task<AssistantReply> ReplyAsync(AssistantContext context, IReadOnlyList<AssistantTurn> conversation, CancellationToken ct) =>
            throw new InvalidOperationException("No model in these tests.");
    }
}
