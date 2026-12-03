using System.Net;
using System.Net.Mail;
using Arena.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Arena.Infrastructure.Email;

/// <summary>
/// Sends notification email over SMTP. Host/credentials come from configuration (Email:*) or environment
/// variables (Email__Host, Email__UserName, Email__Password, ...); no secrets live in code.
/// When SMTP is not configured the message is dropped with a warning instead of failing the request.
/// </summary>
public sealed class SmtpEmailSender(IConfiguration config, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        var host = config["Email:Host"];
        var from = config["Email:FromAddress"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
        {
            logger.LogWarning("Email is not configured (Email:Host/Email:FromAddress); message to {Recipient} was dropped.", to);
            return;
        }

        using var message = new MailMessage
        {
            From = new MailAddress(from, config["Email:FromName"] ?? "Arena"),
            Subject = subject,
            Body = body,
            IsBodyHtml = false
        };
        message.To.Add(to);

        using var client = new SmtpClient(host, config.GetValue("Email:Port", 587))
        {
            EnableSsl = config.GetValue("Email:UseSsl", true)
        };
        var userName = config["Email:UserName"];
        if (!string.IsNullOrEmpty(userName))
            client.Credentials = new NetworkCredential(userName, config["Email:Password"]);

        await client.SendMailAsync(message, ct);
    }
}