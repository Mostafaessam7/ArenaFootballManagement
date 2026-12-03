using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Arena.Application.Features.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;

namespace Arena.Api.Auth;

/// <summary>
/// Self-service password reset (complements the existing register/login in <see cref="AuthService"/>).
/// A numeric OTP is emailed and stored only as a hash; verifying it issues a short-lived JWT valid for the
/// reset step alone. The OTP and the token are both single-use, and the existing hasher is reused throughout.
/// </summary>
public sealed class PasswordResetService(IUnitOfWork uow, IPasswordHasher<UserAccount> hasher,
    IEmailSender email, IConfiguration config, TimeProvider clock)
{
    private int OtpDigits => Math.Clamp(config.GetValue("PasswordReset:OtpDigits", 6), 4, 8);
    private int OtpLifetimeMinutes => config.GetValue("PasswordReset:OtpLifetimeMinutes", 10);
    private int MaxAttempts => config.GetValue("PasswordReset:MaxAttempts", 5);
    private int ResetTokenLifetimeMinutes => config.GetValue("PasswordReset:ResetTokenLifetimeMinutes", 10);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Always answers the same way so the endpoint never reveals whether the email exists.</summary>
    public async Task<ForgotPasswordResponse> RequestAsync(ForgotPasswordRequest request, CancellationToken ct)
    {
        var normalized = request.Email.Trim().ToUpperInvariant();
        var user = await uow.Repository<UserAccount>().FindAsync(x => x.NormalizedEmail == normalized, ct);
        if (user is not null && user.IsActive)
        {
            var otp = GenerateOtp();
            await uow.InTransactionAsync(async () =>
            {
                // Retire any code still open for this user so only the newest OTP is accepted.
                var open = await uow.Repository<PasswordReset>().ListTrackedAsync(
                    x => x.UserId == user.Id && x.VerifiedUtc == null && x.ResetCompletedUtc == null && x.ExpiresAtUtc > Now,
                    ct);
                foreach (var row in open) row.ExpiresAtUtc = Now;

                uow.Repository<PasswordReset>().Add(new PasswordReset
                {
                    UserId = user.Id,
                    OtpHash = hasher.HashPassword(user, otp),
                    ExpiresAtUtc = Now.AddMinutes(OtpLifetimeMinutes)
                });
                await uow.SaveChangesAsync(ct);
                return true;
            }, ct);

            await email.SendAsync(user.Email, "Your Arena password reset code",
                $"Your password reset code is {otp}. It expires in {OtpLifetimeMinutes} minutes. " +
                "If you did not request a reset, you can ignore this email.", ct);
        }
        return new ForgotPasswordResponse("If the address is registered, a password reset code has been sent.");
    }

    /// <summary>Checks the OTP (owner, expiry, single use, attempt limit) and issues a reset-only token.</summary>
    public async Task<ResetTokenResponse> VerifyAsync(VerifyOtpRequest request, CancellationToken ct)
    {
        var normalized = request.Email.Trim().ToUpperInvariant();
        var user = await uow.Repository<UserAccount>().FindAsync(x => x.NormalizedEmail == normalized, ct);
        if (user is null || !user.IsActive) throw InvalidCode();

        var reset = (await uow.Repository<PasswordReset>().ListTrackedAsync(
                x => x.UserId == user.Id && x.VerifiedUtc == null && x.ResetCompletedUtc == null && x.ExpiresAtUtc > Now,
                ct))
            .OrderByDescending(x => x.Id).FirstOrDefault();
        if (reset is null) throw InvalidCode();
        if (reset.Attempts >= MaxAttempts)
            throw new BusinessException(400, "too_many_attempts", "Too many incorrect attempts. Request a new code.");

        if (hasher.VerifyHashedPassword(user, reset.OtpHash, request.Otp.Trim()) == PasswordVerificationResult.Failed)
        {
            reset.Attempts++;
            await uow.SaveChangesAsync(ct);
            throw InvalidCode();
        }

        // The OTP is consumed here; the reset token it produces is valid for one password change.
        return await uow.InTransactionAsync(async () =>
        {
            var tokenId = Guid.NewGuid();
            var expires = Now.AddMinutes(ResetTokenLifetimeMinutes);
            reset.VerifiedUtc = Now;
            reset.ResetTokenId = tokenId;
            reset.ResetTokenExpiresAtUtc = expires;
            await uow.SaveChangesAsync(ct);
            return new ResetTokenResponse(CreateResetToken(user, tokenId, expires), expires);
        }, ct);
    }

    /// <summary>Validates the reset token (signature, lifetime, purpose, single use) and changes the password.</summary>
    public async Task ResetAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        var principal = ValidateResetToken(request.ResetToken);
        if (!int.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var userId) ||
            !Guid.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value, out var tokenId))
            throw InvalidToken();

        await uow.InTransactionAsync(async () =>
        {
            var reset = await uow.Repository<PasswordReset>().FindAsync(x => x.ResetTokenId == tokenId, ct);
            if (reset is null || reset.UserId != userId || reset.VerifiedUtc is null || reset.ResetCompletedUtc is not null ||
                reset.ResetTokenExpiresAtUtc is null || reset.ResetTokenExpiresAtUtc <= Now)
                throw InvalidToken();

            var user = await uow.Repository<UserAccount>().GetAsync(userId, ct);
            if (user is null || !user.IsActive) throw InvalidToken();

            user.PasswordHash = hasher.HashPassword(user, request.NewPassword);
            reset.ResetCompletedUtc = Now;   // marks the token used so it cannot be replayed
            await uow.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    private string GenerateOtp()
    {
        var max = (int)Math.Pow(10, OtpDigits);
        return RandomNumberGenerator.GetInt32(0, max).ToString($"D{OtpDigits}");
    }

    private string CreateResetToken(UserAccount user, Guid tokenId, DateTime expires)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim("purpose", "password_reset"),
            new Claim(JwtRegisteredClaimNames.Jti, tokenId.ToString())
        };
        var token = new JwtSecurityToken(config["Jwt:Issuer"], config["Jwt:Audience"], claims,
            notBefore: Now, expires: expires, signingCredentials: Signing());
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private ClaimsPrincipal ValidateResetToken(string token)
    {
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
            ValidIssuer = config["Jwt:Issuer"], ValidAudience = config["Jwt:Audience"],
            IssuerSigningKey = Signing().Key, NameClaimType = JwtRegisteredClaimNames.Sub,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var principal = handler.ValidateToken(token, parameters, out _);
            if (principal.FindFirst("purpose")?.Value != "password_reset") throw InvalidToken();
            return principal;
        }
        catch (SecurityTokenException) { throw InvalidToken(); }
    }

    private SigningCredentials Signing()
    {
        var key = config["Jwt:SigningKey"] ?? throw new InvalidOperationException("Jwt:SigningKey is required.");
        return new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);
    }

    private static BusinessException InvalidCode() => new(400, "invalid_otp", "Invalid or expired code.");
    private static BusinessException InvalidToken() => new(400, "invalid_reset_token", "The reset token is invalid or has expired.");
}