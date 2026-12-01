using Microsoft.Extensions.Time.Testing;

namespace Reelay.Tests;

public class JellyfinRefresherTests
{
    [Fact]
    public void NotDue_Within2Minutes()
    {
        var t = new FakeTimeProvider();
        var r = Fakes.Refresher(t);
        r.Changed();
        t.Advance(TimeSpan.FromSeconds(119));
        Assert.False(r.Due());
        t.Advance(TimeSpan.FromSeconds(1));
        Assert.True(r.Due());
    }

    [Fact]
    public void NotDue_WithoutChanges()
    {
        var t = new FakeTimeProvider();
        var r = Fakes.Refresher(t);
        t.Advance(TimeSpan.FromMinutes(10));
        Assert.False(r.Due());
    }

    [Fact]
    public async Task Refresh_SendsAuthHeader()
    {
        var t = new FakeTimeProvider();
        HttpRequestMessage? seen = null;
        var o = new ReelayOptions("pw", 1, "h", "/library", "/data", "http://jf:8096/", "k");
        var r = Fakes.Refresher(o, new StubHandler(req => { seen = req; return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent); }), t);
        r.Changed();
        t.Advance(TimeSpan.FromMinutes(2));
        await r.TickAsync(CancellationToken.None);
        Assert.NotNull(seen);
        Assert.Equal(HttpMethod.Post, seen!.Method);
        Assert.Equal("/Library/Refresh", seen.RequestUri!.AbsolutePath);
        Assert.Equal("MediaBrowser Token=\"k\"", seen.Headers.GetValues("Authorization").Single());
        Assert.Equal(0, r.PendingChanges);
    }

    [Fact]
    public async Task Refresh_ErrorStatus_KeepsPending_RetriesLater()
    {
        var t = new FakeTimeProvider();
        var o = new ReelayOptions("pw", 1, "h", "/library", "/data", "http://jf:8096/", "k");
        var r = Fakes.Refresher(o, new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)), t);
        r.Changed();
        t.Advance(TimeSpan.FromMinutes(2));
        await r.TickAsync(CancellationToken.None);
        Assert.Equal(1, r.PendingChanges);
        Assert.False(r.Due());
        t.Advance(TimeSpan.FromMinutes(2));
        Assert.True(r.Due());
    }

    [Fact]
    public async Task Refresh_BadUrl_DoesNotThrow_AndResets()
    {
        var t = new FakeTimeProvider();
        var o = new ReelayOptions("pw", 1, "h", "/library", "/data", "not a url", "k");
        var r = Fakes.Refresher(o, new StubHandler(_ => new HttpResponseMessage()), t);
        r.Changed();
        t.Advance(TimeSpan.FromMinutes(2));
        await r.TickAsync(CancellationToken.None);
        Assert.Equal(0, r.PendingChanges);
    }
}
