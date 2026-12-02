using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Reelay.Core;

public static partial class PostParser
{
    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)] private static partial Regex UrlRx();
    [GeneratedRegex(@"#\w+")] private static partial Regex HashtagRx();
    [GeneratedRegex(@"[*_`~]")] private static partial Regex MarkdownRx();
    [GeneratedRegex(@"[ \t]+")] private static partial Regex SpacesRx();
    [GeneratedRegex(@"[(\[](?:19|20)\d{2}[)\]]")] private static partial Regex ParenYearRx();
    // A bare trailing year only counts after a separator: "Heat - 1995" yes, "Blade Runner 2049" no
    // (that is part of the title; such posts land in "prüfen" instead of creating the wrong film).
    [GeneratedRegex(@"\s*[-–|,/]\s*(?:19|20)\d{2}$")] private static partial Regex EndYearRx();

    private const string UrlTrim = ").,;!?»\"'";
    private static readonly char[] TitleTrim = [' ', '-', '–', ':', '|'];

    public static IReadOnlyList<string> Urls(string text, IEnumerable<string> entityUrls) =>
        UrlRx().Matches(text).Select(m => m.Value)
            .Concat(entityUrls.Select(u => u.Trim())
                .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme is "http" or "https"))
            .Select(u => u.TrimEnd(UrlTrim.ToCharArray()))
            .Distinct().ToList();

    public static (string? Title, int? Year) TitleAndYear(string text)
    {
        var cleaned = MarkdownRx().Replace(HashtagRx().Replace(UrlRx().Replace(text, ""), ""), "");
        var line = cleaned.Split('\n').Select(l => SpacesRx().Replace(StripEmoji(l), " ").Trim())
            .FirstOrDefault(l => l.Length > 0);
        if (line is null) return (null, null);

        var m = ParenYearRx().Match(line);
        if (!m.Success) m = EndYearRx().Match(line);
        var year = m.Success ? int.Parse(m.Value.Trim().TrimEnd(')', ']')[^4..]) : (int?)null;
        var title = (m.Success ? line[..m.Index] : line).Trim(TitleTrim);
        return (title.Length > 0 ? title : null, year);
    }

    private static string StripEmoji(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (c is not ('\uFE0F' or '\u200D') &&
                CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.OtherSymbol or UnicodeCategory.Surrogate))
                sb.Append(c);
        return sb.ToString();
    }
}
