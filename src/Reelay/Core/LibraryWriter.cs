using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Reelay.Core;

public sealed class LibraryWriter(string root)
{
    private readonly string root = Path.GetFullPath(root);
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string SafeName(string title, int year)
    {
        var t = Regex.Replace(XmlSafe(title), @"[/\:*?""<>|]", "");
        t = Regex.Replace(t, @"[\s\p{Cc}]+", " ").Trim();
        t = Cut(t, 120);
        // Linux names are <= 255 bytes: 200 leaves room for " (2012).strm.tmp"
        while (Utf8.GetByteCount(t) > 200) t = Cut(t, t.Length - 1);
        t = t.Trim('.', ' ');
        if (t.Length == 0) t = "Unbenannt";
        return $"{t} ({year})";
    }

    // with a TMDb id Jellyfin matches the film exactly and takes the plot from TMDb, so the post text is left out
    public string Write(string title, int year, string url, string plot, int? tmdbId = null)
    {
        var name = SafeName(title, year);
        var dir = Inside(name);
        Directory.CreateDirectory(dir);
        var t = XmlSafe(title).Trim();
        var nfo = new XDocument(new XElement("movie",
            new XElement("title", t.Length == 0 ? "Unbenannt" : t),
            new XElement("year", year),
            tmdbId is int id
                ? (object)new object[] { new XElement("uniqueid", new XAttribute("type", "tmdb"), new XAttribute("default", "true"), id), new XElement("tmdbid", id) }
                : new XElement("plot", Cut(XmlSafe(plot), 1000)),
            new XElement("tag", "Telegram"))).ToString();
        // both contents built before touching disk, so a failure never leaves a lone .strm
        WriteAtomic(Path.Combine(dir, name + ".strm"), url);
        WriteAtomic(Path.Combine(dir, "movie.nfo"), nfo);
        return name;
    }

    public void Delete(string folder)
    {
        var dir = Inside(folder);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        return char.IsHighSurrogate(s[max - 1]) ? s[..(max - 1)] : s[..max];
    }

    private static string XmlSafe(string? s)
    {
        var sb = new StringBuilder();
        s ??= "";
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(s[i]).Append(s[++i]); }
            else if (XmlConvert.IsXmlChar(s[i])) sb.Append(s[i]);
        }
        return sb.ToString();
    }

    // Resolved path must be strictly below root (trailing separator avoids "/library2" matching "/library").
    private string Inside(string folder)
    {
        var full = Path.GetFullPath(Path.Combine(root, folder));
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException($"Path outside library root: {folder}");
        return full;
    }

    private static void WriteAtomic(string target, string content)
    {
        var tmp = target + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, Utf8);
            File.Move(tmp, target, overwrite: true);
        }
        catch { File.Delete(tmp); throw; }
    }
}
