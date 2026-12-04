namespace UChat.App.Models;

public sealed record EncryptionMemberResponse(
    string AccountId,
    string Username,
    string Role);
