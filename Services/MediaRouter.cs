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

    public static bool IsGalleryHost(Uri uri)
    {
        var host = NormalizedHost(uri);
        return IsSocialPostHost(uri)
            || IsBunkr(uri)
            || host is "x.com" or "twitter.com"
            or "mobile.twitter.com" or "mobile.x.com";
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
