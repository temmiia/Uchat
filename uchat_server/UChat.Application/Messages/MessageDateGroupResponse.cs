namespace UChat.Application.Messages;

public sealed record MessageDateGroupResponse(
    DateOnly Date,
    IReadOnlyList<MessageResponse> Messages);
