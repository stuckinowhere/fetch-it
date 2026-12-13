using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FetchIt.Models;

namespace FetchIt.Services;

/// <summary>
/// gofile.id reader. Shared pages (/gs/...) embed the file list as JSON in
/// <c>window.MAKER_PAGE</c>; single video pages (/play.php?code=...) expose the
/// video tag and redirect <c>&amp;download=1</c> to a fresh signed media URL.
/// </summary>
public sealed class GofileIdService
{
    private static readonly Regex MakerPageMarker = new(
        @"window\.MAKER_PAGE\s*=",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VideoSrcTag = new(
        @"<(?:video|source)\b[^>]*\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)')",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex HeadingTag = new(
        @"<h1\b[^>]*>(.*?)</h1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TitleTag = new(
        @"<title\b[^>]*>(.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex HtmlTags = new(
        @"<[^>]+>",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "png", "webp", "gif", "bmp", "avif"
    };

    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "mkv", "webm", "mov", "m4v", "avi", "ts", "flv", "wmv"
    };

    public async Task<MediaProbe> ProbeAsync(
        string url,
        IProgress<FetchProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!MediaRouter.TryParseHttpUrl(url, out var uri) || !MediaRouter.IsGofileId(uri))
            throw new InvalidOperationException("Could not read that link.");

        progress?.Report(new FetchProgress { Status = "Reading link…" });

        using var handler = HttpFetch.CreateHandler(decompression: DecompressionMethods.All);
        using var http = HttpFetch.CreateClient(handler, TimeSpan.FromSeconds(20));
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");

        string html;
        try
        {
            using var response = await http.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("Could not read that link.");
            html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Could not read that link.");
        }

        if (string.IsNullOrWhiteSpace(html))
            throw new InvalidOperationException("Could not read that link.");

        if (TryParseMakerPage(html, uri, out var makerProbe))
            return makerProbe;

        if (TryParsePlayPage(html, uri, out var playProbe))
            return playProbe;

        throw new InvalidOperationException("Could not read that link.");
    }

    internal static bool TryParseMakerPage(string html, Uri pageUri, out MediaProbe probe)
    {
        probe = null!;
        if (!TryExtractMakerJson(html, out var json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("items", out var itemsEl)
                || itemsEl.ValueKind != JsonValueKind.Array)
                return false;

            var title = ReadString(root, "title");
            if (string.IsNullOrWhiteSpace(title))
                title = FallbackTitle(pageUri);

            var items = new List<MediaItem>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var index = 0;

            foreach (var entry in itemsEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    continue;

                var destRaw = ReadString(entry, "destination")
                              ?? ReadString(entry, "url")
                              ?? ReadString(entry, "link");
                var downloadUrl = ToDownloadUrl(destRaw, pageUri);
                if (downloadUrl is null)
                    continue;

                index++;
                var name = ReadString(entry, "name") ?? $"file_{index}";
                var thumbUrl = ResolveHttps(ReadString(entry, "thumbnail"), pageUri);
                var kind = ClassifyKind(name, downloadUrl);
                var ext = SafeExt(name) ?? (kind == MediaKind.Image ? "jpg" : "mp4");
                var saveName = UniqueSaveName(name, ext, ExtractCode(downloadUrl), index, usedNames);

                items.Add(new MediaItem
                {
                    Kind = kind,
                    Title = name,
                    ThumbnailUrl = thumbUrl,
                    DownloadUrl = downloadUrl,
                    SaveName = saveName
                });
            }

            if (items.Count == 0)
                return false;

            probe = new MediaProbe
            {
                Title = title.Trim(),
                Site = "Gofile.id",
                Engine = EngineKind.GalleryDl,
                VideoCount = items.Count(item => item.Kind == MediaKind.Video),
                ImageCount = items.Count(item => item.Kind == MediaKind.Image),
                Items = items
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryParsePlayPage(string html, Uri pageUri, out MediaProbe probe)
    {
        probe = null!;
        var videoMatch = VideoSrcTag.Match(html);
        var videoSrc = videoMatch.Success
            ? WebUtility.HtmlDecode(videoMatch.Groups[1].Success ? videoMatch.Groups[1].Value : videoMatch.Groups[2].Value)
            : null;
        var resolvedVideo = ResolveHttps(videoSrc, pageUri);
        if (resolvedVideo is null)
            return false;

        var code = ExtractCode(pageUri.ToString());
        var downloadUrl = code is not null
            ? ToDownloadUrl(pageUri.ToString(), pageUri)
            : resolvedVideo;
        if (downloadUrl is null)
            return false;

        var title = ExtractHeadingOrTitle(html) ?? code ?? "video";
        var ext = SafeExtFromUrl(resolvedVideo) ?? SafeExt(title) ?? "mp4";
        var stem = Path.GetFileNameWithoutExtension(title);
        if (string.IsNullOrWhiteSpace(stem))
            stem = title;
        var saveName = $"{MediaRouter.SanitizeFolderName(stem)}.{ext}";
        var thumbUrl = code is not null
            ? $"https://{pageUri.Host}/thumb.php?code={Uri.EscapeDataString(code)}"
            : null;

        probe = new MediaProbe
        {
            Title = title,
            Site = "Gofile.id",
            Engine = EngineKind.GalleryDl,
            VideoCount = 1,
            ImageCount = 0,
            Items =
            [
                new MediaItem
                {
                    Kind = MediaKind.Video,
                    Title = title,
                    ThumbnailUrl = thumbUrl,
                    DownloadUrl = downloadUrl,
                    SaveName = saveName
                }
            ]
        };
        return true;
    }

    internal static bool TryExtractMakerJson(string html, out string json)
    {
        json = "";
        var match = MakerPageMarker.Match(html);
        if (!match.Success)
            return false;

        var i = match.Index + match.Length;
        while (i < html.Length && char.IsWhiteSpace(html[i]))
            i++;
        if (i >= html.Length || html[i] != '{')
            return false;

        var start = i;
        var depth = 0;
        var inString = false;
        var escaped = false;

        for (; i < html.Length; i++)
        {
            var ch = html[i];
            if (inString)
            {
                if (escaped)
                    escaped = false;
                else if (ch == '\\')
                    escaped = true;
                else if (ch == '"')
                    inString = false;
                continue;
            }

            if (ch == '"')
                inString = true;
            else if (ch == '{')
                depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    json = html[start..(i + 1)];
                    return true;
                }
            }
        }

        return false;
    }

    internal static string? ToDownloadUrl(string? raw, Uri pageUri)
    {
        var resolved = ResolveHttps(raw, pageUri);
        if (resolved is null || !Uri.TryCreate(resolved, UriKind.Absolute, out var uri))
            return null;

        if (!MediaRouter.IsGofileId(uri)
            || !uri.AbsolutePath.Equals("/play.php", StringComparison.OrdinalIgnoreCase))
            return resolved;

        if (uri.Query.Contains("download=", StringComparison.OrdinalIgnoreCase))
            return uri.ToString();

        var sep = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        return uri.ToString() + sep + "download=1";
    }

    internal static string? ExtractCode(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2
                && Uri.UnescapeDataString(kv[0]).Equals("code", StringComparison.OrdinalIgnoreCase))
            {
                var value = Uri.UnescapeDataString(kv[1]).Trim();
                if (value.Length > 0 && value.Length <= 64
                    && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
                    return value;
            }
        }

        return null;
    }

