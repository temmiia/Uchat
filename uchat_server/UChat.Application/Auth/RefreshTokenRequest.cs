namespace UChat.Application.Auth;

public sealed record RefreshTokenRequest(
    Guid SessionId,
    string RefreshToken);
