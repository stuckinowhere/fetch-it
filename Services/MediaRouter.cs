using System.Text.RegularExpressions;
using FetchIt.Models;

namespace FetchIt.Services;

public static class MediaRouter
{
    private static readonly Regex HttpsUrl = new(
        @"^https://[^\s]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool TryParseHttpUrl(string? text, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (!HttpsUrl.IsMatch(trimmed))
            return false;

        return Uri.TryCreate(trimmed, UriKind.Absolute, out uri!)
               && uri.Scheme == Uri.UriSchemeHttps;
    }

    public static EngineKind Prefer(Uri uri)
        => IsGalleryHost(uri) ? EngineKind.GalleryDl : EngineKind.YtDlp;

    public static string PublicOnlyMessage => "Only public profiles.";
    public static string InstagramSessionMessage =>
        "Instagram hid the posts. Sign in when asked. Chrome can stay open.";
    public static string InstagramVideosMessage =>
        "This Instagram link has only videos. Instagram saves photos only.";
    public static string XSessionMessage =>
        "X requires a signed-in session for hashtags and search. Sign in when asked. Chrome can stay open.";
    public static string XAccountRestrictedMessage =>
        "X restricted search for this account. Check your X account or sign in again.";
    public static string XNoImagesMessage =>
        "No images were found in those X posts.";
    public static string BunkrHomeMessage =>
        "Paste a Bunkr file or album link, not the homepage.";

    public static bool IsInstagram(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host is "instagram.com" or "instagr.am";
    }

    public static string CanonicalPublicUrl(string url)
    {
        if (!TryParseHttpUrl(url, out var uri))
            return url.Trim();

        if (!IsInstagram(uri))
        {
            if (IsOkRu(uri))
                return CanonicalOkRu(uri);
            if (XTimelineUrl(url) is { } xTimeline)
                return xTimeline;
            return uri.ToString();
        }

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2
            && parts[0].Equals("stories", StringComparison.OrdinalIgnoreCase)
            && !parts[1].Equals("highlights", StringComparison.OrdinalIgnoreCase))
        {
            return $"{uri.Scheme}://{uri.Host}/{parts[1]}/posts/";
        }

        if (parts.Length == 1)
            return $"{uri.Scheme}://{uri.Host}/{parts[0]}/posts/";

