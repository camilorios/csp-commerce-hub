using System.Net;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests;

/// <summary>Client pipeline tests against the simulator, without the web host.</summary>
public class PartnerCenterClientTests
{
    private readonly FakePartnerCenter _fake = new();
    private readonly RecordingRetryDelay _delay = new();
    private readonly PartnerCenterOptions _options = new() { CustomerPageSize = 2, MaxRetries = 3 };

    private PartnerCenterClient CreateClient()
    {
        var options = Options.Create(_options);
        var auth = new PartnerCenterAuthHandler(new FakeTokenProvider()) { InnerHandler = _fake };
        var retry = new RetryHandler(options, NullLogger<RetryHandler>.Instance, _delay) { InnerHandler = auth };
        var guard = new ReadOnlyGuardHandler { InnerHandler = retry };
        var http = new HttpClient(guard) { BaseAddress = new Uri(_options.BaseUrl) };
        return new PartnerCenterClient(http, options);
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source)
        {
            list.Add(item);
        }
        return list;
    }

    [Fact]
    public async Task Customers_FollowContinuationLinks_WithTracingHeaders()
    {
        for (var i = 0; i < 5; i++)
        {
            _fake.Customers.Add(FakePartnerCenter.Customer(Guid.NewGuid(), $"Synthetic {i}"));
        }

        var customers = await ToListAsync(CreateClient().GetCustomersAsync("corr-12345678", CancellationToken.None));

        Assert.Equal(5, customers.Count);
        var requests = _fake.Requests.ToList();
        Assert.Equal(3, requests.Count);
        Assert.Null(requests[0].ContinuationToken);
        Assert.Equal(["2", "4"], requests.Skip(1).Select(r => r.ContinuationToken));
        Assert.All(requests, r =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Equal("corr-12345678", r.CorrelationId);
            Assert.Equal($"Bearer {FakeTokenProvider.Token}", r.Authorization);
            Assert.True(Guid.TryParse(r.RequestId, out _));
        });
        Assert.Equal(requests.Count, requests.Select(r => r.RequestId).Distinct().Count());
    }

    [Fact]
    public async Task Throttling_IsRetried_HonoringRetryAfter()
    {
        _fake.Customers.Add(FakePartnerCenter.Customer(Guid.NewGuid(), "Synthetic"));
        _fake.ScriptedResponses.Enqueue(() =>
        {
            var r = FakePartnerCenter.Error(HttpStatusCode.TooManyRequests, 429, "Too many requests");
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return r;
        });
        _fake.ScriptedResponses.Enqueue(() => FakePartnerCenter.Error(HttpStatusCode.ServiceUnavailable, 0, "Unavailable"));

        var customers = await ToListAsync(CreateClient().GetCustomersAsync("corr-12345678", CancellationToken.None));

        Assert.Single(customers);
        Assert.Equal(3, _fake.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(7), _delay.Delays.First());
        // Each attempt gets its own request ID.
        Assert.Equal(3, _fake.Requests.Select(r => r.RequestId).Distinct().Count());
    }

    [Fact]
    public async Task PersistentFailure_StopsAfterMaxRetries()
    {
        for (var i = 0; i < 10; i++)
        {
            _fake.ScriptedResponses.Enqueue(() => FakePartnerCenter.Error(HttpStatusCode.ServiceUnavailable, 0, "Unavailable"));
        }

        var ex = await Assert.ThrowsAsync<PartnerCenterException>(() => ToListAsync(CreateClient().GetCustomersAsync("corr-12345678", CancellationToken.None)));

        Assert.Equal(503, ex.StatusCode);
        Assert.Equal(_options.MaxRetries + 1, _fake.Requests.Count);
    }

    [Fact]
    public async Task NonTransientError_IsNotRetried_AndCarriesErrorCode()
    {
        var tenant = Guid.NewGuid();
        _fake.FailingCustomers[tenant] = HttpStatusCode.Forbidden;

        var ex = await Assert.ThrowsAsync<PartnerCenterException>(() => ToListAsync(CreateClient().GetSubscriptionsAsync(tenant, "corr-12345678", CancellationToken.None)));

        Assert.Equal(403, ex.StatusCode);
        Assert.Equal(900123, ex.ErrorCode);
        Assert.Single(_fake.Requests);
        Assert.False(string.IsNullOrEmpty(ex.RequestId));
    }

    [Fact]
    public void Credential_UsesManagedIdentityFederation_InAzure()
    {
        var options = new PartnerCenterOptions { TenantId = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString(), ManagedIdentityClientId = Guid.NewGuid().ToString(), ClientSecret = "ignored" };

        Assert.IsType<Azure.Identity.ClientAssertionCredential>(AzureIdentityTokenProvider.CreateCredential(options));
    }

    [Fact]
    public void Credential_FallsBackToSecretOnlyWithoutManagedIdentity_AndRequiresOne()
    {
        var withSecret = new PartnerCenterOptions { TenantId = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString(), ClientSecret = "local-dev" };
        var neither = new PartnerCenterOptions { TenantId = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString() };

        Assert.IsType<Azure.Identity.ClientSecretCredential>(AzureIdentityTokenProvider.CreateCredential(withSecret));
        Assert.Throws<InvalidOperationException>(() => AzureIdentityTokenProvider.CreateCredential(neither));
    }

    [Fact]
    public async Task ReadOnlyGuard_BlocksWrites()
    {
        var guard = new ReadOnlyGuardHandler { InnerHandler = _fake };
        using var http = new HttpClient(guard) { BaseAddress = new Uri(_options.BaseUrl) };

        await Assert.ThrowsAsync<InvalidOperationException>(() => http.PostAsync("customers/x/orders", new StringContent("{}")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => http.PatchAsync("customers/x/subscriptions/y", new StringContent("{}")));
        Assert.Empty(_fake.Requests);
    }
}
