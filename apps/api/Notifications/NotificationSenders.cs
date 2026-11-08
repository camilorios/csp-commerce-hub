using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Notifications;

/// <summary>One delivery channel. A sender throws when delivery fails, so the outbox retries it later.</summary>
public interface INotificationSender
{
    /// <summary>Stable channel name, recorded per message once delivered ("email", "teams", "log").</summary>
    string Channel { get; }

    bool Handles(NotificationAudience audience);

    Task SendAsync(NotificationContent content, IReadOnlyList<string> recipients, CancellationToken ct);
}

public sealed class NotificationDeliveryException(string message) : Exception(message);

/// <summary>Development and tests: writes the notification to the log (no addresses, to keep PII out of logs).</summary>
public sealed class LogNotificationSender(ILogger<LogNotificationSender> logger) : INotificationSender
{
    public string Channel => "log";

    public bool Handles(NotificationAudience audience) => true;

    public Task SendAsync(NotificationContent content, IReadOnlyList<string> recipients, CancellationToken ct)
    {
        logger.LogInformation("Notification {EventType} ({Audience}) to {RecipientCount} recipients: {Subject}",
            content.EventType, content.Audience, recipients.Count, content.Subject);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Email through Microsoft Graph <c>POST /users/{sender}/sendMail</c> with the API's app credential. Requires the
/// application permission Mail.Send, which should be limited to the sender mailbox with an Exchange application access
/// policy. Off by default (<c>Notifications:Email:Enabled</c>).
/// </summary>
public sealed class GraphMailSender(IHttpClientFactory factory, IOptions<NotificationOptions> options) : INotificationSender
{
    public const string HttpClientName = "notifications-graph";

    public string Channel => "email";

    public bool Handles(NotificationAudience audience) => true;

    public async Task SendAsync(NotificationContent content, IReadOnlyList<string> recipients, CancellationToken ct)
    {
        if (recipients.Count == 0)
        {
            return;
        }
        var email = options.Value.Email;
        var body = new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["subject"] = content.Subject,
                ["body"] = new JsonObject { ["contentType"] = "HTML", ["content"] = RenderHtml(content) },
                ["toRecipients"] = new JsonArray(recipients.Select(r => (JsonNode)new JsonObject
                {
                    ["emailAddress"] = new JsonObject { ["address"] = r },
                }).ToArray()),
            },
            ["saveToSentItems"] = email.SaveToSentItems,
        };
        var http = factory.CreateClient(HttpClientName);
        using var response = await http.PostAsJsonAsync($"users/{Uri.EscapeDataString(email.SenderUserId)}/sendMail", body, ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new NotificationDeliveryException($"Graph sendMail returned {(int)response.StatusCode}: {Clip(detail, 500)}");
        }
    }

    /// <summary>Minimal, accessible HTML; every value is encoded.</summary>
    public static string RenderHtml(NotificationContent content)
    {
        var html = HtmlEncoder.Default;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"es\"><body style=\"font-family:Segoe UI,Arial,sans-serif;color:#1b1b1b\">");
        sb.Append("<h1 style=\"font-size:20px\">").Append(html.Encode(content.Title)).Append("</h1>");
        sb.Append("<p>").Append(html.Encode(content.Summary)).Append("</p><table role=\"presentation\" style=\"border-collapse:collapse\">");
        foreach (var fact in content.Facts)
        {
            sb.Append("<tr><th scope=\"row\" style=\"text-align:left;padding:4px 12px 4px 0\">").Append(html.Encode(fact.Label))
                .Append("</th><td style=\"padding:4px 0\">").Append(html.Encode(fact.Value)).Append("</td></tr>");
        }
        sb.Append("</table>");
        if (content.ActionUrl is { } url && content.ActionLabel is { } label)
        {
            sb.Append("<p><a href=\"").Append(html.Encode(url)).Append("\">").Append(html.Encode(label)).Append("</a></p>");
        }
        sb.Append("<p style=\"color:#616161;font-size:12px\">Este es un mensaje automático; no respondas a este correo.</p></body></html>");
        return sb.ToString();
    }

    internal static string Clip(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>
/// Partner-side events posted to a Teams channel webhook (Workflows "post to a channel when a webhook request is
/// received") as an Adaptive Card. Off by default (<c>Notifications:Teams:Enabled</c>); the URL is a secret.
/// </summary>
public sealed class TeamsWebhookSender(IHttpClientFactory factory, IOptions<NotificationOptions> options) : INotificationSender
{
    public const string HttpClientName = "notifications-teams";

    public string Channel => "teams";

    // A shared operations channel: never customer data addressed to a customer.
    public bool Handles(NotificationAudience audience) => audience == NotificationAudience.Partner;

    public async Task SendAsync(NotificationContent content, IReadOnlyList<string> recipients, CancellationToken ct)
    {
        var http = factory.CreateClient(HttpClientName);
        using var response = await http.PostAsJsonAsync(options.Value.Teams.WebhookUrl, BuildMessage(content), ct);
        if (!response.IsSuccessStatusCode)
        {
            // Never include the URL: it carries the webhook's signature.
            throw new NotificationDeliveryException($"Teams webhook returned {(int)response.StatusCode}.");
        }
    }

    public static JsonObject BuildMessage(NotificationContent content)
    {
        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = new JsonArray(
                new JsonObject { ["type"] = "TextBlock", ["text"] = content.Title, ["size"] = "Medium", ["weight"] = "Bolder", ["wrap"] = true },
                new JsonObject { ["type"] = "TextBlock", ["text"] = content.Summary, ["wrap"] = true },
                new JsonObject
                {
                    ["type"] = "FactSet",
                    ["facts"] = new JsonArray(content.Facts.Select(f => (JsonNode)new JsonObject { ["title"] = f.Label, ["value"] = f.Value }).ToArray()),
                }),
        };
        if (content.ActionUrl is { } url && content.ActionLabel is { } label)
        {
            card["actions"] = new JsonArray(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = label, ["url"] = url });
        }
        return new JsonObject
        {
            ["type"] = "message",
            ["summary"] = content.Subject,
            ["attachments"] = new JsonArray(new JsonObject
            {
                ["contentType"] = "application/vnd.microsoft.card.adaptive",
                ["contentUrl"] = null,
                ["content"] = card,
            }),
        };
    }
}
