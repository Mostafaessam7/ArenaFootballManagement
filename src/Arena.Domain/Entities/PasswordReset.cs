namespace Arena.Domain.Entities;

/// <summary>
/// A one-time password issued for self-service password reset. Only the hash of the OTP is stored.
/// The row also tracks the short-lived reset token the OTP was exchanged for, so both stay single-use.
/// </summary>
public sealed class PasswordReset : Entity
{
    public int UserId { get; set; }
    public string OtpHash { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? VerifiedUtc { get; set; }
    public Guid? ResetTokenId { get; set; }
    public DateTime? ResetTokenExpiresAtUtc { get; set; }
    public DateTime? ResetCompletedUtc { get; set; }
}