using System.Globalization;
using System.Text.RegularExpressions;

namespace MatPhoto.Core.Files;

/// <summary>
/// The names of album folders, which people read on the NAS too: <c>2023.11.09 Hochzeit Julius</c>. <see cref="Parse"/> reads the date and the title of a name (also
/// <c>2023-11-09</c>, <c>2023_11_09</c>, <c>20231109</c>, a range <c>2023.11.09-12</c> and the day first: <c>09.11.2023</c>), <see cref="Compose"/> writes a name
/// in the pattern of the library, and <see cref="Clean"/> makes a name every file system takes.
/// </summary>
public static partial class AlbumNames
{
    [GeneratedRegex(@"^((?:19|20)\d{2})[.\-_ ]?(0[1-9]|1[0-2])[.\-_ ]?(0[1-9]|[12]\d|3[01])(?:\s*[-–]\s*\d{1,2}(?:[.\-_]\d{1,2}){0,2})?(?=$|[\s_\-–])[\s_\-–]*(.*)$")]
    private static partial Regex DatedRegex();

    /// <summary>A name with the day first (<c>14.07.2024 Sommer</c>, <c>14-07-2024</c>, <c>14_07_2024</c>): the pattern <c>dd.MM.yyyy</c> a library may name its albums in.</summary>
    [GeneratedRegex(@"^(0[1-9]|[12]\d|3[01])([.\-_])(0[1-9]|1[0-2])\2((?:19|20)\d{2})(?=$|[\s_\-–])[\s_\-–]*(.*)$")]
    private static partial Regex DayFirstRegex();

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1F]")]
    private static partial Regex ForbiddenRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex SpacesRegex();

    /// <summary>
    /// The date at the start of a folder name and the rest (the title) – year first (<c>2024.07.14</c>, <c>20240714</c> …) or day first (<c>14.07.2024</c>), as
    /// every pattern a library names its albums in; no date: the whole name is the title.
    /// </summary>
    public static (DateOnly? Date, string Title) Parse(string name)
    {
        var text = name.Trim();
        if (DatedRegex().Match(text) is { Success: true } yearFirst)
        {
            return Dated(text, yearFirst.Groups[1].Value, yearFirst.Groups[2].Value, yearFirst.Groups[3].Value, yearFirst.Groups[4].Value);
        }

        if (DayFirstRegex().Match(text) is { Success: true } dayFirst)
        {
            return Dated(text, dayFirst.Groups[4].Value, dayFirst.Groups[3].Value, dayFirst.Groups[1].Value, dayFirst.Groups[5].Value);
        }

        return (null, text);
    }

    private static (DateOnly? Date, string Title) Dated(string text, string year, string month, string day, string title)
    {
        var (y, m, d) = (int.Parse(year, CultureInfo.InvariantCulture), int.Parse(month, CultureInfo.InvariantCulture), int.Parse(day, CultureInfo.InvariantCulture));
        return d > DateTime.DaysInMonth(y, m) ? (null, text) : (new DateOnly(y, m, d), title.Trim());
    }

    /// <summary>A folder name in the pattern of the library (<c>yyyy.MM.dd</c> + title); without a date only the title.</summary>
    public static string Compose(DateOnly? date, string? title, string dateFormat)
    {
        var text = Clean(title ?? string.Empty);
        if (date is not { } d)
        {
            return text;
        }

        string prefix;
        try
        {
            prefix = d.ToString(dateFormat, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            prefix = d.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
        }

        return text.Length == 0 ? prefix : $"{prefix} {text}";
    }

    /// <summary>
    /// A name that every file system takes: no slashes, colons or other forbidden characters, no dot or space at the end, at most <paramref name="max"/> characters
    /// (120: a title; the folder name of a date and a title may be longer – as MatPhoto's <c>AlbumNames.Clean</c>).
    /// </summary>
    public static string Clean(string name, int max = 120)
    {
        var text = SpacesRegex().Replace(ForbiddenRegex().Replace(name, " "), " ").Trim().TrimEnd('.', ' ');
        if (text.Length > max)
        {
            text = text[..max].TrimEnd('.', ' ');
        }

        return text is "." or ".." ? string.Empty : text;
    }

    [GeneratedRegex(@"^((?:19|20)\d{2})[\s_\-–]+(\S.*)$")]
    private static partial Regex YearRegex();

    /// <summary>Folders a camera, a phone or a messenger makes, and folders that only sort (<c>Fotos</c>, <c>2010</c>): they name no album.</summary>
    [GeneratedRegex(@"^(dcim|camera|kamera|camera roll|aufnahmen|pictures|bilder|fotos|photos|images|img|videos|movies|screenshots|bildschirmfotos|download|downloads|whatsapp|whatsapp images|whatsapp video|whatsapp animated gifs|telegram|telegram images|signal|sent|private|inbox|eingang|import|imports|upload|uploads|neu|new|misc|sonstiges|temp|tmp|\d{3}[a-z_]{5}|\d{3}_\d{4}|\d{3}media|\d{1,4})$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericRegex();

    /// <summary>A folder that is only a month (<c>2026.11</c>, <c>2026-11</c>, <c>202611</c>): the backup of a phone sorts its photos so.</summary>
    [GeneratedRegex(@"^(?:19|20)\d{2}[.\-_ ]?(?:0[1-9]|1[0-2])$")]
    private static partial Regex MonthRegex();

    /// <summary>A year at the start of a folder name and the rest (<c>2010 Ausflug Hamburg</c> → 2010, <c>Ausflug Hamburg</c>).</summary>
    public static (int? Year, string Title) ParseYear(string name)
    {
        var match = YearRegex().Match(name.Trim());
        return match.Success ? (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value.Trim()) : (null, name.Trim());
    }

    /// <summary>
    /// The folder of an import that is an album a person made: the source folder without folders that are only a day or a month (<c>2010 Urlaub Berlin/20100127</c>
    /// → <c>2010 Urlaub Berlin</c>); null when what is left names no album (no folder, <c>DCIM/100CANON</c>, <c>WhatsApp Images</c>, <c>Fotos/2010</c>, the
    /// <c>2026/2026.11</c> of a phone's backup).
    /// </summary>
    public static string? AlbumFolderOf(string? sourceFolder)
    {
        var parts = (sourceFolder ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        while (parts.Count > 0 && (Parse(parts[^1]) is { Date: not null, Title.Length: 0 } || MonthRegex().IsMatch(parts[^1])))
        {
            parts.RemoveAt(parts.Count - 1);
        }

        return parts.Count == 0 || GenericRegex().IsMatch(parts[^1]) ? null : string.Join('/', parts);
    }

    /// <summary>The last part of a folder path (<c>2023/2023.11.09 Hochzeit</c> → <c>2023.11.09 Hochzeit</c>; the top is empty).</summary>
    public static string FolderName(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash < 0 ? trimmed : trimmed[(slash + 1)..];
    }

    /// <summary>The folder a file lies in (<c>a/b/c.jpg</c> → <c>a/b</c>).</summary>
    public static string ParentOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }
}
