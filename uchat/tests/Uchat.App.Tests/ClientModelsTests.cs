using System.Text.Json;
using UChat.App.Models;
using UChat.App.Services;

namespace UChat.App.Tests;

[Collection("StaticAppState")]
public sealed class ClientModelsTests : IDisposable
{
    public ClientModelsTests()
    {
        AuthSession.Clear();
    }

    public void Dispose()
    {
        AuthSession.Clear();
    }

    #region ChatConversation

    [Theory]
    [InlineData("", "?")]
    [InlineData("   \t\n  ", "?")]
    [InlineData("alice", "A")]
    [InlineData("alice smith", "AS")]
    [InlineData("  bob   jones  ", "BJ")]
    [InlineData("John Ronald Reuel Tolkien", "JR")]
    [InlineData("кароліна собко", "КС")]
    public void ChatConversation_Initials_ExtractsUpToTwoUppercaseLettersOrFallback(
        string displayName,
        string expectedInitials)
    {
        var conversation = new ChatConversation { DisplayName = displayName };

        Assert.Equal(expectedInitials, conversation.Initials);
    }

    [Theory]
    [InlineData("Group", "Owner", true, true, "G", "Group - Owner")]
    [InlineData("Group", "Member", true, false, "G", "Group - Member")]
    [InlineData("Group", null, true, false, "G", "Group - Member")]
    [InlineData("Group", "owner", true, false, "G", "Group - owner")]
    [InlineData("Direct", "Owner", false, false, "D", "Direct message")]
    [InlineData("Direct", null, false, false, "D", "Direct message")]
    [InlineData("group", "Owner", false, false, "D", "Direct message")]
    [InlineData("", null, false, false, "D", "Direct message")]
    public void ChatConversation_RoleAndTypeFlags_EvaluateConsistently(
        string type,
        string? role,
        bool expectedIsGroup,
        bool expectedIsOwner,
        string expectedIcon,
        string expectedSubtitle)
    {
        var conversation = new ChatConversation
        {
            Type = type,
            MyRole = role,
            DisplayName = "Dev Team"
        };

        Assert.Equal(expectedIsGroup, conversation.IsGroup);
        Assert.Equal(expectedIsOwner, conversation.IsOwner);
        Assert.Equal(expectedIcon, conversation.ConversationIcon);
        Assert.Equal(expectedSubtitle, conversation.Subtitle);
        Assert.Equal("Dev Team", conversation.ToString());
    }

    #endregion

    #region ChatMessage

    [Fact]
    public void ChatMessage_IsOwnMessage_RequiresAuthenticatedAccountIdAndExactOrdinalMatch()
    {
        var msg = new ChatMessage { SenderAccountId = "" };

        // Without authorization, even an empty SenderAccountId is not considered one's own message
        Assert.False(msg.IsOwnMessage);

        AuthSession.SetToken(CreateUnsignedJwt("""{"sub":"acc_42"}"""));

        Assert.False(new ChatMessage { SenderAccountId = "acc_99" }.IsOwnMessage);
        Assert.False(new ChatMessage { SenderAccountId = "ACC_42" }.IsOwnMessage);
        Assert.True(new ChatMessage { SenderAccountId = "acc_42" }.IsOwnMessage);
    }

    [Fact]
    public void ChatMessage_IsEdited_ReflectsEditedAtUtcPresence()
    {
        var unedited = new ChatMessage { EditedAtUtc = null };
        var edited = new ChatMessage { EditedAtUtc = DateTime.UtcNow };

        Assert.False(unedited.IsEdited);
        Assert.True(edited.IsEdited);
    }

    [Theory]
    [InlineData(2026, 12, 2, 0, 0, DateTimeKind.Utc)]
    [InlineData(2026, 12, 2, 14, 35, DateTimeKind.Utc)]
    [InlineData(2026, 12, 2, 23, 59, DateTimeKind.Unspecified)]
    public void ChatMessage_DisplayTime_FormatsUtcTimestampInLocal24HourFormat(
    int year,
    int month,
    int day,
    int hour,
    int minute,
    DateTimeKind kind)
    {
        var rawTimestamp = new DateTime(
            year, month, day, hour, minute, 0, kind);

        var expected = DateTime.SpecifyKind(rawTimestamp, DateTimeKind.Utc)
            .ToLocalTime()
            .ToString("dd.MM HH:mm");

        var msg = new ChatMessage
        {
            CreatedAtUtc = rawTimestamp
        };

        Assert.Equal(expected, msg.DisplayTime);

        Assert.Matches(
            @"^\d{2}\.\d{2} \d{2}:\d{2}$",
            msg.DisplayTime);
    }

    [Fact]
    public void ChatMessage_JsonSerialization_OmitsComputedJsonIgnoreProperties()
    {
        AuthSession.SetToken(CreateUnsignedJwt("""{"sub":"acc_1"}"""));

        var msg = new ChatMessage
        {
            MessageId = Guid.NewGuid(),
            ConversationId = Guid.NewGuid(),
            SenderAccountId = "acc_1",
            Content = "Hello!",
            CreatedAtUtc = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc),
            EditedAtUtc = new DateTime(2026, 12, 2, 12, 5, 0, DateTimeKind.Utc),
            SenderLabel = "You"
        };

        var json = JsonSerializer.Serialize(msg);

        Assert.DoesNotContain(nameof(ChatMessage.IsOwnMessage), json);
        Assert.DoesNotContain(nameof(ChatMessage.IsEdited), json);
        Assert.DoesNotContain(nameof(ChatMessage.SenderLabel), json);
        Assert.DoesNotContain(nameof(ChatMessage.DisplayTime), json);
    }

    #endregion

    #region ChatPreview & MessageDeletedEvent

    [Fact]
    public void ChatPreview_InitializesProperties_AndRaisesNotificationsOnUpdate()
    {
        var preview = new ChatPreview("Alice", "AL", "Hi!", "10:15");
        var changedProps = new List<string?>();
        preview.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        Assert.Equal("Alice", preview.Name);
        Assert.Equal("AL", preview.AvatarInitials);
        Assert.Equal("Hi!", preview.LastMessage);
        Assert.Equal("10:15", preview.Time);
        Assert.Empty(preview.Messages);

        preview.LastMessage = "Updated text";
        preview.Time = "10:16";

        Assert.Contains(nameof(ChatPreview.LastMessage), changedProps);
        Assert.Contains(nameof(ChatPreview.Time), changedProps);
    }

    [Fact]
    public void MessageDeletedEvent_RoundTripsJsonSerialization()
    {
        var original = new MessageDeletedEvent
        {
            ConversationId = Guid.NewGuid(),
            MessageId = Guid.NewGuid()
        };

        var json = JsonSerializer.Serialize(original);
        var restored = JsonSerializer.Deserialize<MessageDeletedEvent>(json);

        Assert.NotNull(restored);
        Assert.Equal(original.ConversationId, restored.ConversationId);
        Assert.Equal(original.MessageId, restored.MessageId);
    }

    #endregion

    private static string CreateUnsignedJwt(string payloadJson)
    {
        var header = Base64UrlEncode("""{"alg":"none","typ":"JWT"}""");
        var payload = Base64UrlEncode(payloadJson);
        return $"{header}.{payload}.";
    }

    private static string Base64UrlEncode(string text)
    {
        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
