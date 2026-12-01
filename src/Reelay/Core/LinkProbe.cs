using System.Net.Http.Headers;

namespace Reelay.Core;

public interface ILinkProbe { Task<bool> IsDirectMediaAsync(string url, CancellationToken ct); }

public sealed class LinkProbe(HttpClient http) : ILinkProbe
{
    static readonly string[] MediaTypes = ["application/vnd.apple.mpegurl", "application/x-mpegurl", "application/dash+xml"];
    static readonly string[] MediaExtensions = [".mp4", ".mkv", ".m3u8", ".mpd", ".webm", ".ts"];

    public static bool IsMedia(string? contentType, string url)
    {
        var type = contentType?.Split(';')[0].Trim();
        if (string.IsNullOrEmpty(type)) return false;
        if (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || MediaTypes.Contains(type, StringComparer.OrdinalIgnoreCase)) return true;
        if (!type.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return MediaExtensions.Any(e => uri.AbsolutePath.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<bool> IsDirectMediaAsync(string url, CancellationToken ct)
    {
        try
        {
            using (var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), HttpCompletionOption.ResponseHeadersRead, ct))
                if (head.IsSuccessStatusCode && head.Content.Headers.ContentType is { } t)
                    return IsMedia(t.ToString(), url);

            using var get = new HttpRequestMessage(HttpMethod.Get, url);
            get.Headers.Range = new RangeHeaderValue(0, 0);
            using var res = await http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
            return res.IsSuccessStatusCode && IsMedia(res.Content.Headers.ContentType?.ToString(), url);
        }
        catch (Exception e) when (e is HttpRequestException or UriFormatException or InvalidOperationException
                                  || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
