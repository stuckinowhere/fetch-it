using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FetchIt.Models;

namespace FetchIt.Services;

/// <summary>
/// Collects images from X hashtag and search pages by opening them in a real
/// Chrome window (persistent profile) and scrolling gently over CDP.
/// X sees a normal browser instead of an API scraper, and images are saved
/// directly from pbs.twimg.com.
/// </summary>
public sealed class XBrowserService
{
    private static readonly TimeSpan StartupLimit = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollWhileLogin = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan ScrollDelay = TimeSpan.FromMilliseconds(650);
    private const int MaxStaleScrolls = 10;

    private static readonly Regex MediaIdPattern = new(
        @"/media/([A-Za-z0-9_-]+)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FormatParamPattern = new(
        @"[?&]format=([A-Za-z0-9]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string ProfileDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WasdFetchIt",
        "x-browser");

    public static bool HasSavedProfile()
    {
        try
        {
            var cookies = Path.Combine(ProfileDir, "Default", "Network", "Cookies");
            return File.Exists(cookies) && new FileInfo(cookies).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static readonly SemaphoreSlim BrowserGate = new(1, 1);

    private int _nextId;

    public async Task<MediaProbe> ProbeAsync(
        string url,
        IProgress<FetchProgress>? progress,
        CancellationToken cancellationToken)
    {
        var chromePath = ChromeSignIn.FindChrome()
            ?? throw new InvalidOperationException("Google Chrome is required to read X hashtags and search links.");

        progress?.Report(new FetchProgress { Status = "Opening X in Chrome…" });
        await BrowserGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ProbeLockedAsync(chromePath, url, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            BrowserGate.Release();
        }
    }

    private async Task<MediaProbe> ProbeLockedAsync(
        string chromePath,
        string url,
        IProgress<FetchProgress>? progress,
        CancellationToken cancellationToken)
    {
        var targetUrls = TargetUrls(url);
        var firstUrl = targetUrls[0];
        Directory.CreateDirectory(ProfileDir);
        // Remove any stale DevToolsActivePort left over from a previous run so we
        // wait for the newly launched Chrome instance's port instead of a dead one.
        HttpFetch.TryDelete(Path.Combine(ProfileDir, "DevToolsActivePort"));

        var chrome = Start(chromePath, ProfileDir, firstUrl);
        if (chrome is null)
            throw new InvalidOperationException("Could not start Chrome.");

        var collected = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
        var partial = false;
        var clock = Stopwatch.StartNew();

        using (chrome)
        {
            ClientWebSocket? socket = null;
            try
            {
                var endpoint = await WaitForEndpointAsync(chrome, ProfileDir, cancellationToken).ConfigureAwait(false);
                if (endpoint is null)
                    throw new InvalidOperationException(
                        chrome.HasExited ? "Chrome was closed before reading finished." : "Could not connect to Chrome.");

                var wsUri = new Uri($"ws://127.0.0.1:{endpoint.Value.Port}{endpoint.Value.Path}");
                socket = await ConnectWithRetryAsync(wsUri, chrome, cancellationToken).ConfigureAwait(false);

                var sessionId = await AttachPageTargetAsync(socket, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Could not attach to the X browser tab.");

                if (!await HasXAuthCookieAsync(socket, cancellationToken).ConfigureAwait(false))
                {
                    progress?.Report(new FetchProgress { Status = "Sign in to X…" });
                    await NavigateAsync(socket, sessionId, ChromeSignIn.XLoginUrl, cancellationToken).ConfigureAwait(false);
                    while (!chrome.HasExited && !cancellationToken.IsCancellationRequested)
                    {
                        if (await HasXAuthCookieAsync(socket, cancellationToken).ConfigureAwait(false))
                            break;
                        await Task.Delay(PollWhileLogin, cancellationToken).ConfigureAwait(false);
                    }

                    if (chrome.HasExited || cancellationToken.IsCancellationRequested)
                        throw new InvalidOperationException(MediaRouter.XSessionMessage);

                    await NavigateAsync(socket, sessionId, firstUrl, cancellationToken).ConfigureAwait(false);
                    await Task.Delay(2500, cancellationToken).ConfigureAwait(false);
                }

                var loggedSnapshot = false;
                for (var tabIndex = 0; tabIndex < targetUrls.Count; tabIndex++)
                {
                    var currentTarget = targetUrls[tabIndex];
                    if (tabIndex > 0)
                    {
                        await NavigateAsync(socket, sessionId, currentTarget, cancellationToken).ConfigureAwait(false);
                        await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
                    }

                    var staleScrolls = 0;
                    var lastScrollHeight = 0L;

                    while (!chrome.HasExited && !cancellationToken.IsCancellationRequested)
                    {
                        var snapshot = await ReadPageAsync(socket, sessionId, cancellationToken).ConfigureAwait(false);
                        if (snapshot is null)
                        {
                            await Task.Delay(PollWhileLogin, cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        if (!LooksLikeTargetPage(snapshot.Url))
                        {
                            await NavigateAsync(socket, sessionId, currentTarget, cancellationToken).ConfigureAwait(false);
                            await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        var before = collected.Count;
                        foreach (var raw in snapshot.Items)
                        {
                            if (TryBuildItem(raw.Src, raw.TweetId, raw.Title) is { } built)
                                collected.TryAdd(built.Key, built.Item);
                        }

                        if (!loggedSnapshot)
                        {
                            loggedSnapshot = true;
                            AppLog.Info($"X browser first snapshot: raw={snapshot.Items.Count}, kept={collected.Count}, scrollHeight={snapshot.ScrollHeight}");
                        }

                        var elapsed = $"{(int)clock.Elapsed.TotalMinutes}:{clock.Elapsed.Seconds:D2}";
                        progress?.Report(new FetchProgress
                        {
                            Status = L.Format("Reading posts… {0} files · {1}", collected.Count, elapsed)
                        });

                        if (collected.Count > before || snapshot.ScrollHeight > lastScrollHeight)
                        {
                            staleScrolls = 0;
                            lastScrollHeight = Math.Max(lastScrollHeight, snapshot.ScrollHeight);
                        }
                        else
                        {
                            staleScrolls++;
                            if (staleScrolls >= MaxStaleScrolls && collected.Count > 0)
                                break;
                            if (staleScrolls >= MaxStaleScrolls * 2)
                                break;
                        }

                        await ScrollStepAsync(socket, sessionId, cancellationToken).ConfigureAwait(false);
                        await Task.Delay(ScrollDelay, cancellationToken).ConfigureAwait(false);
                    }

                    if (chrome.HasExited || cancellationToken.IsCancellationRequested)
                        break;
                }

                if (cancellationToken.IsCancellationRequested || chrome.HasExited)
                    partial = true;
            }
            catch (OperationCanceledException)
            {
                partial = true;
                if (collected.Count == 0)
                    throw;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or JsonException)
            {
                partial = true;
                AppLog.Info($"X browser session ended with {collected.Count} images: {ex.Message}");
            }
            finally
            {
                await StopAsync(chrome, socket).ConfigureAwait(false);
                socket?.Dispose();
            }
        }

        if (collected.Count == 0)
            throw new InvalidOperationException(MediaRouter.XNoImagesMessage);

        var items = collected.Values.ToList();
        var title = MediaRouter.XHashtagName(url) is { } tag
            ? $"#{tag}"
            : MediaRouter.XCollectionName(url) ?? "X";

        AppLog.Info($"X browser listing: {items.Count} images, partial {partial}");
        return new MediaProbe
        {
            Title = title,
            Site = "X",
            ImageCount = items.Count,
            Engine = EngineKind.GalleryDl,
            Items = items,
            IsPartial = partial
        };
    }

    /// <summary>
    /// For hashtag links, reads both Top and Latest (f=live) tabs and merges
    /// unique images: Top includes older popular posts while Latest catches
    /// recent posts that Top skips.
    /// </summary>
    internal static IReadOnlyList<string> TargetUrls(string url)
    {
        if (MediaRouter.XHashtagName(url) is { } tag)
        {
            var q = Uri.EscapeDataString($"#{tag}");
            return
            [
                $"https://x.com/search?q={q}&src=hashtag_click",
                $"https://x.com/search?q={q}&src=hashtag_click&f=live"
            ];
        }

        return [url.Trim()];
    }

    internal static string TargetUrl(string url) => TargetUrls(url)[^1];

    internal static bool LooksLikeTargetPage(string? pageUrl)
    {
        if (string.IsNullOrWhiteSpace(pageUrl))
            return false;
        return pageUrl.Contains("/hashtag/", StringComparison.OrdinalIgnoreCase)
               || pageUrl.Contains("/search", StringComparison.OrdinalIgnoreCase);
    }

    internal static (string Key, MediaItem Item)? TryBuildItem(string? src, string? tweetId, string? title)
    {
        if (string.IsNullOrWhiteSpace(src) || !MediaRouter.TryParseHttpUrl(src, out var uri))
            return null;
        if (!uri.Host.Equals("pbs.twimg.com", StringComparison.OrdinalIgnoreCase))
            return null;

        var match = MediaIdPattern.Match(uri.AbsolutePath);
        if (!match.Success)
            return null;

        var mediaId = match.Groups[1].Value;
        var ext = ExtractExtension(uri);
        var downloadUrl = $"https://pbs.twimg.com/media/{mediaId}?format={ext}&name=orig";
        var thumbUrl = $"https://pbs.twimg.com/media/{mediaId}?format=jpg&name=small";

        var cleanTweetId = !string.IsNullOrWhiteSpace(tweetId) && tweetId.All(char.IsAsciiDigit)
            ? tweetId
            : null;
        var saveName = cleanTweetId is not null
            ? $"{cleanTweetId}_{mediaId}.{ext}"
            : $"{mediaId}.{ext}";

        return (mediaId, new MediaItem
        {
            Kind = MediaKind.Image,
            Title = string.IsNullOrWhiteSpace(title) ? mediaId : title.Trim(),
            ThumbnailUrl = thumbUrl,
            DownloadUrl = downloadUrl,
            SaveName = saveName
        });
    }

    private static string ExtractExtension(Uri uri)
    {
        var param = FormatParamPattern.Match(uri.Query);
        var ext = param.Success
            ? param.Groups[1].Value.ToLowerInvariant()
            : Path.GetExtension(uri.AbsolutePath).Trim('.').ToLowerInvariant();
        return ext is "png" or "webp" or "gif" or "jpg" ? ext : "jpg";
    }

    private static Process? Start(string chromePath, string profile, string startUrl)
    {
        var start = new ProcessStartInfo(chromePath) { UseShellExecute = false };
        start.ArgumentList.Add($"--user-data-dir={profile}");
        start.ArgumentList.Add("--remote-debugging-port=0");
        start.ArgumentList.Add("--no-first-run");
        start.ArgumentList.Add("--no-default-browser-check");
        start.ArgumentList.Add("--disable-sync");
        start.ArgumentList.Add("--window-size=1100,820");
        start.ArgumentList.Add(startUrl);
        try
        {
            return Process.Start(start);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not start Chrome for X: {ex.Message}");
            return null;
        }
    }

    private static async Task<(int Port, string Path)?> WaitForEndpointAsync(
        Process chrome,
        string profile,
        CancellationToken cancellationToken)
    {
        var file = Path.Combine(profile, "DevToolsActivePort");
        var deadline = DateTime.UtcNow + StartupLimit;
        while (DateTime.UtcNow < deadline && !chrome.HasExited)
        {
            if (File.Exists(file))
            {
                try
                {
                    var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
                    if (ChromeSignIn.ParseActivePort(text) is { } endpoint)
                        return endpoint;
                }
                catch (IOException)
                {
                }
            }

            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<ClientWebSocket> ConnectWithRetryAsync(
        Uri uri,
        Process chrome,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var socket = new ClientWebSocket();
            try
            {
                await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
                return socket;
            }
            catch (WebSocketException) when (attempt < 9 && !chrome.HasExited)
            {
                socket.Dispose();
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new IOException("Could not connect to Chrome DevTools.");
    }

    private async Task<string?> AttachPageTargetAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var targetsJson = await SendAsync(socket, "Target.getTargets", null, null, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(targetsJson);
            if (doc.RootElement.TryGetProperty("result", out var result)
                && result.TryGetProperty("targetInfos", out var infos)
                && infos.ValueKind == JsonValueKind.Array)
            {
                string? targetId = null;
                foreach (var info in infos.EnumerateArray())
                {
                    if (!info.TryGetProperty("type", out var type) || type.GetString() != "page")
                        continue;
                    targetId = info.GetProperty("targetId").GetString();
                    if (info.TryGetProperty("url", out var tUrl)
                        && (tUrl.GetString()?.Contains("x.com", StringComparison.OrdinalIgnoreCase) == true
                            || tUrl.GetString()?.Contains("twitter.com", StringComparison.OrdinalIgnoreCase) == true))
                        break;
                }

                if (!string.IsNullOrEmpty(targetId))
                {
                    var attachJson = await SendAsync(
                        socket,
                        "Target.attachToTarget",
                        new { targetId, flatten = true },
                        null,
                        cancellationToken).ConfigureAwait(false);
                    using var attachDoc = JsonDocument.Parse(attachJson);
                    if (attachDoc.RootElement.TryGetProperty("result", out var attachResult)
                        && attachResult.TryGetProperty("sessionId", out var sid))
                        return sid.GetString();
                }
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<PageSnapshot?> ReadPageAsync(
        ClientWebSocket socket,
        string sessionId,
        CancellationToken cancellationToken)
    {
        const string expression = """
            (() => {
              const items = [];
              const seen = new Set();
              const add = (src, el) => {
                if (!src || !src.includes('pbs.twimg.com/media/') || seen.has(src)) return;
                seen.add(src);
                const article = el ? el.closest('article') : null;
                const link = article ? article.querySelector('a[href*="/status/"]') : null;
                const m = link ? (link.getAttribute('href') || '').match(/\/status\/(\d+)/) : null;
                const tweetId = m ? m[1] : '';
                const textEl = article ? article.querySelector('[data-testid="tweetText"]') : null;
                const title = textEl ? textEl.innerText.trim().slice(0, 120) : '';
                items.push({ src, tweetId, title });
              };
              for (const img of document.querySelectorAll('img')) {
                add(img.currentSrc || img.src || '', img);
              }
              for (const el of document.querySelectorAll('[style*="pbs.twimg.com/media/"]')) {
                const bg = el.style && el.style.backgroundImage ? el.style.backgroundImage : '';
                const m = bg.match(/https:\/\/pbs\.twimg\.com\/media\/[^"')\s]+/);
                if (m) add(m[0], el);
              }
              return JSON.stringify({
                url: location.href,
                scrollHeight: document.body ? document.body.scrollHeight : 0,
                items
              });
            })()
            """;

        var reply = await SendAsync(
            socket,
            "Runtime.evaluate",
            new { expression, returnByValue = true },
            sessionId,
            cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(reply);
        if (!doc.RootElement.TryGetProperty("result", out var res)
            || !res.TryGetProperty("result", out var inner)
            || !inner.TryGetProperty("value", out var val)
            || val.ValueKind != JsonValueKind.String)
            return null;

        return JsonSerializer.Deserialize<PageSnapshot>(val.GetString()!, SnapshotJson);
    }

    private async Task<bool> HasXAuthCookieAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var json = await SendAsync(socket, "Storage.getCookies", null, null, cancellationToken).ConfigureAwait(false);
        return ChromeSignIn.HasXSession(ChromeSignIn.XCookies(json));
    }

    private Task NavigateAsync(ClientWebSocket socket, string sessionId, string url, CancellationToken cancellationToken)
        => SendAsync(socket, "Page.navigate", new { url }, sessionId, cancellationToken);

    private Task ScrollStepAsync(ClientWebSocket socket, string sessionId, CancellationToken cancellationToken)
        => SendAsync(
            socket,
            "Runtime.evaluate",
            new { expression = "window.scrollBy(0, Math.floor(window.innerHeight * 0.95));" },
            sessionId,
            cancellationToken);

    private async Task<string> SendAsync(
        ClientWebSocket socket,
        string method,
        object? @params,
        string? sessionId,
        CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = new Dictionary<string, object> { ["id"] = id, ["method"] = method };
        if (@params is not null)
            payload["params"] = @params;
        if (sessionId is not null)
            payload["sessionId"] = sessionId;

        var request = JsonSerializer.SerializeToUtf8Bytes(payload);
        await socket.SendAsync(request, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);

        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult received;
            do
            {
                received = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                    throw new IOException("Chrome closed the connection.");
                message.Write(buffer, 0, received.Count);
                if (message.Length > 16 * 1024 * 1024)
                    throw new IOException("Chrome reply is too large.");
            }
            while (!received.EndOfMessage);

            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("id", out var replyId)
                && replyId.ValueKind == JsonValueKind.Number
                && replyId.GetInt32() == id)
                return text;
        }
    }

    private async Task StopAsync(Process chrome, ClientWebSocket? socket)
    {
        try
        {
            if (chrome.HasExited)
                return;
            if (socket?.State == WebSocketState.Open)
            {
                var request = JsonSerializer.SerializeToUtf8Bytes(new { id = Interlocked.Increment(ref _nextId), method = "Browser.close" });
                using var sendLimit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.SendAsync(request, WebSocketMessageType.Text, true, sendLimit.Token).ConfigureAwait(false);
            }

            using var exitLimit = new CancellationTokenSource(ExitLimit);
            await chrome.WaitForExitAsync(exitLimit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or InvalidOperationException)
        {
            try
            {
                chrome.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }
    }

    private static readonly JsonSerializerOptions SnapshotJson = new() { PropertyNameCaseInsensitive = true };

    private sealed record PageSnapshot(string Url, long ScrollHeight, List<RawImage> Items);
    private sealed record RawImage(string Src, string TweetId, string Title);
}
