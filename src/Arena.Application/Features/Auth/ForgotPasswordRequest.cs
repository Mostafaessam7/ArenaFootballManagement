using System.ComponentModel.DataAnnotations;

namespace Arena.Application.Features.Auth;

public sealed record ForgotPasswordRequest(
    [Required, EmailAddress, StringLength(256)] string Email);