using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CspCommerce.Api.Domain;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Support;

public sealed record ItsmTranscriptEntry(string Role, string? Author, string Text, DateTimeOffset At);

/// <summary>Everything the ITSM tool needs to open the ticket for the specialist line.</summary>
public sealed record ItsmTicketRequest(
    string CaseNumber, SupportLevel Level, string Subject, string? Summary, string? Product, SupportSeverity Severity,
    Guid OrganizationId, string OrganizationName, Guid? CustomerTenantId, string? RequesterName, string? RequesterEmail,
    string? Note, string? EscalatedBy, IReadOnlyList<ItsmTranscriptEntry> Transcript);

public sealed record ItsmTicket(string? Id, string? Url);

/// <summary>The ITSM tool rejected or did not answer the ticket; the case stays where it was.</summary>
public sealed class ItsmException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Connection to the partner's ticketing tool, used to send a case to the specialist lines (L2, L3).</summary>
public interface IItsmConnector
{
    bool IsConfigured { get; }
    string DisplayName { get; }
    Task<ItsmTicket> CreateTicketAsync(ItsmTicketRequest request, CancellationToken ct);
}

public sealed class ItsmConnector(IHttpClientFactory httpClientFactory, IOptions<SupportOptions> options) : IItsmConnector
{
    public const string HttpClientName = "itsm";
    public const string SignatureHeader = "X-CSPCH-Signature";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static readonly string[] IdFields = ["number", "key", "ticketId", "ticket_id", "id", "sys_id"];
    private static readonly string[] UrlFields = ["url", "ticketUrl", "ticket_url", "link", "html_url"];

    private readonly ItsmOptions _options = options.Value.Itsm;

    public bool IsConfigured => _options.IsConfigured;

    public string DisplayName => !string.IsNullOrWhiteSpace(_options.DisplayName) ? _options.DisplayName
        : _options.Provider == ItsmProvider.ServiceNow ? "ServiceNow" : "ITSM";

    public async Task<ItsmTicket> CreateTicketAsync(ItsmTicketRequest request, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            throw new ItsmException("The ITSM connector is not configured.");
        }
        using var message = _options.Provider == ItsmProvider.ServiceNow ? ServiceNowRequest(request) : WebhookRequest(request);
        var http = httpClientFactory.CreateClient(HttpClientName);
        http.Timeout = _options.Timeout;
        try
        {
            using var response = await http.SendAsync(message, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                // The body may echo what we sent; only the status travels to the caller.
                throw new ItsmException($"{DisplayName} answered {(int)response.StatusCode}.");
            }
            var (id, url) = ReadTicket(body);
            if (url is null && id is not null)
            {
                url = _options.Provider == ItsmProvider.ServiceNow && ReadField(body, ["sys_id"]) is { } sysId
                    ? $"{_options.Url.TrimEnd('/')}/nav_to.do?uri=incident.do?sys_id={Uri.EscapeDataString(sysId)}"
                    : string.IsNullOrWhiteSpace(_options.TicketUrlTemplate) ? null
                    : _options.TicketUrlTemplate.Replace("{id}", Uri.EscapeDataString(id), StringComparison.Ordinal);
            }
            return new(id, url);
        }
        catch (HttpRequestException ex)
        {
            throw new ItsmException($"{DisplayName} could not be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ItsmException($"{DisplayName} did not answer in time.", ex);
        }
    }

    private HttpRequestMessage WebhookRequest(ItsmTicketRequest request)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            @event = "support.case.escalated",
            level = request.Level,
            note = request.Note,
            escalatedBy = request.EscalatedBy,
            @case = new
            {
                number = request.CaseNumber,
                subject = request.Subject,
                summary = request.Summary,
                product = request.Product,
                severity = request.Severity,
                organization = new { id = request.OrganizationId, name = request.OrganizationName, tenantId = request.CustomerTenantId },
                requester = new { name = request.RequesterName, email = request.RequesterEmail },
            },
            transcript = request.Transcript,
        }, Json);
        var message = new HttpRequestMessage(HttpMethod.Post, _options.Url) { Content = new ByteArrayContent(payload) };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (!string.IsNullOrWhiteSpace(_options.AuthHeaderName) && !string.IsNullOrWhiteSpace(_options.AuthHeaderValue))
        {
            message.Headers.TryAddWithoutValidation(_options.AuthHeaderName, _options.AuthHeaderValue);
        }
        if (!string.IsNullOrEmpty(_options.SigningSecret))
        {
            var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_options.SigningSecret), payload);
            message.Headers.TryAddWithoutValidation(SignatureHeader, "sha256=" + Convert.ToHexStringLower(signature));
        }
        return message;
    }

    private HttpRequestMessage ServiceNowRequest(ItsmTicketRequest request)
    {
        // ServiceNow impact/urgency: 1 high, 2 medium, 3 low.
        var urgency = request.Severity switch { SupportSeverity.Critical or SupportSeverity.High => "1", SupportSeverity.Medium => "2", _ => "3" };
        var description = new StringBuilder()
            .AppendLine(request.Summary)
            .AppendLine()
            .AppendLine($"Cliente: {request.OrganizationName} (tenant {request.CustomerTenantId})")
            .AppendLine($"Solicitante: {request.RequesterName} <{request.RequesterEmail}>")
            .AppendLine($"Producto: {request.Product}")
            .AppendLine($"Escalado a {request.Level} por {request.EscalatedBy}: {request.Note}")
            .AppendLine()
            .AppendLine("Conversación:");
        foreach (var entry in request.Transcript)
        {
            description.AppendLine($"[{entry.At:u}] {entry.Role} {entry.Author}: {entry.Text}");
        }
        var group = request.Level == SupportLevel.L3 ? _options.L3AssignmentGroup : _options.L2AssignmentGroup;
        var fields = new Dictionary<string, string?>
        {
            ["short_description"] = $"[{request.CaseNumber}] {request.Subject}",
            ["description"] = description.ToString(),
            ["urgency"] = urgency,
            ["impact"] = request.Severity == SupportSeverity.Critical ? "1" : "2",
            ["category"] = request.Product,
            ["correlation_id"] = request.CaseNumber,
            ["correlation_display"] = "CSP Commerce Hub",
            ["contact_type"] = "self-service",
        };
        if (!string.IsNullOrWhiteSpace(group))
        {
            fields["assignment_group"] = group;
        }
        var message = new HttpRequestMessage(HttpMethod.Post, $"{_options.Url.TrimEnd('/')}/api/now/table/incident")
        {
            Content = JsonContent.Create(fields, options: Json),
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.Username}:{_options.Password}")));
        return message;
    }

    /// <summary>Tools answer in their own shape: the ticket ID and link are looked up under the usual names.</summary>
    internal static (string? Id, string? Url) ReadTicket(string body)
    {
        var url = ReadField(body, UrlFields);
        return (ReadField(body, IdFields), url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? url : null);
    }

    private static string? ReadField(string body, string[] names)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            // ServiceNow wraps the record in "result"; other tools in "data" or "ticket".
            foreach (var wrapper in new[] { "result", "data", "ticket", "issue" })
            {
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(wrapper, out var inner) && inner.ValueKind == JsonValueKind.Object)
                {
                    root = inner;
                    break;
                }
            }
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            foreach (var name in names)
            {
                if (root.TryGetProperty(name, out var value))
                {
                    var text = value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.GetRawText(),
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text.Length > 128 && names != UrlFields ? text[..128] : text;
                    }
                }
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
