using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Arena.Application.Features.Auth;
using Xunit;

namespace Arena.Tests;

public sealed class PasswordResetApiTests
{
    [Fact]
    public async Task PasswordReset_EndToEnd_ThroughHttp_AndResetTokenIsNotAnAccessToken()
    {
        await using var factory = new ArenaFactory();
        await factory.InitializeAsync();
        using var client = factory.CreateClient();

        (await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("Reset Fan", "reset@example.test", "Original-password-123"))).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync("/api/v1/auth/forgot-password",
            new ForgotPasswordRequest("reset@example.test"))).EnsureSuccessStatusCode();
        var otp = Regex.Match(Assert.Single(factory.Email.Sent).Body, @"\b(\d{6})\b").Groups[1].Value;

        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-reset-otp", new VerifyOtpRequest("reset@example.test", otp));
        verify.EnsureSuccessStatusCode();
        var resetToken = (await verify.Content.ReadFromJsonAsync<ResetTokenResponse>())!.ResetToken;

        // A reset token must not authenticate ordinary requests.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resetToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/bookings/mine")).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(resetToken, "Brand-new-password-456"))).StatusCode);

        // Old password no longer works; the new one does.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("reset@example.test", "Original-password-123"))).StatusCode);
        (await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("reset@example.test", "Brand-new-password-456"))).EnsureSuccessStatusCode();

        // Unknown address answers like a success and sends nothing.
        (await client.PostAsJsonAsync("/api/v1/auth/forgot-password",
            new ForgotPasswordRequest("nobody@example.test"))).EnsureSuccessStatusCode();
        Assert.Single(factory.Email.Sent);
    }
}