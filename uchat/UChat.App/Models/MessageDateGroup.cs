using System;
using System.Collections.Generic;
using System.Globalization;

namespace UChat.App.Models;

public sealed class MessageDateGroup
{
    public string Date { get; set; } = string.Empty;
    public List<ChatMessage> Messages { get; set; } = new();
    public bool TryGetDateOnly(out DateOnly parsedDate)
    {
        if (DateOnly.TryParseExact(
                Date,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out parsedDate))
        {
            return true;
        }
        if (DateTime.TryParse(
                Date,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var dateTime))
        {
            parsedDate = DateOnly.FromDateTime(dateTime);
            return true;
        }
        parsedDate = default;
        return false;
    }
}
