using FetchIt.Models;

namespace FetchIt.Services;

public sealed class MediaFetcher
{
    private readonly YtDlpService _yt = new();
    private readonly GalleryDlService _gallery = new();
    private readonly GofileService _gofile = new();
    private readonly GofileIdService _gofileId = new();
    private readonly OkRuService _okru = new();
    private readonly KemonoService _kemono = new();
    private readonly XBrowserService _xBrowser = new();

    public async Task<MediaProbe> ProbeAsync(
        string url,
        IProgress<FetchProgress>? progress,
        CancellationToken cancellationToken)
        => XHashtagPhotos(
            InstagramPhotos(await ReadLinkAsync(url, progress, cancellationToken).ConfigureAwait(false), url),
            url);

    /// <summary>
    /// X hashtag links save photos from every matching post and use the hashtag
    /// as the collection title instead of the first post's caption.
    /// </summary>
    internal static MediaProbe XHashtagPhotos(MediaProbe probe, string url)
    {
        if (MediaRouter.XHashtagName(url) is { } tag)
        {
            var photos = probe.PhotosOnly();
            if (photos.Items.Count == 0)
                throw new InvalidOperationException(MediaRouter.XNoImagesMessage);
            return new MediaProbe
            {
                Title = $"#{tag}",
                Site = string.IsNullOrWhiteSpace(photos.Site) ? "X" : photos.Site,
                ImageCount = photos.ImageCount,
                Engine = photos.Engine,
                Items = photos.Items,
                IsPartial = photos.IsPartial
            };
        }

        if (MediaRouter.XCollectionName(url) is { } query)
        {
            return new MediaProbe
            {
                Title = query,
                Site = string.IsNullOrWhiteSpace(probe.Site) ? "X" : probe.Site,
                Duration = probe.Duration,
                VideoCount = probe.VideoCount,
                ImageCount = probe.ImageCount,
                Engine = probe.Engine,
                Items = probe.Items,
                Qualities = probe.Qualities,
                IsPartial = probe.IsPartial
            };
        }

        return probe;
    }

    /// <summary>
    /// Instagram saves photos only. The list is cut here so the preview, the
    /// counts and the download agree, and no question about videos comes up.
    /// </summary>
    internal static MediaProbe InstagramPhotos(MediaProbe probe, string url)
    {
        if (!MediaRouter.TryParseHttpUrl(url, out var uri) || !MediaRouter.IsInstagram(uri))
            return probe;

        var photos = probe.PhotosOnly();
        return photos.Items.Count > 0
            ? photos
            : throw new InvalidOperationException(MediaRouter.InstagramVideosMessage);
    }

    private async Task<MediaProbe> ReadLinkAsync(
        string url,
        IProgress<FetchProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!MediaRouter.TryParseHttpUrl(url, out var uri))
            throw new InvalidOperationException("Not a link.");

        var publicUrl = MediaRouter.CanonicalPublicUrl(url);
        var original = url.Trim().TrimEnd('/');
        if (!string.Equals(publicUrl.TrimEnd('/'), original, StringComparison.OrdinalIgnoreCase))
            progress?.Report(new FetchProgress { Status = "Reading public profile…" });
        else
            progress?.Report(new FetchProgress { Status = "Reading link…" });

        if (MediaRouter.IsKemono(uri))
            return await _kemono.ProbeAsync(url, progress, cancellationToken).ConfigureAwait(false);

        if (MediaRouter.IsGofile(uri))
            return await _gofile.ProbeAsync(url, progress, cancellationToken).ConfigureAwait(false);

        if (MediaRouter.IsGofileId(uri))
            return await _gofileId.ProbeAsync(url, progress, cancellationToken).ConfigureAwait(false);

        if (MediaRouter.IsOkRu(uri))
            return await _okru.ProbeAsync(url, progress, cancellationToken).ConfigureAwait(false);

        if (MediaRouter.IsBunkr(uri) && !MediaRouter.IsBunkrFileOrAlbum(uri))
            throw new InvalidOperationException(MediaRouter.BunkrHomeMessage);

