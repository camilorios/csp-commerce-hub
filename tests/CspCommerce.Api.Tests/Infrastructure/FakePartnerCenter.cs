using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using CspCommerce.Api.PartnerCenter;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>
/// In-memory Partner Center REST simulator with synthetic data only. Supports continuation-token paging,
/// scripted failures and request recording.
/// </summary>
public sealed class FakePartnerCenter : HttpMessageHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public List<PcCustomer> Customers { get; } = [];

    /// <summary>PLAN-TAGS-01: what <c>GET /v1/customers/{id}</c> returns when it differs from the list (e.g. the list has no tags).</summary>
    public ConcurrentDictionary<string, PcCustomer> CustomerById { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);
    public ConcurrentDictionary<Guid, List<PcSubscription>> Subscriptions { get; } = new();
    public List<(string Country, string View, PcProduct Product)> Products { get; } = [];

    /// <summary>Invoices served by <c>GET /v1/invoices</c> (monthly import discovery).</summary>
    public List<PcInvoice> Invoices { get; } = [];

    /// <summary>When set, <c>GET /v1/invoices</c> fails with this status (Microsoft retired it for new commerce after 2025-05-15).</summary>
    public HttpStatusCode? InvoicesFailure { get; set; }

    /// <summary>Billed reconciliation records served through the Graph export flow (gzip JSON lines blob).</summary>
    public List<object> ReconciliationRecords { get; } = [];

    /// <summary>How many times the export operation reports "running" before "succeeded".</summary>
    public int ExportRunningPolls { get; set; } = 1;

    public string ExportStatusAfterRunning { get; set; } = "succeeded";

    /// <summary>When set, the export request (POST) answers this status, e.g. 403 without PartnerBilling.Read.All.</summary>
    public HttpStatusCode? ExportRequestStatus { get; set; }

    /// <summary>When set, the operation status (GET) answers this status, e.g. 410 when the manifest expired.</summary>
    public HttpStatusCode? OperationStatus { get; set; }

    /// <summary>When set, the blob download answers this status, e.g. 403 for an expired SAS token.</summary>
    public HttpStatusCode? BlobStatus { get; set; }

    /// <summary>When set, the blob body is these bytes instead of the gzip of <see cref="ReconciliationRecords"/>.</summary>
    public byte[]? BlobBody { get; set; }

    /// <summary>Number of operation polls served (to observe the export wait).</summary>
    public int OperationPolls => _exportPolls;

    public const string SasToken = "sv=2024-01-01&sig=SUPER-SECRET-SIGNATURE";

    private int _exportPolls;

    /// <summary>SKUs per product and availabilities per "productId/skuId".</summary>
    public ConcurrentDictionary<string, List<PcSku>> Skus { get; } = new();
    public ConcurrentDictionary<string, List<PcAvailability>> Availabilities { get; } = new();

    /// <summary>
    /// PROV-AVAIL-01: what <c>GET …/availabilities</c> answers for a product and SKU with no entry in <see cref="Availabilities"/>.
    /// The test host answers the catalog's own mapping (the stored availability is current), minus <see cref="RetiredAvailabilities"/>.
    /// </summary>
    public Func<string, string, List<PcAvailability>>? AvailabilityFallback { get; set; }

    /// <summary>PROV-AVAIL-01: availabilities Partner Center retired: a cart line that references one carries error 400019.</summary>
    public ConcurrentDictionary<string, bool> RetiredAvailabilities { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>PROV-AVAIL-01: the code of the 400 a checkout of a cart with a retired availability answers (0 = no code, only the line error says why).</summary>
    public int RetiredCheckoutErrorCode { get; set; } = 400019;

    /// <summary>
    /// PROV-AVAIL-01: when false, the cart creation answers 201 without the line error (as seen in dev: the checkout is what
    /// fails with 400, and only a GET of the cart shows <c>lineItems[0].error</c>).
    /// </summary>
    public bool RetiredLineErrorShownOnCreate { get; set; } = true;

    /// <summary>CATALOG-SYNC-01: products whose <c>GET …/skus</c> fails with 500 (a partial failure of the catalog sync).</summary>
    public ConcurrentDictionary<string, bool> FailingSkuProducts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>PROV-AVAIL-01: when set, <c>GET …/availabilities</c> fails with this status.</summary>
    public HttpStatusCode? AvailabilitiesFailure { get; set; }

    /// <summary>Carts created (POST …/carts that made a new cart).</summary>
    public int CartsCreated => _cartsCreated;

    private int _cartsCreated;

    /// <summary>Customers whose subscription calls fail with this status (simulates removed reseller relationship).</summary>
    public ConcurrentDictionary<Guid, HttpStatusCode> FailingCustomers { get; } = new();

    /// <summary>Responses returned (in order) before normal handling, e.g. throttling.</summary>
    public ConcurrentQueue<Func<HttpResponseMessage>> ScriptedResponses { get; } = new();

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    /// <summary>Full subscription resources served by GET .../subscriptions/{id} and updated by PATCH.</summary>
    public ConcurrentDictionary<string, JsonObject> SubscriptionResources { get; } = new();

    public ConcurrentDictionary<string, int> CheckoutCounts { get; } = new();

    /// <summary>Carts by ID (status "Active" until checked out, then "Ordered"), served by GET .../carts/{id}.</summary>
    public ConcurrentDictionary<string, JsonObject> Carts { get; } = new();

    /// <summary>Cart created for each MS-RequestId: a repeated creation with the same ID returns the same cart, like Partner Center.</summary>
    public ConcurrentDictionary<string, string> CartsByRequestId { get; } = new();

    /// <summary>Customer orders served by GET .../orders; checkout adds one per cart.</summary>
    public ConcurrentQueue<PcOrder> Orders { get; } = new();

    /// <summary>When set, GET .../orders fails with this status.</summary>
    public HttpStatusCode? OrdersFailure { get; set; }

    /// <summary>When set, checkout returns this order error instead of an order.</summary>
    public string? CheckoutOrderError { get; set; }

    /// <summary>When true, PATCH responds 202 (asynchronous completion).</summary>
    public bool PatchReturnsAccepted { get; set; }

    /// <summary>
    /// With <see cref="PatchReturnsAccepted"/>: how many GETs of the subscription still answer the previous resource before
    /// the change shows, like Partner Center completing a 202 asynchronously (SYNC-ONLINE-01). Default 1: the read right
    /// after the write does not see it yet.
    /// </summary>
    public int AcceptedPatchVisibleAfterReads { get; set; } = 1;

    private readonly ConcurrentDictionary<string, (JsonObject Resource, int ReadsLeft)> _acceptedPatches = new();

    /// <summary>When true, every GET of a subscription that was PATCHed fails with 500 (a read right after a write that fails).</summary>
    public bool FailSubscriptionReadsAfterPatch { get; set; }

    private readonly ConcurrentDictionary<string, bool> _patched = new();

    /// <summary>QTY-REJECT-01: subscriptions whose GET by ID answers 500 (an unknown outcome, not a 404).</summary>
    public ConcurrentDictionary<string, bool> FailingSubscriptionReads { get; } = new();

    /// <summary>Makes every 202 change visible now (Partner Center finished applying it).</summary>
    public void CompleteAcceptedPatches()
    {
        foreach (var (id, pending) in _acceptedPatches)
        {
            SubscriptionResources[id] = pending.Resource;
            _acceptedPatches.TryRemove(id, out _);
        }
    }

    /// <summary>When set, subscription PATCHes answer with this status (after applying the change if <see cref="PatchAppliesBeforeFailing"/>).</summary>
    public HttpStatusCode? PatchFailureStatus { get; set; }

    public bool PatchAppliesBeforeFailing { get; set; }

    public IEnumerable<RecordedRequest> Writes => Requests.Where(r => r.Method != HttpMethod.Get);

    /// <summary>Artificial latency for subscription list calls, to observe concurrency.</summary>
    public TimeSpan SubscriptionDelay { get; set; }

    private int _inFlightSubscriptionCalls;

    public int MaxConcurrentSubscriptionCalls { get; private set; }

    public sealed record RecordedRequest(HttpMethod Method, string PathAndQuery, string? RequestId, string? CorrelationId, string? ContinuationToken, string? Authorization, string? Body = null);

    public static JsonObject SubscriptionResource(string id, int quantity, DateTimeOffset? cancellationAllowedUntil, params (int Quantity, DateTimeOffset AllowedUntil)[] refundable) =>
        new()
        {
            ["id"] = id,
            ["offerId"] = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
            ["quantity"] = quantity,
            ["status"] = "active",
            ["isTrial"] = false,
            ["autoRenewEnabled"] = true,
            ["cancellationAllowedUntilDate"] = cancellationAllowedUntil?.ToString("O"),
            ["refundableQuantity"] = new JsonObject
            {
                ["totalQuantity"] = refundable.Sum(r => r.Quantity),
                ["details"] = new JsonArray(refundable.Select(r => (JsonNode)new JsonObject
                {
                    ["quantity"] = r.Quantity,
                    ["allowedUntilDateTime"] = r.AllowedUntil.ToString("O"),
                }).ToArray()),
            },
            ["attributes"] = new JsonObject { ["objectType"] = "Subscription" },
        };

    public static PcCustomer Customer(Guid id, string name) => new(id.ToString(), new PcCompanyProfile(id.ToString(), "example.test", name), "reseller");

    public static PcSubscription Subscription(string id, string offerName, int quantity = 1, string status = "active") =>
        new(id, "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV", offerName, offerName, new PcProductType("OnlineServicesNCE", "OnlineServicesNCE"),
            quantity, "Licenses", status, "monthly", "P1M", true, false,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), null);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string? Header(string name) => request.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Enqueue(new RecordedRequest(request.Method, request.RequestUri!.PathAndQuery,
            Header("MS-RequestId"), Header("MS-CorrelationId"), Header("MS-ContinuationToken"), request.Headers.Authorization?.ToString(), body));

        if (ScriptedResponses.TryDequeue(out var scripted))
        {
            return scripted();
        }

        if (SubscriptionDelay > TimeSpan.Zero && request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/subscriptions", StringComparison.Ordinal))
        {
            var now = Interlocked.Increment(ref _inFlightSubscriptionCalls);
            lock (Requests)
            {
                MaxConcurrentSubscriptionCalls = Math.Max(MaxConcurrentSubscriptionCalls, now);
            }
            await Task.Delay(SubscriptionDelay, ct);
            Interlocked.Decrement(ref _inFlightSubscriptionCalls);
        }

        return HandleGraphBilling(request) ?? HandleWrite(request.Method, request.RequestUri.AbsolutePath, body, Header("MS-RequestId")) ?? Route(request, Header);
    }

    private HttpResponseMessage? HandleGraphBilling(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        var seg = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (request.Method == HttpMethod.Post && seg is ["v1.0", "reports", "partners", "billing", "reconciliation", "billed", "export"])
        {
            if (ExportRequestStatus is { } exportStatus)
            {
                return JsonResponse(exportStatus, new JsonObject { ["error"] = new JsonObject { ["code"] = exportStatus.ToString(), ["message"] = "Insufficient privileges for tenant 0000" } });
            }
            _exportPolls = 0;
            var accepted = new HttpResponseMessage(HttpStatusCode.Accepted);
            accepted.Headers.Location = new Uri("https://graph.test/v1.0/reports/partners/billing/operations/op-1");
            return accepted;
        }
        if (request.Method == HttpMethod.Get && seg is ["v1.0", "reports", "partners", "billing", "operations", var op])
        {
            if (OperationStatus is { } operationStatus)
            {
                return new HttpResponseMessage(operationStatus);
            }
            if (_exportPolls++ < ExportRunningPolls)
            {
                var running = JsonResponse(HttpStatusCode.OK, new JsonObject { ["id"] = op, ["status"] = "running" });
                running.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return running;
            }
            var result = new JsonObject { ["id"] = op, ["status"] = ExportStatusAfterRunning };
            if (ExportStatusAfterRunning == "succeeded")
            {
                result["resourceLocation"] = new JsonObject
                {
                    ["eTag"] = "etag-1",
                    ["dataFormat"] = "compressedJSON",
                    ["rootDirectory"] = "https://blob.test/recon/path",
                    ["sasToken"] = SasToken,
                    ["blobCount"] = 1,
                    ["blobs"] = new JsonArray(new JsonObject { ["name"] = "part-0001.json.gz", ["partitionValue"] = "default" }),
                };
            }
            else
            {
                result["error"] = new JsonObject { ["message"] = "export failed", ["code"] = "failed" };
            }
            return JsonResponse(HttpStatusCode.OK, result);
        }
        if (request.Method == HttpMethod.Get && uri.Host == "blob.test")
        {
            if (!uri.Query.Contains("sig=SUPER-SECRET-SIGNATURE"))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (BlobStatus is { } blobStatus)
            {
                return new HttpResponseMessage(blobStatus);
            }
            if (BlobBody is { } bytes)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
            {
                foreach (var record in ReconciliationRecords)
                {
                    writer.WriteLine(JsonSerializer.Serialize(record));
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(buffer.ToArray()) };
        }
        return null;
    }

    private HttpResponseMessage? HandleWrite(HttpMethod method, string path, string? body, string? requestId)
    {
        var seg = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (method == HttpMethod.Get && seg is ["v1", "customers", _, "subscriptions", var unreadable] && FailingSubscriptionReads.ContainsKey(unreadable))
        {
            return Error(HttpStatusCode.InternalServerError, 0, "Upstream error");
        }
        if (method == HttpMethod.Get && FailSubscriptionReadsAfterPatch && seg is ["v1", "customers", _, "subscriptions", var failing] && _patched.ContainsKey(failing))
        {
            return Error(HttpStatusCode.InternalServerError, 0, "Upstream error");
        }
        if (method == HttpMethod.Get && seg is ["v1", "customers", _, "subscriptions", var sid] && _acceptedPatches.TryGetValue(sid, out var accepted))
        {
            if (accepted.ReadsLeft <= 0)
            {
                SubscriptionResources[sid] = accepted.Resource;
                _acceptedPatches.TryRemove(sid, out _);
            }
            else
            {
                _acceptedPatches[sid] = (accepted.Resource, accepted.ReadsLeft - 1);
            }
        }
        if (method == HttpMethod.Get && seg is ["v1", "customers", _, "subscriptions", var sid2] && SubscriptionResources.TryGetValue(sid2, out var resource))
        {
            return JsonResponse(HttpStatusCode.OK, resource.DeepClone());
        }
        if (method == HttpMethod.Get && seg is ["v1", "customers", _, "carts", var getCart])
        {
            return Carts.TryGetValue(getCart, out var cart) ? JsonResponse(HttpStatusCode.OK, cart.DeepClone()) : Error(HttpStatusCode.NotFound, 800002, "Cart not found");
        }
        if (method == HttpMethod.Get && seg is ["v1", "customers", _, "orders"])
        {
            return OrdersFailure is { } ordersFailure ? Error(ordersFailure, 0, "Orders unavailable") : Page(Orders.ToList(), 0, int.MaxValue, null);
        }
        if (method == HttpMethod.Post && seg is ["v1", "customers", _, "carts"])
        {
            // Partner Center uses MS-RequestId for idempotency: the same ID gets the same cart back.
            var id = requestId is not null && CartsByRequestId.TryGetValue(requestId, out var known) ? known : Guid.NewGuid().ToString();
            var line = JsonNode.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body)?["lineItems"]?[0];
            var now = DateTimeOffset.UtcNow;
            var cart = Carts.GetOrAdd(id, _ =>
            {
                Interlocked.Increment(ref _cartsCreated);
                var catalogItemId = line?["catalogItemId"]?.GetValue<string>();
                var lineItem = new JsonObject { ["id"] = 0, ["catalogItemId"] = catalogItemId, ["quantity"] = line?["quantity"]?.GetValue<int>() ?? 0 };
                var availability = catalogItemId?.Split(':') is { Length: 3 } parts ? parts[2] : null;
                if (availability is not null && RetiredAvailabilities.ContainsKey(availability))
                {
                    lineItem["error"] = new JsonObject
                    {
                        ["errorCode"] = 400019,
                        ["errorDescription"] = $"Availability {availability} referenced by line item 0 was not found.",
                    };
                }
                return new JsonObject
                {
                    ["id"] = id,
                    ["status"] = "Active",
                    ["creationTimestamp"] = now.ToString("O"),
                    ["expirationTimestamp"] = now.AddDays(7).ToString("O"),
                    ["lineItems"] = line is null ? new JsonArray() : new JsonArray(lineItem),
                };
            });
            if (requestId is not null)
            {
                CartsByRequestId.TryAdd(requestId, id);
            }
            var created = cart.DeepClone().AsObject();
            if (!RetiredLineErrorShownOnCreate && created["lineItems"]?[0] is JsonObject createdLine)
            {
                createdLine.Remove("error");
            }
            return JsonResponse(HttpStatusCode.Created, created);
        }
        if (method == HttpMethod.Post && seg is ["v1", "customers", var customer, "carts", var cartId, "checkout"])
        {
            CheckoutCounts.AddOrUpdate(cartId, 1, (_, n) => n + 1);
            if (Carts.TryGetValue(cartId, out var withLines) && withLines["status"]!.GetValue<string>() != "Ordered" &&
                withLines["lineItems"]?[0]?["error"] is JsonObject lineError)
            {
                // Like Partner Center: the checkout is refused and the cart keeps the line's error.
                return Error(HttpStatusCode.BadRequest, RetiredCheckoutErrorCode, RetiredCheckoutErrorCode == 0
                    ? "The cart has errors."
                    : lineError["errorDescription"]!.GetValue<string>());
            }
            if (Carts.TryGetValue(cartId, out var checkedOut) && CheckoutOrderError is null)
            {
                lock (Orders)
                {
                    if (checkedOut["status"]!.GetValue<string>() != "Ordered")
                    {
                        checkedOut["status"] = "Ordered";
                        var item = checkedOut["lineItems"]![0]!;
                        Orders.Enqueue(new PcOrder("pc-order-" + cartId[..8], DateTimeOffset.UtcNow, "pending",
                            [new PcOrderLineItem(0, item["catalogItemId"]!.GetValue<string>(), "pc-sub-" + cartId[..8], item["quantity"]!.GetValue<int>())]));
                    }
                }
            }
            if (CheckoutOrderError is { } error)
            {
                return JsonResponse(HttpStatusCode.Created, new JsonObject
                {
                    ["orders"] = new JsonArray(),
                    ["orderErrors"] = new JsonArray(new JsonObject { ["code"] = "800002", ["description"] = error }),
                });
            }
            return JsonResponse(HttpStatusCode.Created, new JsonObject
            {
                ["orders"] = new JsonArray(new JsonObject
                {
                    ["id"] = "pc-order-" + cartId[..8],
                    ["referenceCustomerId"] = customer,
                    ["lineItems"] = new JsonArray(new JsonObject { ["lineItemNumber"] = 0, ["subscriptionId"] = "pc-sub-" + cartId[..8] }),
                    ["status"] = "pending",
                }),
            });
        }
        if (method == HttpMethod.Patch && seg is ["v1", "customers", _, "subscriptions", var patched])
        {
            var updated = JsonNode.Parse(body!)!.AsObject();
            _patched[patched] = true;
            if (PatchFailureStatus is { } failure)
            {
                if (PatchAppliesBeforeFailing)
                {
                    SubscriptionResources[patched] = updated;
                }
                return Error(failure, 0, "Upstream error");
            }
            if (PatchReturnsAccepted && AcceptedPatchVisibleAfterReads > 0)
            {
                // Completed later: the next reads still show the previous resource.
                _acceptedPatches[patched] = (updated, AcceptedPatchVisibleAfterReads);
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            SubscriptionResources[patched] = updated;
            return JsonResponse(PatchReturnsAccepted ? HttpStatusCode.Accepted : HttpStatusCode.OK, updated.DeepClone());
        }
        return null;
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, JsonNode body) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    private HttpResponseMessage Route(HttpRequestMessage request, Func<string, string?> Header)
    {
        var path = request.RequestUri!.AbsolutePath.TrimEnd('/');
        var query = HttpUtility.ParseQueryString(request.RequestUri.Query);

        if (path.EndsWith("/v1/customers", StringComparison.Ordinal))
        {
            var size = int.Parse(query["size"] ?? "100");
            var offset = int.TryParse(Header("MS-ContinuationToken"), out var o) ? o : 0;
            return Page(Customers, offset, size, "/v1/customers?size=" + size + "&seekOperation=Next");
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // PLAN-TAGS-01: one customer (read for its tags when the list does not carry them).
        if (segments is ["v1", "customers", var oneId] && Guid.TryParse(oneId, out _))
        {
            var one = Customers.FirstOrDefault(c => string.Equals(c.Id, oneId, StringComparison.OrdinalIgnoreCase));
            return one is null ? Error(HttpStatusCode.NotFound, 600001, "Customer not found")
                : JsonResponse(HttpStatusCode.OK, System.Text.Json.JsonSerializer.SerializeToNode(CustomerById.TryGetValue(oneId, out var full) ? full : one, WebJson)!);
        }
        if (segments is ["v1", "customers", var customerId, "subscriptions"] && Guid.TryParse(customerId, out var tenantId))
        {
            if (FailingCustomers.TryGetValue(tenantId, out var status))
            {
                return Error(status, 900123, "Forbidden");
            }
            var subs = Subscriptions.TryGetValue(tenantId, out var list) ? list : [];
            return Page(subs, 0, int.MaxValue, null);
        }

        var productSegments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (productSegments is ["v1", "products", var productId, "skus"])
        {
            if (FailingSkuProducts.ContainsKey(productId))
            {
                return Error(HttpStatusCode.InternalServerError, 0, "Upstream error");
            }
            return Skus.TryGetValue(productId, out var skus) ? Page(skus, 0, int.MaxValue, null) : Error(HttpStatusCode.NotFound, 400013, "Product not found");
        }
        if (productSegments is ["v1", "products", var pid, "skus", var skuId, "availabilities"])
        {
            if (AvailabilitiesFailure is { } availabilitiesFailure)
            {
                return Error(availabilitiesFailure, 0, "Catalog unavailable");
            }
            var served = Availabilities.TryGetValue($"{pid}/{skuId}", out var list) ? list : AvailabilityFallback?.Invoke(pid, skuId) ?? [];
            return Page(served, 0, int.MaxValue, null);
        }

        if (path.EndsWith("/v1/invoices", StringComparison.Ordinal))
        {
            return InvoicesFailure is { } failure ? Error(failure, 400017, "Invoices are not available") : Page(Invoices, 0, int.MaxValue, null);
        }

        if (path.EndsWith("/v1/products", StringComparison.Ordinal))
        {
            var items = Products.Where(p => p.Country == query["country"] && p.View == query["targetView"]).Select(p => p.Product).ToList();
            return Page(items, 0, int.MaxValue, null);
        }

        return Error(HttpStatusCode.NotFound, 600001, "Not found");
    }

    private static HttpResponseMessage Page<T>(IReadOnlyList<T> source, int offset, int size, string? nextUri)
    {
        var items = source.Skip(offset).Take(size).ToList();
        var hasMore = offset + items.Count < source.Count;
        object? next = hasMore && nextUri is not null
            ? new { uri = nextUri, method = "GET", headers = new[] { new { key = "MS-ContinuationToken", value = (offset + items.Count).ToString() } } }
            : null;
        var body = new { totalCount = source.Count, items, links = new { next }, attributes = new { objectType = "Collection" } };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"),
        };
    }

    public static HttpResponseMessage Error(HttpStatusCode status, int code, string description) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { code, description }, Json), Encoding.UTF8, "application/json"),
        };
}

public sealed class FakeGraphTokenProvider : CspCommerce.Api.Billing.IGraphTokenProvider
{
    public ValueTask<string> GetTokenAsync(CancellationToken ct) => ValueTask.FromResult("fake-graph-token");
}

public sealed class FakeTokenProvider : IPartnerCenterTokenProvider
{
    public const string Token = "fake-test-token";
    public ValueTask<string> GetTokenAsync(CancellationToken ct) => ValueTask.FromResult(Token);
}

public sealed class RecordingRetryDelay : IRetryDelay
{
    public ConcurrentQueue<TimeSpan> Delays { get; } = new();

    public Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        Delays.Enqueue(delay);
        return Task.CompletedTask;
    }
}

/// <summary>A clock a test can set; timers still run in real time.</summary>
public sealed class SettableTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
