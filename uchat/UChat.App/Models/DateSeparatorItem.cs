using System;
using System.Globalization;

namespace UChat.App.Models;

public sealed class DateSeparatorItem
{
    public DateOnly Date { get; }
    public DateSeparatorItem(DateOnly date)
    {
        Date = date;
    }
    public string Label
    {
        get
        {
            var today = DateOnly.FromDateTime(DateTime.Now);

            if (Date == today)
                return "Today";
            if (Date == today.AddDays(-1))
                return "Yesterday";

            return Date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        }
    }
}