        var first = MediaRouter.Prefer(uri);
        try
        {
            if (MediaRouter.InstagramProfileUrl(url) is { } profile)
                return await _gallery.ProbeAsync(profile, progress, cancellationToken, wholeProfile: true).ConfigureAwait(false);
            if (MediaRouter.IsXTimeline(url))
                return await _xBrowser.ProbeAsync(url.Trim(), progress, cancellationToken).ConfigureAwait(false);
            return await RunProbe(first, publicUrl, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex) when (
            ex.Message == MediaRouter.PublicOnlyMessage
            || ex.Message == MediaRouter.InstagramSessionMessage
            || ex.Message == MediaRouter.XSessionMessage
            || ex.Message == MediaRouter.XAccountRestrictedMessage
            || ex.Message == MediaRouter.XNoImagesMessage
            || ex.Message.Contains("took too long", StringComparison.OrdinalIgnoreCase))
        {
            throw;
        }
        catch
        {
            if (MediaRouter.IsGalleryHost(uri))
                throw;
            var second = first == EngineKind.YtDlp ? EngineKind.GalleryDl : EngineKind.YtDlp;
            progress?.Report(new FetchProgress { Status = "Trying another reader…" });
            return await RunProbe(second, publicUrl, progress, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// True when the list has both kinds and the download follows the list. Other
    /// routes fetch the link again, so leaving videos out of the list would do nothing.
    /// </summary>
    internal static bool CanLeaveOutVideos(MediaProbe probe, string url)
        => probe.ImageCount > 0
           && probe.VideoCount > 0
           && DownloadFollowsList(probe, url);

    /// <summary>
    /// True when Download saves the files of the list one by one, so a file
    /// taken out of the list is not saved. Other routes fetch the link again.
    /// </summary>
    internal static bool DownloadFollowsList(MediaProbe probe, string url)
    {
        if (MediaRouter.TryParseHttpUrl(MediaRouter.CanonicalPublicUrl(url), out var uri)
            && (MediaRouter.IsKemono(uri) || MediaRouter.IsGofile(uri) || MediaRouter.IsOkRu(uri)))
            return false;

        return probe.Engine == EngineKind.GalleryDl
               && GalleryDlService.CanDownloadDirect(probe);
    }

    public async Task<string?> DownloadAsync(
        MediaProbe probe,
        string url,
        string folder,
        IProgress<FetchProgress> progress,
        DuplicateChoice duplicate,
        CancellationToken cancellationToken)
    {
        var publicUrl = MediaRouter.CanonicalPublicUrl(url);
        if (MediaRouter.TryParseHttpUrl(publicUrl, out var uri) && MediaRouter.IsKemono(uri))
            return await _kemono.DownloadAsync(folder, probe, duplicate, progress, cancellationToken).ConfigureAwait(false);
        if (MediaRouter.TryParseHttpUrl(publicUrl, out uri) && MediaRouter.IsGofile(uri))
        {
            await DownloadGofileAsync(probe, url, folder, progress, duplicate, cancellationToken).ConfigureAwait(false);
            return null;
        }
        if (MediaRouter.TryParseHttpUrl(publicUrl, out uri) && MediaRouter.IsOkRu(uri)
            && probe.Items.Any(i => !string.IsNullOrEmpty(i.DownloadUrl)))
        {
            await _okru.DownloadAsync(folder, probe, duplicate, progress, cancellationToken).ConfigureAwait(false);
            return null;
        }
        if (probe.Engine == EngineKind.GalleryDl)
        {
            var profile = MediaRouter.InstagramProfileUrl(url);
            await _gallery.DownloadAsync(profile ?? publicUrl, folder, probe, duplicate, progress, cancellationToken, wholeProfile: profile is not null)
                .ConfigureAwait(false);
        }
        else
            await _yt.DownloadAsync(publicUrl, folder, probe.Title, probe.FileCount, duplicate, progress, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private async Task DownloadGofileAsync(
        MediaProbe probe,
        string url,
        string folder,
        IProgress<FetchProgress> progress,
        DuplicateChoice duplicate,
        CancellationToken cancellationToken)
    {
        try
        {
            await _gofile.DownloadAsync(url, folder, probe, duplicate, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex) when (IsFinalGofileError(ex))
        {
            throw;
        }
        catch
        {
            progress.Report(new FetchProgress { Status = "Trying another reader…" });
            await _gallery.DownloadAsync(url, folder, probe, duplicate, progress, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    internal static bool IsFinalGofileError(InvalidOperationException ex)
    {
        var message = ex.Message;
        return message.Contains("password", StringComparison.OrdinalIgnoreCase)
               || message.Contains("Windows blocked", StringComparison.OrdinalIgnoreCase)
               || message == "Not a GoFile link."
               || message == GofileService.UnreachableMessage
               || message == GofileService.SslMessage
               || IsPartialSaveMessage(message);
    }

    internal static bool IsPartialSaveMessage(string message)
        => message.StartsWith("Saved ", StringComparison.Ordinal)
           && message.Contains(" of ", StringComparison.Ordinal);

    private Task<MediaProbe> RunProbe(
        EngineKind engine,
        string url,
        IProgress<FetchProgress>? progress,
        CancellationToken cancellationToken)
        => engine == EngineKind.GalleryDl
            ? _gallery.ProbeAsync(url, progress, cancellationToken)
            : _yt.ProbeAsync(url, progress, cancellationToken);
}
