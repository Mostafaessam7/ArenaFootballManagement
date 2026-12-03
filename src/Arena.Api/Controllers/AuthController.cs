using Arena.Api.Auth;
using Arena.Application.Features.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Arena.Api.Controllers;

[ApiController, Route("api/v1/auth"), EnableRateLimiting("auth")]
public sealed class AuthController(AuthService auth, PasswordResetService passwordReset) : ArenaController
{
    [HttpPost("register")]
    public Task<AuthResponse> Register(RegisterRequest request, CancellationToken ct) => auth.RegisterAsync(request, ct);

    [HttpPost("login")]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken ct) => auth.LoginAsync(request, ct);

    /// <summary>Requests a reset code. The response is identical whether or not the address is registered.</summary>
    [HttpPost("forgot-password")]
    public Task<ForgotPasswordResponse> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct) =>
        passwordReset.RequestAsync(request, ct);

    /// <summary>Verifies the emailed OTP and returns a short-lived, reset-only token.</summary>
    [HttpPost("verify-reset-otp")]
    public Task<ResetTokenResponse> VerifyResetOtp(VerifyOtpRequest request, CancellationToken ct) =>
        passwordReset.VerifyAsync(request, ct);

    /// <summary>Consumes the reset token and sets the new password.</summary>
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        await passwordReset.ResetAsync(request, ct);
        return NoContent();
    }
}
