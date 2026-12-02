public class PostParserTests
{
    [Theory]
    [InlineData("🎬 *Der Hobbit (2012)*\nGratis bei LG\nhttps://x.tv/a.mp4", "Der Hobbit", 2012)]
    [InlineData("Heat - 1995\nhttps://x.tv/h.m3u8", "Heat", 1995)]
    [InlineData("#gratis #film\nMetropolis (1927) – restauriert", "Metropolis", 1927)]
    [InlineData("Heute gratis!\nhttps://x.tv/a.mp4", "Heute gratis!", null)]
    [InlineData("Blade Runner 2049", "Blade Runner 2049", null)]  // number belongs to the title
    [InlineData("Blade Runner 2049 (2017)", "Blade Runner 2049", 2017)]
    [InlineData("1917 - 2019", "1917", 2019)]
    [InlineData("Blade Runner 2049 - 2017", "Blade Runner 2049", 2017)] // Telegram video caption style
    [InlineData("2001: Odyssee im Weltraum (1968)", "2001: Odyssee im Weltraum", 1968)]
    [InlineData("Heat [1995]", "Heat", 1995)]
    [InlineData("Heat, 1995", "Heat", 1995)]
    [InlineData("https://x.tv/a.mp4", null, null)]
    public void TitleAndYear_Cases(string text, string? title, int? year) =>
        Assert.Equal((title, year), PostParser.TitleAndYear(text));

    [Fact] public void Urls_TextThenEntities_DistinctTrimmed() =>
        Assert.Equal(["https://a.tv/1.mp4", "https://b.tv/2.m3u8"],
            PostParser.Urls("Link: https://a.tv/1.mp4).", ["https://b.tv/2.m3u8", "https://a.tv/1.mp4"]));

    [Fact] public void Urls_IgnoresNonHttpEntity() =>
        Assert.Empty(PostParser.Urls("", ["tg://x?u=https://y", "javascript:alert('https://y')"]));

    [Fact] public void Urls_IgnoresNonHttp() =>
        Assert.Empty(PostParser.Urls("tg://join?x ftp://a/b", []));
}
