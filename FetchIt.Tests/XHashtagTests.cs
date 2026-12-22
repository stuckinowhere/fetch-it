using FetchIt.Models;
using FetchIt.Services;
using FetchIt.ViewModels;

namespace FetchIt.Tests;

public class XHashtagTests
{
    private const string CosholicUrl =
        "https://x.com/hashtag/%E3%82%B3%E3%82%B9%E3%83%9B%E3%83%AA%E3%83%83%E3%82%AF%E3%83%95%E3%82%A9%E3%83%88%E3%82%BB%E3%83%83%E3%82%B7%E3%83%A7%E3%83%B311?src=hashtag_click";

    [Fact]
    public void Hashtag_url_decodes_unicode_and_canonicalizes_to_image_search()
    {
        Assert.Equal("コスホリックフォトセッション11", MediaRouter.XHashtagName(CosholicUrl));
        Assert.Equal("コスホリックフォトセッション11", MediaRouter.XCollectionName(CosholicUrl));
        Assert.True(MediaRouter.IsXTimeline(CosholicUrl));
        Assert.Equal(
            "https://x.com/search?q=%23%E3%82%B3%E3%82%B9%E3%83%9B%E3%83%AA%E3%83%83%E3%82%AF%E3%83%95%E3%82%A9%E3%83%88%E3%82%BB%E3%83%83%E3%82%B7%E3%83%A7%E3%83%B311",
            MediaRouter.CanonicalPublicUrl(CosholicUrl));
        Assert.Equal("コスホリックフォトセッション11", MediaRouter.SanitizeFolderName("コスホリックフォトセッション11"));
    }

    [Fact]
    public void Search_url_is_timeline_while_single_post_is_not()
    {
        const string search = "https://x.com/search?q=%23cosplay+photo&src=typed_query";
        Assert.Null(MediaRouter.XHashtagName(search));
        Assert.Equal("#cosplay photo", MediaRouter.XSearchQuery(search));
        Assert.Equal("cosplay photo", MediaRouter.XCollectionName(search));
        Assert.True(MediaRouter.IsXTimeline(search));
        Assert.Equal("https://x.com/search?q=%23cosplay%20photo", MediaRouter.CanonicalPublicUrl(search));

        const string tweet = "https://x.com/user/status/1234567890";
        Assert.False(MediaRouter.IsXTimeline(tweet));
        Assert.Null(MediaRouter.XHashtagName(tweet));
        Assert.Null(MediaRouter.XCollectionName(tweet));
    }

    [Fact]
    public void X_cookies_filter_only_x_and_twitter_domains()
    {
        const string json = """
            {"id":2,"result":{"cookies":[
              {"name":"auth_token","value":"tok123","domain":".x.com","path":"/","expires":1900000000,"session":false,"secure":true},
              {"name":"ct0","value":"csrf456","domain":".twitter.com","path":"/","expires":1900000000,"session":false,"secure":true},
              {"name":"SID","value":"google-secret","domain":".google.com","path":"/","expires":1900000000,"session":false,"secure":true},
              {"name":"auth_token","value":"evil","domain":".notx.com","path":"/","expires":1900000000,"session":false,"secure":true}
            ]}}
            """;

        var rows = ChromeSignIn.XCookies(json);
        Assert.Equal(2, rows.Count);
        Assert.True(ChromeSignIn.HasXSession(rows));
        Assert.False(ChromeSignIn.HasXSession([new CookieRow(".x.com", "/", true, 0, "ct0", "csrf456")]));
    }

    [Fact]
    public void XSessionCookies_evaluates_auth_token_expiry()
    {
        var now = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        string Text(long expires) => NetscapeCookies.ToText(
        [
            new CookieRow(".x.com", "/", true, expires, "auth_token", "tok123"),
            new CookieRow(".x.com", "/", true, expires, "ct0", "csrf456")
        ]);

        Assert.Equal(SessionState.None, XSessionCookies.Evaluate(null, now).State);
        Assert.Equal(SessionState.Active, XSessionCookies.Evaluate(Text(0), now).State);
        Assert.Equal(SessionState.Active, XSessionCookies.Evaluate(Text(now.AddDays(30).ToUnixTimeSeconds()), now).State);
        Assert.Equal(SessionState.Expired, XSessionCookies.Evaluate(Text(now.AddDays(-1).ToUnixTimeSeconds()), now).State);
    }

    [Fact]
    public void X_search_parser_gives_stable_names_and_deduplicates_pages()
    {
        var lines = new[]
        {
            """{"_url":"https://pbs.twimg.com/media/abc.jpg","category":"twitter","subcategory":"search","tweet_id":1001,"filename":"abc","extension":"jpg","type":"photo","content":"post 1"}""",
            """{"_url":"https://pbs.twimg.com/media/def.jpg","category":"twitter","subcategory":"search","tweet_id":1001,"filename":"def","extension":"jpg","type":"photo","content":"post 1"}""",
            """{"_url":"https://pbs.twimg.com/media/abc.jpg","category":"twitter","subcategory":"search","tweet_id":1001,"filename":"abc","extension":"jpg","type":"photo","content":"post 1"}"""
        };

        var probe = GalleryDlParser.ParseLines(lines, partial: false);
        Assert.Equal(2, probe.ImageCount);
        Assert.Equal(["1001_abc.jpg", "1001_def.jpg"], probe.Items.Select(i => i.SaveName));
        Assert.True(SaveClash.NamesIdentifyFiles(probe));
        Assert.Equal(DuplicateChoice.Skip, MainViewModel.ChoiceFor(probe));
    }

