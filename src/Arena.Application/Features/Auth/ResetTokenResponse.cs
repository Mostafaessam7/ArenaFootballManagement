namespace Arena.Application.Features.Auth;

/// <summary>A short-lived token that is valid only for the reset-password step.</summary>
public sealed record ResetTokenResponse(string ResetToken, DateTime ExpiresAtUtc);