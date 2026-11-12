using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using CspCommerce.Api.Support;

namespace CspCommerce.Api.Tests;

/// <summary>SUPPORT-02: the assistant's answer ends with the official pages its web search used.</summary>
public sealed class SupportAnswerTests
{
    private static readonly string[] Domains = new AssistantOptions().WebSearchDomains;

    private static BetaMessage Message(string json) =>
        BetaMessage.FromRawUnchecked(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!);

    [Fact]
    public void Interpret_AddsTheCitedPagesFirst_ThenSearchResults_OnlyFromMicrosoftDomains()
    {
        var response = Message("""
            {
              "id": "msg_1", "type": "message", "role": "assistant", "model": "claude-opus-5-5", "stop_reason": "end_turn", "stop_sequence": null,
              "usage": { "input_tokens": 10, "output_tokens": 20 },
              "content": [
                { "type": "server_tool_use", "id": "srvtoolu_1", "name": "web_search", "input": { "query": "buzón compartido" } },
                { "type": "web_search_tool_result", "tool_use_id": "srvtoolu_1", "content": [
                  { "type": "web_search_result", "url": "https://blog.example.com/shared-mailbox", "title": "Blog", "encrypted_content": "x", "page_age": null },
                  { "type": "web_search_result", "url": "https://learn.microsoft.com/exchange/shared-mailboxes", "title": "Shared mailboxes", "encrypted_content": "x", "page_age": null },
                  { "type": "web_search_result", "url": "https://learn.microsoft.com/microsoft-365/admin/email/create-a-shared-mailbox", "title": "Create", "encrypted_content": "x", "page_age": null }
                ] },
                { "type": "text", "text": "Conviértelo desde el Centro de administración de Exchange.", "citations": [
                  { "type": "web_search_result_location", "url": "https://learn.microsoft.com/microsoft-365/admin/email/convert-user-mailbox-to-shared-mailbox", "title": "Convert", "cited_text": "…", "encrypted_index": "x" }
                ] }
              ]
            }
            """);

        var reply = ClaudeSupportAssistant.Interpret(response, Domains);

        Assert.Null(reply.Escalation);
        Assert.Equal(
            "Conviértelo desde el Centro de administración de Exchange.\n\n" +
            "Más información: https://learn.microsoft.com/microsoft-365/admin/email/convert-user-mailbox-to-shared-mailbox\n" +
            "Más información: https://learn.microsoft.com/exchange/shared-mailboxes",
            reply.Text);
    }

    [Fact]
    public void Interpret_WithoutSearch_LeavesTheAnswerAsWritten()
    {
        var response = Message("""
            { "id": "msg_2", "type": "message", "role": "assistant", "model": "claude-opus-5-5", "stop_reason": "end_turn", "stop_sequence": null,
              "usage": { "input_tokens": 1, "output_tokens": 1 },
              "content": [ { "type": "text", "text": "  Sí, incluye Intune.  ", "citations": null } ] }
            """);

        Assert.Equal("Sí, incluye Intune.", ClaudeSupportAssistant.Interpret(response, Domains).Text);
    }

    [Fact]
    public void Interpret_JoinsCitedTextBlocks_AsWritten_WithoutBreakingSentences()
    {
        // SUPPORT-03: with web search the answer comes in several contiguous text blocks, the cited passages in their own.
        var response = Message("""
            {
              "id": "msg_3", "type": "message", "role": "assistant", "model": "claude-opus-5-5", "stop_reason": "end_turn", "stop_sequence": null,
              "usage": { "input_tokens": 10, "output_tokens": 20 },
              "content": [
                { "type": "text", "text": "Voy a revisar la documentación.", "citations": null },
                { "type": "server_tool_use", "id": "srvtoolu_1", "name": "web_search", "input": { "query": "business premium" } },
                { "type": "web_search_tool_result", "tool_use_id": "srvtoolu_1", "content": [
                  { "type": "web_search_result", "url": "https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs", "title": "FAQ", "encrypted_content": "x", "page_age": null }
                ] },
                { "type": "text", "text": "Business Premium incluye:\n\n- Microsoft Defender for Office 365 Plan 1", "citations": null },
                { "type": "text", "text": ".\n- Protección de la información, como ", "citations": null },
                { "type": "text", "text": "etiquetas de confidencialidad, prevención de pérdida de datos (DLP) y cifrado de mensajes", "citations": [
                  { "type": "web_search_result_location", "url": "https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs", "title": "FAQ", "cited_text": "…", "encrypted_index": "x" }
                ] },
                { "type": "text", "text": ".\n\nLos dos planes tienen un límite de ", "citations": null },
                { "type": "text", "text": "300 usuarios", "citations": [
                  { "type": "web_search_result_location", "url": "https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs", "title": "FAQ", "cited_text": "…", "encrypted_index": "x" }
                ] },
                { "type": "text", "text": ". Puedes ver los precios en «Marketplace».\n", "citations": null }
              ]
            }
            """);

        var reply = ClaudeSupportAssistant.Interpret(response, Domains);

        Assert.Equal(
            "Voy a revisar la documentación.\n\n" +
            "Business Premium incluye:\n\n" +
            "- Microsoft Defender for Office 365 Plan 1.\n" +
            "- Protección de la información, como etiquetas de confidencialidad, prevención de pérdida de datos (DLP) y cifrado de mensajes.\n\n" +
            "Los dos planes tienen un límite de 300 usuarios. Puedes ver los precios en «Marketplace».\n\n" +
            "Más información: https://learn.microsoft.com/microsoft-365/business/microsoft-365-business-faqs",
            reply.Text);
    }

