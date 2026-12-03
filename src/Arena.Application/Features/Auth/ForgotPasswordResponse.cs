namespace Arena.Application.Features.Auth;

/// <summary>Deliberately generic so callers cannot discover whether an address is registered.</summary>
public sealed record ForgotPasswordResponse(string Message);