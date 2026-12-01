using System.Collections.Concurrent;
using CspCommerce.Api.Notifications;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>
/// NOTIFY-EMAIL-01: records the emails the API would send instead of calling Azure Communication Services (or Graph). Every
/// test host uses it, so no test can ever reach a real email service.
/// </summary>
public sealed class FakeEmailTransport : IEmailTransport
{
    public ConcurrentQueue<OutgoingEmail> Sent { get; } = new();

    /// <summary>The next this many sends fail as if ACS answered 503.</summary>
    public int FailuresLeft { get; set; }

    public int Attempts { get; private set; }

    public string Name => "fake";

    public Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        Attempts++;
        if (FailuresLeft > 0)
        {
            FailuresLeft--;
            throw new NotificationDeliveryException("ACS Email respondió 503 (ServiceUnavailable).");
        }
        Sent.Enqueue(email);
        return Task.CompletedTask;
    }
}