        return uri.ToString();
    }

    public static bool LooksPrivate(string text)
        => text.Contains("This account is private", StringComparison.OrdinalIgnoreCase)
           || text.Contains("private account", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> InstagramPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounts", "direct", "explore", "p", "reel", "reels", "stories", "tv"
    };

    /// <summary>
    /// The profile root for a link to an Instagram user or their stories, else
    /// null. Links to one post stay single; only a profile means "everything".
    /// </summary>
    public static string? InstagramProfileUrl(string url)
        => InstagramProfileName(url) is { } user ? $"https://www.instagram.com/{user}/" : null;

    /// <summary>The user a profile link points at, else null.</summary>
    public static string? InstagramProfileName(string url)
    {
        if (!TryParseHttpUrl(url, out var uri) || !IsInstagram(uri))
            return null;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            1 when !InstagramPages.Contains(parts[0]) => parts[0],
            >= 2 when parts[0].Equals("stories", StringComparison.OrdinalIgnoreCase)
                      && !parts[1].Equals("highlights", StringComparison.OrdinalIgnoreCase) => parts[1],
            _ => null
        };
    }

    public static bool IsSocialPostHost(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host is "instagram.com" or "instagr.am"
            or "threads.net" or "threads.com";
    }

    public static bool IsX(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host is "x.com" or "twitter.com"
            or "mobile.twitter.com" or "mobile.x.com";
    }

    /// <summary>Decoded hashtag name from an X/Twitter hashtag URL, without a leading #.</summary>
    public static string? XHashtagName(string url)
    {
        if (!TryParseHttpUrl(url, out var uri) || !IsX(uri))
            return null;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].Equals("hashtag", StringComparison.OrdinalIgnoreCase))
            return null;

        var tag = Uri.UnescapeDataString(parts[1]).Trim().TrimStart('#').Trim();
        return tag.Length > 0 ? tag : null;
    }

    /// <summary>Decoded search query from an X/Twitter /search?q=... URL, else null.</summary>
    public static string? XSearchQuery(string url)
    {
        if (!TryParseHttpUrl(url, out var uri) || !IsX(uri))
            return null;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 1 || !parts[0].Equals("search", StringComparison.OrdinalIgnoreCase))
            return null;

        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2
                && Uri.UnescapeDataString(kv[0]).Equals("q", StringComparison.OrdinalIgnoreCase)
                && kv[1].Length > 0)
            {
                var decoded = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
                return decoded.Length > 0 ? decoded : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Canonical X search timeline URL for hashtag or search links, else null.
    /// Avoids filter:images because X's search index drops many image posts with it;
    /// gallery-dl skips text-only tweets and videos directly.
    /// </summary>
    public static string? XTimelineUrl(string url)
    {
        if (XHashtagName(url) is { } tag)
            return $"https://x.com/search?q={Uri.EscapeDataString($"#{tag}")}";

        if (XSearchQuery(url) is { } query)
            return $"https://x.com/search?q={Uri.EscapeDataString(query)}";

        return null;
    }

    public static bool IsXTimeline(string url) => XTimelineUrl(url) is not null;

    /// <summary>Folder/display name for an X hashtag or search link, else null.</summary>
    public static string? XCollectionName(string url)
    {
        if (XHashtagName(url) is { } tag)
            return tag;

        if (XSearchQuery(url) is { } query)
        {
            var cleaned = Regex.Replace(query, @"\bfilter:\S+", "", RegexOptions.IgnoreCase).Trim().TrimStart('#').Trim();
            return cleaned.Length > 0 ? cleaned : query;
        }

        return null;
    }

    public static bool IsGalleryHost(Uri uri)
    {
        return IsSocialPostHost(uri)
            || IsBunkr(uri)
            || IsX(uri);
    }

    public static bool IsBunkr(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host == "bunkr.cr"
            || host.StartsWith("bunkr.", StringComparison.Ordinal)
            || host.StartsWith("bunkrr.", StringComparison.Ordinal);
    }

    public static bool IsBunkrFileOrAlbum(Uri uri)
    {
        if (!IsBunkr(uri))
            return false;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[0] is "a" or "f" or "v" or "i" or "d";
    }

    public static bool IsGofile(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host == "gofile.io" || host.EndsWith(".gofile.io", StringComparison.Ordinal);
    }

    public static bool IsGofileId(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host == "gofile.id" || host.EndsWith(".gofile.id", StringComparison.Ordinal);
    }

    public static bool IsKemono(Uri uri)
        => KemonoService.SiteRoot(NormalizedHost(uri)) is not null;

    public static bool IsOkRu(Uri uri)
    {
        var host = NormalizedHost(uri);
        return host is "ok.ru" or "odnoklassniki.ru"
            or "m.ok.ru" or "mobile.ok.ru"
            or "m.odnoklassniki.ru";
    }

    private static string CanonicalOkRu(Uri uri)
    {
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2
            && parts[0] is "video" or "videoembed" or "live")
        {
            var id = parts[1].Split('?')[0];
            if (id.Length > 0)
                return $"https://ok.ru/video/{id}";
        }

        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2
                && Uri.UnescapeDataString(kv[0]).Equals("st.mvId", StringComparison.OrdinalIgnoreCase)
                && kv[1].Length > 0)
            {
                return $"https://ok.ru/video/{Uri.UnescapeDataString(kv[1])}";
            }
        }

        return $"https://ok.ru{uri.PathAndQuery}";
    }

    private static string NormalizedHost(Uri uri)
    {
        var host = uri.Host.Trim().ToLowerInvariant();
        return host.StartsWith("www.") ? host[4..] : host;
    }

    public static string SanitizeFolderName(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "fetch";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(ch => invalid.Contains(ch) ? ' ' : ch).ToArray());
        cleaned = Regex.Replace(cleaned, @"[^\p{L}\p{N} _-]+", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim().Trim(' ', '.');
        cleaned = cleaned.Replace("..", "", StringComparison.Ordinal);
        if (cleaned is "." or ".." || string.IsNullOrWhiteSpace(cleaned))
            return "fetch";
        if (cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(ReservedNames.Contains)
            || ReservedNames.Contains(cleaned)
            || ReservedNames.Contains(Path.GetFileNameWithoutExtension(cleaned)))
            return "fetch";
        if (cleaned.Length > 80)
            cleaned = cleaned[..80].Trim().Trim(' ', '.');
        return string.IsNullOrWhiteSpace(cleaned) ? "fetch" : cleaned;
    }
}
