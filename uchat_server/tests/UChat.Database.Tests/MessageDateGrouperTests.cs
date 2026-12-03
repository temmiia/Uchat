using UChat.Application.Messages;

namespace UChat.Database.Tests;

public sealed class MessageDateGrouperTests
{
    private static readonly Guid ConversationId = Guid.NewGuid();

    private static MessageResponse CreateMessage(
        DateTime createdAtUtc,
        string content = "Test message")
    {
        return new MessageResponse(
            MessageId: Guid.NewGuid(),
            ConversationId: ConversationId,
            SenderAccountId: "alice",
            Content: content,
            CreatedAtUtc: createdAtUtc,
            EditedAtUtc: null,
            ClientMessageId: null);
    }

    [Fact]
    public void Group_EmptyHistory_ReturnsEmptyList()
    {
        var result = MessageDateGrouper.Group(
            Array.Empty<MessageResponse>(),
            TimeZoneInfo.Utc);

        Assert.Empty(result);
    }

    [Fact]
    public void Group_SingleMessage_ReturnsSingleGroup()
    {
        var message = CreateMessage(
            new DateTime(
                2026, 12, 3, 10, 0, 0,
                DateTimeKind.Utc));

        var result = MessageDateGrouper.Group(
            new[] { message },
            TimeZoneInfo.Utc);

        var group = Assert.Single(result);

        Assert.Equal(
            new DateOnly(2026, 12, 3),
            group.Date);

        Assert.Equal(
            message,
            Assert.Single(group.Messages));
    }

    [Fact]
    public void Group_SameDate_ReturnsSingleGroup()
    {
        var messages = new[]
        {
            CreateMessage(new DateTime(
                2026, 12, 3, 10, 0, 0,
                DateTimeKind.Utc)),

            CreateMessage(new DateTime(
                2026, 12, 3, 15, 0, 0,
                DateTimeKind.Utc))
        };

        var result = MessageDateGrouper.Group(
            messages,
            TimeZoneInfo.Utc);

        var group = Assert.Single(result);

        Assert.Equal(2, group.Messages.Count);
    }

    [Fact]
    public void Group_DifferentDates_ReturnsSeparateGroups()
    {
        var messages = new[]
        {
            CreateMessage(new DateTime(
                2026, 12, 2, 23, 59, 0,
                DateTimeKind.Utc)),

            CreateMessage(new DateTime(
                2026, 12, 3, 0, 0, 0,
                DateTimeKind.Utc))
        };

        var result = MessageDateGrouper.Group(
            messages,
            TimeZoneInfo.Utc);

        Assert.Equal(2, result.Count);

        Assert.Equal(
            new DateOnly(2026, 12, 2),
            result[0].Date);

        Assert.Equal(
            new DateOnly(2026, 12, 3),
            result[1].Date);
    }

    [Fact]
    public void Group_UnsortedMessages_ReturnsChronologicalOrder()
    {
        var first = CreateMessage(
            new DateTime(
                2026, 12, 3, 10, 0, 0,
                DateTimeKind.Utc));

        var second = CreateMessage(
            new DateTime(
                2026, 12, 3, 15, 0, 0,
                DateTimeKind.Utc));

        var result = MessageDateGrouper.Group(
            new[] { second, first },
            TimeZoneInfo.Utc);

        var group = Assert.Single(result);

        Assert.Equal(first, group.Messages[0]);
        Assert.Equal(second, group.Messages[1]);
    }

    [Fact]
    public void Group_TimeZoneOffset_ChangesCalendarDate()
    {
        var message = CreateMessage(
            new DateTime(
                2026, 12, 2, 23, 30, 0,
                DateTimeKind.Utc));

        var timeZone = TimeZoneInfo.CreateCustomTimeZone(
            "UTC+02",
            TimeSpan.FromHours(2),
            "UTC+02",
            "UTC+02");

        var result = MessageDateGrouper.Group(
            new[] { message },
            timeZone);

        Assert.Equal(
            new DateOnly(2026, 12, 3),
            Assert.Single(result).Date);
    }

    [Fact]
    public void Group_TimeZoneOffset_MergesDifferentUtcDates()
    {
        var messages = new[]
        {
            CreateMessage(new DateTime(
                2026, 12, 2, 23, 30, 0,
                DateTimeKind.Utc)),

            CreateMessage(new DateTime(
                2026, 12, 3, 0, 30, 0,
                DateTimeKind.Utc))
        };

        var timeZone = TimeZoneInfo.CreateCustomTimeZone(
            "UTC+02",
            TimeSpan.FromHours(2),
            "UTC+02",
            "UTC+02");

        var result = MessageDateGrouper.Group(
            messages,
            timeZone);

        var group = Assert.Single(result);

        Assert.Equal(
            new DateOnly(2026, 12, 3),
            group.Date);

        Assert.Equal(2, group.Messages.Count);
    }

    [Fact]
    public void Group_UnspecifiedDateTime_IsTreatedAsUtc()
    {
        var message = CreateMessage(
            new DateTime(
                2026, 12, 3, 10, 0, 0,
                DateTimeKind.Unspecified));

        var result = MessageDateGrouper.Group(
            new[] { message },
            TimeZoneInfo.Utc);

        Assert.Equal(
            new DateOnly(2026, 12, 3),
            Assert.Single(result).Date);
    }

    [Fact]
    public void Group_EditedMessage_UsesOriginalCreationDate()
    {
        var message = CreateMessage(
            new DateTime(
                2026, 12, 2, 10, 0, 0,
                DateTimeKind.Utc))
            with
            {
                EditedAtUtc = new DateTime(
                    2026, 12, 3, 15, 0, 0,
                    DateTimeKind.Utc)
            };

        var result = MessageDateGrouper.Group(
            new[] { message },
            TimeZoneInfo.Utc);

        Assert.Equal(
            new DateOnly(2026, 12, 2),
            Assert.Single(result).Date);
    }

    [Fact]
    public void ResolveTimeZone_Null_ReturnsUtc()
    {
        var result = MessageDateGrouper.ResolveTimeZone(null);

        Assert.Equal(TimeZoneInfo.Utc, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Invalid/TimeZone")]
    public void ResolveTimeZone_InvalidValue_ThrowsArgumentException(
        string timeZoneId)
    {
        Assert.Throws<ArgumentException>(() =>
            MessageDateGrouper.ResolveTimeZone(timeZoneId));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(7, 3)]
    public void ResolveTimeZone_Riga_RespectsSeasonalOffset(
        int month,
        int expectedOffsetHours)
    {
        var timeZone = MessageDateGrouper.ResolveTimeZone(
            "Europe/Riga");

        var utc = new DateTime(
            2026, month, 15, 12, 0, 0,
            DateTimeKind.Utc);

        Assert.Equal(
            TimeSpan.FromHours(expectedOffsetHours),
            timeZone.GetUtcOffset(utc));
    }
}