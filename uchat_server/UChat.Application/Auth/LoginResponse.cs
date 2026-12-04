namespace UChat.Application.Auth;

public sealed record LoginResponse(
    string AccessToken,
    string TokenType,
    int ExpiresIn,
    string? RefreshToken = null,
    Guid? SessionId = null,
    DateTime? RefreshTokenExpiresAtUtc = null);
