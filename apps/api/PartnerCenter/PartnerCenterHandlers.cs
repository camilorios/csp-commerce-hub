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

    // Created on first use: resolving IPartnerCenterClient (e.g. adding a cart line with Partner Center disabled, as in
    // local development) must not require credentials that are only needed to actually call Partner Center.
    private readonly Lazy<TokenCredential> _credential = new(() => CreateCredential(options.Value));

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
        (await _credential.Value.GetTokenAsync(new TokenRequestContext([PartnerCenterOptions.Scope]), ct)).Token;
}

/// <summary>
/// Last line of defence for Partner Center mutations, enforced on every outgoing request:
/// anything other than GET is blocked unless writes are in <see cref="PartnerCenterWriteMode.Live"/> mode
/// and the target customer is on the effective write allowlist (PROV-AUTO-03: PartnerCenter:Writes:TenantAllowlist, plus
/// customers with an active self-service portal when PartnerCenter:Writes:AllowActiveSelfServicePortals is on).
/// </summary>
public sealed class WriteGuardHandler(IOptions<PartnerCenterOptions> options, Provisioning.IPartnerCenterWriteAllowlist allowlist) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get)
        {
            var writes = options.Value.Writes;
            if (writes.Mode != PartnerCenterWriteMode.Live)
            {
                throw new PartnerCenterWriteBlockedException($"Partner Center writes are {writes.Mode}; {request.Method} was blocked.");
            }
            var customer = CustomerIdFromPath(request.RequestUri);
            if (customer is null || !await allowlist.IsAllowedAsync(customer.Value, ct))
            {
                throw new PartnerCenterWriteBlockedException("Target customer is not on the Partner Center write allowlist.");
            }
        }
        return await base.SendAsync(request, ct);
    }

    /// <summary>Extracts {customer-id} from ".../customers/{customer-id}/...".</summary>
    internal static Guid? CustomerIdFromPath(Uri? uri)
    {
        var segments = uri?.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var i = Array.FindIndex(segments, x => x.Equals("customers", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < segments.Length && Guid.TryParse(segments[i + 1], out var id) ? id : null;
    }
}

public sealed class PartnerCenterWriteBlockedException(string message) : InvalidOperationException(message);

public static class PartnerCenterRequest
{
    /// <summary>
    /// A request ID reused across retries of the same write, so Partner Center can recognise duplicates.
    /// Reads get a fresh ID per attempt.
    /// </summary>
    public static readonly HttpRequestOptionsKey<string> StableRequestId = new("cspch.stableRequestId");
}

/// <summary>Adds the bearer token and Partner Center tracing headers to every attempt.</summary>
public sealed class PartnerCenterAuthHandler(IPartnerCenterTokenProvider tokens) : DelegatingHandler
{
    public const string RequestIdHeader = "MS-RequestId";
    public const string CorrelationIdHeader = "MS-CorrelationId";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new("Bearer", await tokens.GetTokenAsync(ct));
        // Writes carry a stable request ID (idempotency across retries); reads get a fresh one per attempt.
        // The correlation ID is set by the caller and spans the whole operation.
        request.Headers.Remove(RequestIdHeader);
        request.Headers.Add(RequestIdHeader,
            request.Options.TryGetValue(PartnerCenterRequest.StableRequestId, out var stable) ? stable : Guid.NewGuid().ToString());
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
            // A write whose outcome is unknown (network failure) must not be resent blindly.
            catch (HttpRequestException ex) when (attempt < o.MaxRetries && request.Method == HttpMethod.Get)
            {
                logger.LogWarning(ex, "Partner Center request failed (attempt {Attempt}); retrying", attempt + 1);
                await delay.WaitAsync(Backoff(o, attempt), ct);
                continue;
            }

            // Writes are only retried on 429, where Partner Center did not process the request.
            var retryable = request.Method == HttpMethod.Get
                ? IsTransient(response.StatusCode)
                : response.StatusCode == HttpStatusCode.TooManyRequests;
            if (!retryable || attempt >= o.MaxRetries)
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness",
        Justification = "Retry jitter only spreads load; it has no security purpose.")]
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
