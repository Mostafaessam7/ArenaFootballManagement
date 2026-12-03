using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Arena.Infrastructure.Persistence.Configurations;

/// <summary>One-time codes for password reset; only the hash is stored, never the plain OTP.</summary>
public sealed class PasswordResetConfiguration : IEntityTypeConfiguration<PasswordReset>
{
    public void Configure(EntityTypeBuilder<PasswordReset> e)
    {
        // A verified row always carries the token it was exchanged for; an open row never does.
        e.ToTable("PasswordResets", t =>
        {
            t.HasCheckConstraint("CK_PasswordReset_Attempts", "[Attempts] >= 0");
            t.HasCheckConstraint("CK_PasswordReset_State",
                "([VerifiedUtc] IS NULL AND [ResetTokenId] IS NULL AND [ResetTokenExpiresAtUtc] IS NULL) OR " +
                "([VerifiedUtc] IS NOT NULL AND [ResetTokenId] IS NOT NULL AND [ResetTokenExpiresAtUtc] IS NOT NULL)");
        });
        e.Property(x => x.OtpHash).HasMaxLength(512).IsRequired();
        e.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId);
        e.HasIndex(x => x.UserId);
        e.HasIndex(x => x.ResetTokenId);
    }
}
