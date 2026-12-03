using System.ComponentModel.DataAnnotations;

namespace Arena.Application.Features.Auth;

public sealed record VerifyOtpRequest(
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, RegularExpression("^[0-9]{4,8}$", ErrorMessage = "The code must be 4 to 8 digits.")] string Otp);