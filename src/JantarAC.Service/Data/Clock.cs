using System.Globalization;

namespace JantarAC.Service.Data;

/// <summary>Local-time text helpers: 'yyyy-MM-dd HH:mm:ss' and 'yyyy-MM-dd'.</summary>
public static class Clock
{
    public const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";
    public const string DateFormat = "yyyy-MM-dd";

    public static string Now() => Format(DateTime.Now);
    public static string Today() => Format(DateOnly.FromDateTime(DateTime.Now));
    public static string Format(DateTime t) => t.ToString(DateTimeFormat, CultureInfo.InvariantCulture);
    public static string Format(DateOnly d) => d.ToString(DateFormat, CultureInfo.InvariantCulture);
}
