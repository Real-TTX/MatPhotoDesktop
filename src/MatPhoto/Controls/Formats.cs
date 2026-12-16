using System.Globalization;
using MatPhoto.Core.Infrastructure;

namespace MatPhoto.Controls;

/// <summary>
/// Numbers, sizes, speeds and times in the culture in force for every page: "3,2 GB", "48,2 MB/s", "1.204 Dateien",
/// "Heute, 10:24", "Gestern, 20:00" (German; English: "3.2 GB", "1,204 files", "Today, 10:24 AM"). Times are local and measured against
/// <see cref="AppClock"/> (pinned in the snapshots).
/// </summary>
public static class Formats
{
    /// <summary>The culture of every text of MatPhoto: the one in force (MatLanguage.Apply set it at the start).</summary>
    public static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>The older name of <see cref="Culture"/> (de-DE only when MatPhoto speaks German).</summary>
    public static CultureInfo German => Culture;

    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>"0 B", "512 B", "12,3 KB", "4,6 MB", "123 GB", "1,2 TB" (1 KB = 1024 B, as Explorer and Finder count).</summary>
    public static string Bytes(long bytes)
    {
        double value = Math.Abs(bytes);
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var sign = bytes < 0 ? "−" : "";
        if (unit == 0)
        {
            return $"{sign}{value:0} B";
        }

        return sign + value.ToString(value >= 100 ? "0" : "0.0", Culture) + " " + Units[unit];
    }

    /// <summary>"48,2 MB/s".</summary>
    public static string Speed(double bytesPerSecond) => Bytes((long)Math.Max(0, bytesPerSecond)) + "/s";

    /// <summary>"37 Dateien/s", "2,6 Dateien/s".</summary>
    public static string FileSpeed(double filesPerSecond) =>
        (filesPerSecond >= 10 ? filesPerSecond.ToString("0", Culture) : Math.Max(0, filesPerSecond).ToString("0.0", Culture)) + T(" Dateien/s", " files/s");

    /// <summary>"1.204" (thousands of the culture).</summary>
    public static string Count(long count) => count.ToString("N0", Culture);

    /// <summary>"1 Datei", "1.204 Dateien".</summary>
    public static string Files(long count) => count == 1 ? T("1 Datei", "1 file") : F("{0} Dateien", "{0} files", Count(count));

    /// <summary>"41 %".</summary>
    public static string Percent(double fraction) => Math.Clamp(fraction * 100, 0, 100).ToString("0", Culture) + T(" %", "%");

    /// <summary>"45 s", "3 Min. 12 s", "1 Std. 4 Min.".</summary>
    public static string Duration(TimeSpan duration)
    {
        if (duration.TotalSeconds < 60)
        {
            return $"{Math.Max(0, Math.Round(duration.TotalSeconds)):0} s";
        }

        return duration.TotalMinutes < 60
            ? F("{0} Min. {1} s", "{0} min {1} s", (int)duration.TotalMinutes, duration.Seconds)
            : F("{0} Std. {1} Min.", "{0} h {1} min", (int)duration.TotalHours, duration.Minutes);
    }

    /// <summary>A time of a video as players write it: "0:12", "12:05", from an hour "1:02:05" (whole seconds, a length under a second is "0:01").</summary>
    public static string VideoTime(int milliseconds, bool isLength = false)
    {
        var seconds = isLength ? Math.Max(milliseconds > 0 ? 1 : 0, (int)Math.Round(milliseconds / 1000.0)) : Math.Max(0, milliseconds / 1000);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>A time of a video to the millisecond: "0:01,200", from an hour "1:00:01,200" (English "0:01.200").</summary>
    public static string VideoTimeExact(int milliseconds)
    {
        var value = Math.Max(0, milliseconds);
        return $"{VideoTime(value)}{Culture.NumberFormat.NumberDecimalSeparator}{value % 1000:000}";
    }

    /// <summary>"noch 2 Min." / "noch 40 s" / "wird berechnet …".</summary>
    public static string Remaining(TimeSpan? remaining) => remaining is { } left
        ? left.TotalSeconds < 60 ? F("noch {0:0} s", "{0:0} s left", Math.Max(1, Math.Round(left.TotalSeconds))) : left.TotalMinutes < 60 ? F("noch {0:0} Min.", "{0:0} min left", Math.Ceiling(left.TotalMinutes)) : F("noch {0} Std. {1} Min.", "{0} h {1} min left", (int)left.TotalHours, left.Minutes)
        : T("wird berechnet …", "calculating …");

    /// <summary>"Heute, 10:24", "Gestern, 20:00", "Morgen, 20:00", "Mo., 16.11., 20:00" (this week), "12.11.2025, 09:14" (English: "Today, 10:24 AM", "Mon, Nov 16, 8:00 PM", "11/12/2025, 9:14 AM").</summary>
    public static string When(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var today = AppClock.Today;
        var time = local.ToString(IsGerman ? "HH:mm" : "t", Culture);
        var days = (local.Date - today).Days;
        if (!IsGerman)
        {
            return days switch
            {
                0 => $"Today, {time}",
                -1 => $"Yesterday, {time}",
                1 => $"Tomorrow, {time}",
                > 1 and < 7 => $"{local.ToString("ddd, MMM d", Culture)}, {time}",
                _ => local.Year == today.Year ? $"{local.ToString("MMM d", Culture)}, {time}" : $"{local.ToString("d", Culture)}, {time}",
            };
        }

        return days switch
        {
            0 => $"Heute, {time}",
            -1 => $"Gestern, {time}",
            1 => $"Morgen, {time}",
            > 1 and < 7 => $"{Culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek).TrimEnd('.')}., {local.ToString("dd.MM.", Culture)}, {time}",
            _ => local.Year == today.Year ? $"{local.ToString("dd.MM.", Culture)}, {time}" : $"{local.ToString("dd.MM.yyyy", Culture)}, {time}",
        };
    }

    /// <summary><see cref="When"/> or "–".</summary>
    public static string When(DateTimeOffset? value) => value is { } moment ? When(moment) : "–";

    /// <summary>"vor 3 Min.", "vor 2 Std.", or <see cref="When"/> for anything older than a day.</summary>
    public static string Ago(DateTimeOffset value)
    {
        var age = AppClock.UtcNow - value.ToUniversalTime();
        if (age < TimeSpan.FromMinutes(1))
        {
            return T("gerade eben", "just now");
        }

        if (age < TimeSpan.FromHours(1))
        {
            return F("vor {0} Min.", "{0} min ago", (int)age.TotalMinutes);
        }

        return age < TimeSpan.FromHours(12) ? F("vor {0} Std.", "{0} h ago", (int)age.TotalHours) : When(value);
    }
}