    [Fact]
    public void XHashtagPhotos_keeps_only_photos_and_sets_hashtag_title()
    {
        var raw = new MediaProbe
        {
            Title = "some random tweet text",
            Site = "X",
            ImageCount = 2,
            VideoCount = 1,
            Engine = EngineKind.GalleryDl,
            Items =
            [
                new MediaItem { Kind = MediaKind.Image, DownloadUrl = "https://pbs.twimg.com/media/a.jpg", SaveName = "1_a.jpg" },
                new MediaItem { Kind = MediaKind.Video, DownloadUrl = "https://video.twimg.com/v.mp4", SaveName = "1_v.mp4" },
                new MediaItem { Kind = MediaKind.Image, DownloadUrl = "https://pbs.twimg.com/media/b.jpg", SaveName = "2_b.jpg" }
            ]
        };

        var filtered = MediaFetcher.XHashtagPhotos(raw, CosholicUrl);
        Assert.Equal("#コスホリックフォトセッション11", filtered.Title);
        Assert.Equal(2, filtered.ImageCount);
        Assert.Equal(0, filtered.VideoCount);
        Assert.Equal(2, filtered.Items.Count);
    }

    [Fact]
    public void ReadXError_requests_sign_in_for_auth_required()
    {
        Assert.Equal(
            MediaRouter.XSessionMessage,
            GalleryDlService.ReadXError(timeline: true, hasSavedSession: true, "AuthRequired: authenticated cookies needed to access this timeline"));
        Assert.Equal(
            MediaRouter.XSessionMessage,
            GalleryDlService.ReadXError(timeline: true, hasSavedSession: false, ""));
        Assert.Equal(
            "Could not read that link.",
            GalleryDlService.ReadXError(timeline: false, hasSavedSession: false, "NotFoundError: tweet not found"));
    }

    [Fact]
    public void SaveFolderFor_uses_hashtag_folder_without_double_nesting()
    {
        var probe = new MediaProbe
        {
            Title = "#コスホリックフォトセッション11",
            Site = "X",
            ImageCount = 5,
            Engine = EngineKind.GalleryDl,
            Items = Enumerable.Range(1, 5)
                .Select(i => new MediaItem { Kind = MediaKind.Image, DownloadUrl = $"https://pbs.twimg.com/media/{i}.jpg" })
                .ToList()
        };

        var folder = MainViewModel.SaveFolderFor(@"C:\Downloads", CosholicUrl, probe);
        Assert.Equal(@"C:\Downloads\コスホリックフォトセッション11", folder);
        Assert.True(MainViewModel.ProbeSeconds(CosholicUrl) > 3600);
    }

    [Fact]
    public void ProfileListing_formats_X_status_and_rate_limit_wait()
    {
        var listing = new ProfileListing(site: "X");
        listing.Read("C:\\temp\\a.jpg");
        listing.Read("C:\\temp\\b.jpg");

        var prev = L.Language;
        try
        {
            L.Language = "en";
            Assert.Contains("Reading posts…", listing.Status(TimeSpan.FromSeconds(12)));
            listing.Read("[twitter][warning] Waiting until 23:15:00 for rate limit reset");
            Assert.Contains("X asked to wait until 23:15:00", listing.Status(TimeSpan.FromSeconds(13)));
        }
        finally
        {
            L.Language = prev;
        }
    }

    [Fact]
    public void XBrowserService_builds_orig_download_and_skips_avatars()
    {
        var built = XBrowserService.TryBuildItem(
            "https://pbs.twimg.com/media/Gabc123?format=png&name=small",
            "1890123456789",
            "cosplay photo");

        Assert.NotNull(built);
        Assert.Equal("Gabc123", built.Value.Key);
        Assert.Equal("https://pbs.twimg.com/media/Gabc123?format=png&name=orig", built.Value.Item.DownloadUrl);
        Assert.Equal("https://pbs.twimg.com/media/Gabc123?format=jpg&name=small", built.Value.Item.ThumbnailUrl);
        Assert.Equal("1890123456789_Gabc123.png", built.Value.Item.SaveName);

        Assert.Null(XBrowserService.TryBuildItem("https://pbs.twimg.com/profile_images/123/a.jpg", "1", "avatar"));
        Assert.Null(XBrowserService.TryBuildItem("https://example.com/media/abc.jpg", "1", "other"));
        Assert.True(XBrowserService.LooksLikeTargetPage("https://x.com/hashtag/foo"));
        Assert.True(XBrowserService.LooksLikeTargetPage("https://x.com/search?q=%23foo"));
        Assert.False(XBrowserService.LooksLikeTargetPage("https://x.com/home"));
        var targets = XBrowserService.TargetUrls(CosholicUrl);
        Assert.Equal(2, targets.Count);
        Assert.Equal(
            "https://x.com/search?q=%23%E3%82%B3%E3%82%B9%E3%83%9B%E3%83%AA%E3%83%83%E3%82%AF%E3%83%95%E3%82%A9%E3%83%88%E3%82%BB%E3%83%83%E3%82%B7%E3%83%A7%E3%83%B311&src=hashtag_click",
            targets[0]);
        Assert.Equal(
            "https://x.com/search?q=%23%E3%82%B3%E3%82%B9%E3%83%9B%E3%83%AA%E3%83%83%E3%82%AF%E3%83%95%E3%82%A9%E3%83%88%E3%82%BB%E3%83%83%E3%82%B7%E3%83%A7%E3%83%B311&src=hashtag_click&f=live",
            targets[1]);
    }
}
