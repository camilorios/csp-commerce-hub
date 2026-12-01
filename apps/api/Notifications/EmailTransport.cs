using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure;
using Azure.Communication.Email;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Notifications;

/// <summary>One email ready to send (NOTIFY-EMAIL-01): the recipients, the subject and both bodies.</summary>
public sealed record OutgoingEmail(IReadOnlyList<string> To, string Subject, string Html, string PlainText);

/// <summary>
/// Sends one email. Throws <see cref="NotificationDeliveryException"/> (or any exception) when it was not accepted, so the
/// caller retries later. Tests replace it with a fake: nothing in the test suite ever reaches Azure Communication Services.
/// </summary>
public interface IEmailTransport
{
    /// <summary>Stable name for logs and the console ("acs", "graph").</summary>
    string Name { get; }

    Task SendAsync(OutgoingEmail email, CancellationToken ct);
}

/// <summary>
/// Azure Communication Services Email (NOTIFY-EMAIL-01). Signs in with <see cref="DefaultAzureCredential"/>: in Azure that is
/// the API's user-assigned managed identity (<c>AZURE_CLIENT_ID</c>), which needs a role on the Communication Services
/// resource (Bicep assigns "Communication and Email Service Owner"). No connection string and no access key. Returns as soon
/// as ACS accepted the message (<see cref="WaitUntil.Started"/>); delivery to each mailbox is ACS's job from there.
/// </summary>
public sealed class AcsEmailTransport : IEmailTransport
{
    private readonly Lazy<EmailClient> _client;
    private readonly IOptions<NotificationOptions> _options;

    public AcsEmailTransport(IOptions<NotificationOptions> options, TokenCredential? credential = null)
    {
        _options = options;
        _client = new Lazy<EmailClient>(() =>
        {
            var endpoint = new Uri(options.Value.Email.AcsEndpoint, UriKind.Absolute);
            return new EmailClient(endpoint, credential ?? new DefaultAzureCredential());
        });
    }

    public string Name => "acs";

    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var message = new EmailMessage(_options.Value.Email.Sender,
            new EmailRecipients(email.To.Select(a => new EmailAddress(a))),
            new EmailContent(email.Subject) { Html = email.Html, PlainText = email.PlainText })
        {
            // Transactional notice: no open or click tracking.
            UserEngagementTrackingDisabled = true,
        };
        try
        {
            await _client.Value.SendAsync(WaitUntil.Started, message, ct);
        }
        catch (RequestFailedException ex)
        {
            // Status and error code only: ACS messages can echo addresses back.
            throw new NotificationDeliveryException($"ACS Email respondió {ex.Status}{(string.IsNullOrEmpty(ex.ErrorCode) ? "" : $" ({ex.ErrorCode})")}.");
        }
        catch (AuthenticationFailedException)
        {
            throw new NotificationDeliveryException("No se pudo obtener el token de la identidad administrada para ACS Email (revisa el rol en el recurso de Communication Services).");
        }
    }
}

/// <summary>
/// Microsoft Graph <c>sendMail</c> for the same messages when <c>Notifications:Email:Provider</c> is Graph (the BE-10 mailbox
/// and its Mail.Send permission). Only the HTML body is sent: Graph takes one body per message.
/// </summary>
public sealed class GraphEmailTransport(IHttpClientFactory factory, IOptions<NotificationOptions> options) : IEmailTransport
{
    public string Name => "graph";

    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var o = options.Value.Email;
        var body = new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["subject"] = email.Subject,
                ["body"] = new JsonObject { ["contentType"] = "HTML", ["content"] = email.Html },
                ["toRecipients"] = new JsonArray(email.To.Select(r => (JsonNode)new JsonObject
                {
                    ["emailAddress"] = new JsonObject { ["address"] = r },
                }).ToArray()),
            },
            ["saveToSentItems"] = o.SaveToSentItems,
        };
        var http = factory.CreateClient(GraphMailSender.HttpClientName);
        using var response = await http.PostAsJsonAsync($"users/{Uri.EscapeDataString(o.SenderUserId)}/sendMail", body, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new NotificationDeliveryException($"Graph sendMail respondió {(int)response.StatusCode}.");
        }
    }
}
