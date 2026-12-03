namespace Arena.Application.Interfaces;

/// <summary>Sends a plain notification email. Implemented in Infrastructure (SMTP).</summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}