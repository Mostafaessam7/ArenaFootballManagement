using System.ComponentModel.DataAnnotations;

namespace Arena.Application.Features.Auth;

public sealed record ResetPasswordRequest(
    [Required] string ResetToken,
    [Required, StringLength(128, MinimumLength = 12)] string NewPassword);