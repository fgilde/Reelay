namespace Reelay.Tests;

public sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(f(request));
}

public sealed class FakeProbe(params string[] alive) : ILinkProbe
{
    public Action<string>? OnProbe { get; set; } // may throw to simulate a poison post

    public Task<bool> IsDirectMediaAsync(string url, CancellationToken ct)
    {
        OnProbe?.Invoke(url);
        return Task.FromResult(alive.Contains(url));
    }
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

public sealed class FakeGateway(params Post[] posts) : ITelegramGateway
{
    public List<(long ChatId, int After, int Limit)> HistoryCalls { get; } = [];
    public List<TgChat> Chats { get; } = [];
    public bool IsConnected { get; set; } = true;
    public string? AccountName => "@me";
    public Task<string?> LoginAsync(string? value, CancellationToken ct) => Task.FromResult<string?>(null);
    public Task LogoutAsync() => Task.CompletedTask;
    public Task<IReadOnlyList<TgChat>> ListChatsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<TgChat>>(Chats);

    public Task<IReadOnlyList<Post>> HistoryAsync(long chatId, int afterMessageId, int limit, CancellationToken ct)
    {
        HistoryCalls.Add((chatId, afterMessageId, limit));
        return Task.FromResult<IReadOnlyList<Post>>(posts.Where(p => p.ChatId == chatId && p.MessageId > afterMessageId)
            .OrderBy(p => p.MessageId).TakeLast(limit).ToList());
    }

    public event Func<Post, Task>? PostReceived { add { } remove { } }
}
