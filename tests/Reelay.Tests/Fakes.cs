namespace Reelay.Tests;

public sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(f(request));
}

public sealed class FakeProbe(params string[] alive) : ILinkProbe
{
    public Task<bool> IsDirectMediaAsync(string url, CancellationToken ct) => Task.FromResult(alive.Contains(url));
}

public static class Fakes
{
    public static JellyfinRefresher Refresher(TimeProvider? time = null) =>
        new(new ReelayOptions("pw", 1, "h", "/library", "/data", null, null),
            new HttpClient(new StubHandler(_ => new HttpResponseMessage())),
            time ?? new Microsoft.Extensions.Time.Testing.FakeTimeProvider(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JellyfinRefresher>.Instance);

    public static JellyfinRefresher Refresher(ReelayOptions o, HttpMessageHandler h, TimeProvider time) =>
        new(o, new HttpClient(h), time, Microsoft.Extensions.Logging.Abstractions.NullLogger<JellyfinRefresher>.Instance);
}
