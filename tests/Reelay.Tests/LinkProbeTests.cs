using System.Net;

namespace Reelay.Tests;

public class LinkProbeTests
{
    [Theory]
    [InlineData("video/mp4", "https://a/x", true)]
    [InlineData("application/x-mpegURL", "https://a/x", true)]
    [InlineData("application/octet-stream", "https://a/film.mkv?t=1", true)]
    [InlineData("application/octet-stream", "https://a/file.zip", false)]
    [InlineData("text/html", "https://a/x.mp4", false)]
    [InlineData(null, "https://a/x.mp4", false)]
    [InlineData("video/ogg", "https://a/x", true)]
    [InlineData("VIDEO/MP4; charset=x", "https://a/x", true)]
    [InlineData("application/octet-stream", "https://a/x?f=a.mp4", false)]
    public void IsMedia_Cases(string? ct, string url, bool expected) =>
        Assert.Equal(expected, LinkProbe.IsMedia(ct, url));

    [Fact] public async Task HeadRejected_FallsBackToRangeGet()
    {
        var seen = new List<string>();
        var probe = new LinkProbe(new HttpClient(new StubHandler(r =>
        {
            seen.Add($"{r.Method} {r.Headers.Range}");
            if (r.Method == HttpMethod.Head) return new(HttpStatusCode.MethodNotAllowed);
            var res = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent([0]) };
            res.Content.Headers.ContentType = new("video/mp4");
            return res;
        })));
        Assert.True(await probe.IsDirectMediaAsync("https://a/x", default));
        Assert.Equal(["HEAD ", "GET bytes=0-0"], seen);
    }

    [Fact] public async Task NetworkError_IsFalse()
    {
        var probe = new LinkProbe(new HttpClient(new StubHandler(_ => throw new HttpRequestException())));
        Assert.False(await probe.IsDirectMediaAsync("https://a/x.mp4", default));
    }

    [Fact] public async Task UnexpectedException_IsFalse()
    {
        var probe = new LinkProbe(new HttpClient(new StubHandler(_ => throw new NotSupportedException())));
        Assert.False(await probe.IsDirectMediaAsync("https://a/x.mp4", default));
    }

    [Fact] public async Task HeadWithoutContentType_RangeGetDecides()
    {
        var seen = new List<string>();
        var probe = new LinkProbe(new HttpClient(new StubHandler(r =>
        {
            seen.Add($"{r.Method} {r.Headers.Range}");
            if (r.Method == HttpMethod.Head) return new(HttpStatusCode.OK);
            var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0]) };
            res.Content.Headers.ContentType = new("video/mp4");
            return res;
        })));
        Assert.True(await probe.IsDirectMediaAsync("https://a/x", default));
        Assert.Equal(["HEAD ", "GET bytes=0-0"], seen);
    }
}
