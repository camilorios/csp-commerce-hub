using System.Net;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

public interface IPartnerCenterTokenProvider
{
    ValueTask<string> GetTokenAsync(CancellationToken ct);
}

/// <summary>App-only token via Azure.Identity (MSAL under the hood). Tokens are cached by the credential and never logged.</summary>
public sealed class AzureIdentityTokenProvider(IOptions<PartnerCenterOptions> options) : IPartnerCenterTokenProvider
{
    public const string FederationAudience = "api://AzureADTokenExchange/.default";

    private readonly TokenCredential _credential = CreateCredential(options.Value);

    /// <summary>
    /// Secretless in Azure: a managed identity token is exchanged as the client assertion for the Partner Center app
    /// registration (federated identity credential). A client secret is accepted only for local development.
    /// </summary>
    internal static TokenCredential CreateCredential(PartnerCenterOptions o)
    {
        if (!string.IsNullOrEmpty(o.ManagedIdentityClientId))
        {
            var managedIdentity = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(o.ManagedIdentityClientId));
            return new ClientAssertionCredential(o.TenantId, o.ClientId,
                async ct => (await managedIdentity.GetTokenAsync(new TokenRequestContext([FederationAudience]), ct)).Token);
        }
        if (!string.IsNullOrEmpty(o.ClientSecret))
        {
            return new ClientSecretCredential(o.TenantId, o.ClientId, o.ClientSecret);
        }
        throw new InvalidOperationException(
            "Partner Center needs PartnerCenter:ManagedIdentityClientId (Azure) or PartnerCenter:ClientSecret (local development).");
    }

    public async ValueTask<string> GetTokenAsync(CancellationToken ct) =>
        (await _credential.GetTokenAsync(new TokenRequestContext([PartnerCenterOptions.Scope]), ct)).Token;
}

/// <summary>
/// Sprint 2 safety control: the Partner Center client may only issue GET requests.
/// Write operations require NCE rule validation and explicit approval (Sprint 4).
/// </summary>
public sealed class ReadOnlyGuardHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get)
        {
            throw new InvalidOperationException($"Partner Center client is read-only; {request.Method} is not permitted.");
        }
        return base.SendAsync(request, ct);
    }
}

/// <summary>Adds the bearer token and Partner Center tracing headers to every attempt.</summary>
public sealed class PartnerCenterAuthHandler(IPartnerCenterTokenProvider tokens) : DelegatingHandler
{
    public const string RequestIdHeader = "MS-RequestId";
    public const string CorrelationIdHeader = "MS-CorrelationId";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new("Bearer", await tokens.GetTokenAsync(ct));
        // A fresh request ID per attempt; the correlation ID is set by the caller and spans the whole operation.
        request.Headers.Remove(RequestIdHeader);
        request.Headers.Add(RequestIdHeader, Guid.NewGuid().ToString());
        if (!request.Headers.Contains(CorrelationIdHeader))
        {
            request.Headers.Add(CorrelationIdHeader, Guid.NewGuid().ToString());
        }
        request.Headers.Accept.ParseAdd("application/json");
        return await base.SendAsync(request, ct);
    }
}

/// <summary>Retries throttling (429), timeouts and transient 5xx with exponential backoff, full jitter and Retry-After.</summary>
public sealed class RetryHandler(IOptions<PartnerCenterOptions> options, ILogger<RetryHandler> logger, IRetryDelay delay) : DelegatingHandler
{
    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var o = options.Value;
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, ct);
            }
            catch (HttpRequestException ex) when (attempt < o.MaxRetries)
            {
                logger.LogWarning(ex, "Partner Center request failed (attempt {Attempt}); retrying", attempt + 1);
                await delay.WaitAsync(Backoff(o, attempt), ct);
                continue;
            }

            if (!IsTransient(response.StatusCode) || attempt >= o.MaxRetries)
            {
                return response;
            }

            var wait = response.Headers.RetryAfter?.Delta
                ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null)
                ?? Backoff(o, attempt);
            if (wait > o.MaxRetryDelay)
            {
                wait = o.MaxRetryDelay;
            }

            logger.LogWarning("Partner Center returned {Status} for {Path} (attempt {Attempt}); retrying in {Delay}",
                (int)response.StatusCode, request.RequestUri?.AbsolutePath, attempt + 1, wait);
            response.Dispose();
            await delay.WaitAsync(wait, ct);
        }
    }

    private static TimeSpan Backoff(PartnerCenterOptions o, int attempt)
    {
        var cap = Math.Min(o.MaxRetryDelay.TotalMilliseconds, o.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, attempt));
        return TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * cap);
    }
}

public interface IRetryDelay
{
    Task WaitAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class TaskRetryDelay : IRetryDelay
{
    public Task WaitAsync(TimeSpan delay, CancellationToken ct) => delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, ct);
}