    [Theory]
    [InlineData("Revisa la licencia", "de cada usuario.", "Revisa la licencia de cada usuario.")]
    [InlineData("Revisa la licencia,", "luego asígnala.", "Revisa la licencia, luego asígnala.")]
    [InlineData("Revisa la licencia", ".", "Revisa la licencia.")]
    [InlineData("Revisa la licencia.", "Después asígnala.", "Revisa la licencia.\n\nDespués asígnala.")]
    [InlineData("Revisa la licencia ", "de cada usuario.", "Revisa la licencia de cada usuario.")]
    public void AppendText_AfterAToolBlock_DoesNotBreakTheSentence(string before, string after, string expected)
    {
        var answer = new System.Text.StringBuilder(before);
        ClaudeSupportAssistant.AppendText(answer, after, afterOtherBlock: true);
        Assert.Equal(expected, answer.ToString());
    }

    [Fact]
    public void AppendText_ContiguousBlocks_AreConcatenatedAsWritten()
    {
        var answer = new System.Text.StringBuilder("Tienen un límite de ");
        ClaudeSupportAssistant.AppendText(answer, "300 usuarios", afterOtherBlock: false);
        Assert.Equal("Tienen un límite de 300 usuarios", answer.ToString());
    }

    [Fact]
    public void Sources_AreHttpsMicrosoftPages_NotInTheTextYet_AtMostTwo()
    {
        var body = "Usa el centro de administración.\nMás información: https://learn.microsoft.com/a/";
        string[] sources =
        [
            "https://learn.microsoft.com/a",            // already in the text (trailing slash aside)
            "http://learn.microsoft.com/insecure",      // not https
            "https://microsoft.com.evil.test/x",        // look-alike host
            "https://evilmicrosoft.com/x",              // look-alike host
            "javascript:alert(1)",
            "https://admin.microsoft.com/#/users",      // subdomain of an allowed domain
            "https://ADMIN.microsoft.com/#/users",      // duplicate
            "https://azure.microsoft.com/pricing/",
            "https://learn.microsoft.com/third",        // over the limit
        ];

        Assert.Equal(body + "\n\nMás información: https://admin.microsoft.com/#/users\nMás información: https://azure.microsoft.com/pricing/",
            ClaudeSupportAssistant.WithSources(body, sources, Domains));
        Assert.Equal("", ClaudeSupportAssistant.WithSources("", sources, Domains));
        Assert.Equal("Hola", ClaudeSupportAssistant.WithSources("Hola", ["https://example.com/x"], Domains));
    }

    [Fact]
    public void Prompt_AsksForShortAnswers_AndOnlyOfficialLinks()
    {
        Assert.Contains("80 palabras", SupportPrompt.Instructions, StringComparison.Ordinal);
        Assert.Contains("5 pasos", SupportPrompt.Instructions, StringComparison.Ordinal);
        Assert.Contains("Más información: <URL>", SupportPrompt.Instructions, StringComparison.Ordinal);
        Assert.Contains("Nunca enlaces de terceros", SupportPrompt.Instructions, StringComparison.Ordinal);
    }
}
