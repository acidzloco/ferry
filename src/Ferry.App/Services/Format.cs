using System.Globalization;

namespace Ferry.App.Services;

public static class Format
{
    private static readonly string[] Units = ["KB", "MB", "GB", "TB"];

    public static string Bytes(long value)
    {
        if (value < 1024) return value.ToString(CultureInfo.InvariantCulture) + " B";
        double d = value;
        var unit = -1;
        while (d >= 1024 && unit < Units.Length - 1) { d /= 1024; unit++; }
        return d.ToString("0.0", CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    public static string Speed(double bytesPerSecond) => Bytes((long)bytesPerSecond) + "/s";

    public static string Eta(TimeSpan? eta)
    {
        if (eta is not { } t) return "—";
        var h = (int)t.TotalHours;
        return h > 0 ? $"{h}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
