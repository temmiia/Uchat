namespace UChat.Application.Messages;

public static class MessageDateGrouper
{
    public static IReadOnlyList<MessageDateGroupResponse> Group(
        IEnumerable<MessageResponse> messages,
        TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(timeZone);

        return messages
            .OrderBy(message => NormalizeUtc(message.CreatedAtUtc))
            .ThenBy(message => message.MessageId)
            .GroupBy(message =>
            {
                var utc = NormalizeUtc(message.CreatedAtUtc);

                var localTime = TimeZoneInfo.ConvertTimeFromUtc(
                    utc,
                    timeZone);

                return DateOnly.FromDateTime(localTime);
            })
            .OrderBy(group => group.Key)
            .Select(group => new MessageDateGroupResponse(
                group.Key,
                group.ToArray()))
            .ToArray();
    }

    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (timeZoneId is null)
        {
            return TimeZoneInfo.Utc;
        }

        if (string.IsNullOrWhiteSpace(timeZoneId) ||
            timeZoneId.Length > 128)
        {
            throw new ArgumentException("Invalid time zone.");
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(
                timeZoneId.Trim());
        }
        catch (TimeZoneNotFoundException)
        {
            throw new ArgumentException("Unknown time zone.");
        }
        catch (InvalidTimeZoneException)
        {
            throw new ArgumentException("Invalid time zone.");
        }
    }

    private static DateTime NormalizeUtc(DateTime dateTime)
    {
        return dateTime.Kind switch
        {
            DateTimeKind.Utc => dateTime,

            DateTimeKind.Local => dateTime.ToUniversalTime(),

            _ => DateTime.SpecifyKind(
                dateTime,
                DateTimeKind.Utc)
        };
    }
}
