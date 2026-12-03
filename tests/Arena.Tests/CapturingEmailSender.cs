using Arena.Application.Interfaces;

namespace Arena.Tests;

/// <summary>Captures outbound email so tests can read the OTP without sending it anywhere.</summary>
public sealed class CapturingEmailSender : IEmailSender
{
    public List<(string To, string Subject, string Body)> Sent { get; } = [];

    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        Sent.Add((to, subject, body));
        return Task.CompletedTask;
    }
}