using System.Xml.Linq;

namespace Reelay.Tests;

public class LibraryWriterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "reelay-" + Guid.NewGuid().ToString("N"));
    public LibraryWriterTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData("AC/DC: Live?", 1991, "ACDC Live (1991)")]
    [InlineData("  Der   Hobbit.  ", 2012, "Der Hobbit (2012)")]
    [InlineData("", 2000, "Unbenannt (2000)")]
    public void SafeName_Cases(string t, int y, string expected) => Assert.Equal(expected, LibraryWriter.SafeName(t, y));

    [Fact] public void SafeName_LongTitle_Truncated() =>
        Assert.True(LibraryWriter.SafeName(new string('a', 500), 2000).Length <= 127);

    [Theory]
    [InlineData("Ж", 120)] // 2 bytes in UTF-8
    [InlineData("😀", 60)] // surrogate pair, 4 bytes
    public void SafeName_MultiByte_FitsLinuxByteLimit(string unit, int n)
    {
        var name = LibraryWriter.SafeName(string.Concat(Enumerable.Repeat(unit, n)), 2012);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(name + ".strm.tmp") <= 255);
        new System.Text.UTF8Encoding(false, true).GetByteCount(name); // throws on a split surrogate pair
    }

    [Fact] public void Write_CreatesStrmAndNfo()
    {
        var w = new LibraryWriter(root);
        var folder = w.Write("Heat", 1995, "https://x/h.mp4", "Plot <b>");
        Assert.Equal("Heat (1995)", folder);
        Assert.Equal("https://x/h.mp4", File.ReadAllText(Path.Combine(root, folder, "Heat (1995).strm")));
        var nfo = XDocument.Load(Path.Combine(root, folder, "movie.nfo")).Root!;
        Assert.Equal("Heat", nfo.Element("title")!.Value);
        Assert.Equal("1995", nfo.Element("year")!.Value);
        Assert.Equal("Plot <b>", nfo.Element("plot")!.Value);
        Assert.Equal("Telegram", nfo.Element("tag")!.Value);
        Assert.Empty(Directory.GetFiles(Path.Combine(root, folder), "*.tmp"));
    }

    [Fact] public void Write_Again_OverwritesUrl()
    {
        var w = new LibraryWriter(root);
        var folder = w.Write("Heat", 1995, "https://x/old.mp4", "p");
        w.Write("Heat", 1995, "https://x/new.mp4", "p");
        Assert.Equal("https://x/new.mp4", File.ReadAllText(Path.Combine(root, folder, "Heat (1995).strm")));
    }

    [Fact] public void Delete_RemovesFolder_MissingIsNoop()
    {
        var w = new LibraryWriter(root);
        var folder = w.Write("Heat", 1995, "u", "p");
        w.Delete(folder);
        Assert.False(Directory.Exists(Path.Combine(root, folder)));
        w.Delete(folder);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("a/../..")]
    public void Delete_OutsideRoot_Throws(string f) =>
        Assert.Throws<InvalidOperationException>(() => new LibraryWriter(root).Delete(f));

    [Fact] public void Delete_AbsoluteOutside_Throws() =>
        Assert.Throws<InvalidOperationException>(() => new LibraryWriter(root).Delete(Path.GetTempPath()));

    [Fact] public void Delete_SiblingWithSamePrefix_Throws() =>
        Assert.Throws<InvalidOperationException>(() => new LibraryWriter(root).Delete("../" + Path.GetFileName(root) + "2"));

    [Theory]
    [InlineData("a\u000Ab", "a b (2000)")]
    [InlineData(".x", "x (2000)")]
    public void SafeName_ControlAndLeadingDot(string t, string expected) => Assert.Equal(expected, LibraryWriter.SafeName(t, 2000));

    [Fact] public void Write_EmojiAtTitleBoundary_NoLoneSurrogate()
    {
        var folder = new LibraryWriter(root).Write(new string('a', 119) + "😀", 2000, "u", "p");
        Assert.DoesNotContain(folder, c => char.IsSurrogate(c));
        Assert.NotNull(XDocument.Load(Path.Combine(root, folder, "movie.nfo")).Root);
    }

    [Fact] public void Write_PlotWithControlCharAndBoundaryEmoji_Succeeds()
    {
        var folder = new LibraryWriter(root).Write("Heat", 1995, "u", "x" + new string('a', 998) + "😀");
        var plot = XDocument.Load(Path.Combine(root, folder, "movie.nfo")).Root!.Element("plot")!.Value;
        Assert.DoesNotContain(plot, c => char.IsSurrogate(c));
    }
}
