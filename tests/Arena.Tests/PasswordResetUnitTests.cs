using System.Text.RegularExpressions;
using Arena.Api.Auth;
using Arena.Application.Common;
using Arena.Application.Features.Auth;
using Arena.Domain.Entities;
using Arena.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Arena.Tests;

public sealed class PasswordResetUnitTests
{
    private const string SigningKey = "Unit-test-signing-key-that-is-long-enough-1234567890";

    private static IConfiguration Config(int maxAttempts = 5) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = SigningKey,
            ["Jwt:Issuer"] = "Arena.Api",
            ["Jwt:Audience"] = "Arena.Client",
            ["PasswordReset:OtpDigits"] = "6",
            ["PasswordReset:OtpLifetimeMinutes"] = "10",
            ["PasswordReset:MaxAttempts"] = maxAttempts.ToString(),
            ["PasswordReset:ResetTokenLifetimeMinutes"] = "10"
        }).Build();

    private static (PasswordResetService Service, CapturingEmailSender Email) Build(TestDatabase f, int maxAttempts = 5)
    {
        f.Clock.Utc = DateTime.UtcNow; // the JWT handler validates lifetime against the real clock
        var email = new CapturingEmailSender();
        var service = new PasswordResetService(new UnitOfWork(f.Db), new PasswordHasher<UserAccount>(), email, Config(maxAttempts), f.Clock);
        return (service, email);
    }

    private static string ExtractOtp(string body) => Regex.Match(body, @"\b(\d{6})\b").Groups[1].Value;

    [Fact]
    public async Task FullFlow_EmailsOtp_StoresHash_IssuesToken_AndChangesPassword()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f);

        await service.RequestAsync(new ForgotPasswordRequest(f.Fan.Email), default);
        var otp = ExtractOtp(Assert.Single(email.Sent).Body);
        Assert.Equal(6, otp.Length);

        var row = await f.Db.PasswordResets.SingleAsync();
        Assert.NotEqual(otp, row.OtpHash);                 // only the hash is stored
        Assert.True(row.ExpiresAtUtc > f.Clock.Utc);

        var token = await service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, otp), default);
        Assert.False(string.IsNullOrWhiteSpace(token.ResetToken));

        await service.ResetAsync(new ResetPasswordRequest(token.ResetToken, "Brand-new-password-1"), default);

        var user = await f.Db.Users.SingleAsync(x => x.Id == f.Fan.Id);
        Assert.Equal(PasswordVerificationResult.Success,
            new PasswordHasher<UserAccount>().VerifyHashedPassword(user, user.PasswordHash, "Brand-new-password-1"));
    }

    [Fact]
    public async Task Forgot_UnknownEmail_IsGeneric_AndSendsNothing()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f);

        var response = await service.RequestAsync(new ForgotPasswordRequest("nobody@test.invalid"), default);

        Assert.Contains("registered", response.Message);
        Assert.Empty(email.Sent);
        Assert.Empty(await f.Db.PasswordResets.ToListAsync());
    }

    [Fact]
    public async Task Verify_ExpiredOtp_IsRejected()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f);
        await service.RequestAsync(new ForgotPasswordRequest(f.Fan.Email), default);
        var otp = ExtractOtp(Assert.Single(email.Sent).Body);

        var row = await f.Db.PasswordResets.SingleAsync();
        row.ExpiresAtUtc = f.Clock.Utc.AddMinutes(-1);
        await f.Db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<BusinessException>(() => service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, otp), default));
        Assert.Equal("invalid_otp", error.Code);
    }

    [Fact]
    public async Task Verify_WrongOtp_CountsAttempts_AndBlocksAtLimit()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f, maxAttempts: 3);
        await service.RequestAsync(new ForgotPasswordRequest(f.Fan.Email), default);
        var otp = ExtractOtp(Assert.Single(email.Sent).Body);
        var wrong = otp == "000000" ? "111111" : "000000";

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<BusinessException>(() => service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, wrong), default));

        var blocked = await Assert.ThrowsAsync<BusinessException>(() => service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, wrong), default));
        Assert.Equal("too_many_attempts", blocked.Code);
    }

    [Fact]
    public async Task Verify_ReusedOtp_IsRejected()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f);
        await service.RequestAsync(new ForgotPasswordRequest(f.Fan.Email), default);
        var otp = ExtractOtp(Assert.Single(email.Sent).Body);

        await service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, otp), default);
        var error = await Assert.ThrowsAsync<BusinessException>(() => service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, otp), default));
        Assert.Equal("invalid_otp", error.Code);
    }

    [Fact]
    public async Task Reset_ReusedToken_IsRejected()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f);
        await service.RequestAsync(new ForgotPasswordRequest(f.Fan.Email), default);
        var otp = ExtractOtp(Assert.Single(email.Sent).Body);
        var token = await service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, otp), default);

        await service.ResetAsync(new ResetPasswordRequest(token.ResetToken, "First-new-password-1"), default);
        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ResetAsync(new ResetPasswordRequest(token.ResetToken, "Second-new-password-2"), default));
        Assert.Equal("invalid_reset_token", error.Code);
    }

    [Fact]
    public async Task Reset_ExpiredTokenState_IsRejected()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, email) = Build(f);
        await service.RequestAsync(new ForgotPasswordRequest(f.Fan.Email), default);
        var otp = ExtractOtp(Assert.Single(email.Sent).Body);
        var token = await service.VerifyAsync(new VerifyOtpRequest(f.Fan.Email, otp), default);

        var row = await f.Db.PasswordResets.SingleAsync();
        row.ResetTokenExpiresAtUtc = f.Clock.Utc.AddMinutes(-1);
        await f.Db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ResetAsync(new ResetPasswordRequest(token.ResetToken, "Any-new-password-123"), default));
        Assert.Equal("invalid_reset_token", error.Code);
    }

    [Fact]
    public async Task Reset_TokenWithoutResetPurpose_IsRejected()
    {
        await using var f = await TestDatabase.CreateAsync();
        var (service, _) = Build(f);

        var creds = new Microsoft.IdentityModel.Tokens.SigningCredentials(
            new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(SigningKey)),
            Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256);
        var forged = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken("Arena.Api", "Arena.Client",
            new[] { new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub, f.Fan.Id.ToString()) },
            notBefore: f.Clock.Utc, expires: f.Clock.Utc.AddMinutes(10), signingCredentials: creds);
        var raw = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(forged);

        var error = await Assert.ThrowsAsync<BusinessException>(() =>
            service.ResetAsync(new ResetPasswordRequest(raw, "Any-new-password-123"), default));
        Assert.Equal("invalid_reset_token", error.Code);
    }
}