    private static string? ResolveHttps(string? raw, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
            trimmed = "https:" + trimmed;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs))
            return abs.Scheme == Uri.UriSchemeHttps ? abs.ToString() : null;

        if (Uri.TryCreate(baseUri, trimmed, out var rel) && rel.Scheme == Uri.UriSchemeHttps)
            return rel.ToString();

        return null;
    }

    private static MediaKind ClassifyKind(string name, string downloadUrl)
    {
        var ext = SafeExt(name);
        if (ext is not null)
        {
            if (VideoExt.Contains(ext))
                return MediaKind.Video;
            if (ImageExt.Contains(ext))
                return MediaKind.Image;
        }

        if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)
            && uri.AbsolutePath.Equals("/play.php", StringComparison.OrdinalIgnoreCase))
            return MediaKind.Video;

        return MediaKind.Image;
    }

    private static string UniqueSaveName(
        string name,
        string ext,
        string? code,
        int index,
        HashSet<string> usedNames)
    {
        var rawStem = Path.GetFileNameWithoutExtension(name);
        var stem = MediaRouter.SanitizeFolderName(string.IsNullOrWhiteSpace(rawStem) ? name : rawStem);
        var candidate = $"{stem}.{ext}";
        if (usedNames.Add(candidate))
            return candidate;

        if (!string.IsNullOrEmpty(code))
        {
            var withCode = $"{stem}_{code}.{ext}";
            if (usedNames.Add(withCode))
                return withCode;
        }

        var numbered = $"{stem}_{index}.{ext}";
        usedNames.Add(numbered);
        return numbered;
    }

    private static string? ExtractHeadingOrTitle(string html)
    {
        var h1 = HeadingTag.Match(html);
        if (h1.Success)
        {
            var text = CleanHtmlText(h1.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        var title = TitleTag.Match(html);
        if (title.Success)
        {
            var text = CleanHtmlText(title.Groups[1].Value);
            var sep = text.IndexOf('·');
            if (sep > 0)
                text = text[..sep].Trim();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        return null;
    }

    private static string CleanHtmlText(string value)
        => WebUtility.HtmlDecode(HtmlTags.Replace(value, "")).Trim();

    private static string FallbackTitle(Uri pageUri)
    {
        var parts = pageUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : "Gofile.id";
    }

    private static string? SafeExtFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        return SafeExt(uri.AbsolutePath);
    }

    private static string? SafeExt(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var ext = Path.GetExtension(name.Split('?')[0]).Trim('.').ToLowerInvariant();
        if (ext.Length is > 0 and <= 7 && ext.All(char.IsAsciiLetterOrDigit))
            return ext;
        return null;
    }

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
