using FetchIt.Models;
using FetchIt.Services;
using FetchIt.ViewModels;

namespace FetchIt.Tests;

public class GofileIdTests
{
    [Theory]
    [InlineData("https://gofile.id/gs/p-rLUt2G/", true)]
    [InlineData("https://www.gofile.id/play.php?code=2yUjzM", true)]
    [InlineData("https://gofile.io/d/abc123", false)]
    [InlineData("https://example.com/gs/p-rLUt2G/", false)]
    public void Router_recognises_gofile_id_separate_from_gofile_io(string url, bool expected)
    {
        Assert.True(MediaRouter.TryParseHttpUrl(url, out var uri));
        Assert.Equal(expected, MediaRouter.IsGofileId(uri));
        if (expected)
            Assert.False(MediaRouter.IsGofile(uri));
    }

    [Fact]
    public void Parses_shared_maker_page_with_selectable_direct_downloads()
    {
        const string html = """
            <!doctype html>
            <html><body>
            <script>window.MAKER_PAGE = {"title":"Gofile Premium","description":"2 files shared with Gofile","items":[
              {"name":"1.mov","size":"66.9 MB","thumbnail":"https://gofile.id/thumb.php?code=2yUjzM","destination":"https://gofile.id/play.php?code=2yUjzM"},
              {"name":"clip }; test.mp4","size":"8.3 MB","thumbnail":"/thumb.php?code=6m5co9","destination":"/play.php?code=6m5co9"}
            ]};</script>
            </body></html>
            """;

        var url = "https://gofile.id/gs/p-rLUt2G/";
        Assert.True(GofileIdService.TryParseMakerPage(html, new Uri(url), out var probe));

        Assert.Equal("Gofile Premium", probe.Title);
        Assert.Equal("Gofile.id", probe.Site);
        Assert.Equal(EngineKind.GalleryDl, probe.Engine);
        Assert.Equal(2, probe.VideoCount);
        Assert.Equal(0, probe.ImageCount);
        Assert.Equal(2, probe.Items.Count);

        Assert.Equal("1.mov", probe.Items[0].Title);
        Assert.Equal("1.mov", probe.Items[0].SaveName);
        Assert.Equal("https://gofile.id/thumb.php?code=2yUjzM", probe.Items[0].ThumbnailUrl);
        Assert.Equal("https://gofile.id/play.php?code=2yUjzM&download=1", probe.Items[0].DownloadUrl);

        Assert.Equal("clip test.mp4", probe.Items[1].SaveName);
        Assert.Equal("https://gofile.id/thumb.php?code=6m5co9", probe.Items[1].ThumbnailUrl);
        Assert.Equal("https://gofile.id/play.php?code=6m5co9&download=1", probe.Items[1].DownloadUrl);

        // Download follows the list so tiles are selectable and multi-file saves into a folder.
        Assert.True(MediaFetcher.DownloadFollowsList(probe, url));
        Assert.Equal(@"D:\Saved\Gofile Premium", MainViewModel.SaveFolderFor(@"D:\Saved", url, probe));
    }

    [Fact]
    public void Duplicate_and_unsafe_item_names_are_disambiguated_safely()
    {
        const string html = """
            <script>window.MAKER_PAGE = {"title":"Pack","items":[
              {"name":"../CON.mp4","destination":"https://gofile.id/play.php?code=aaa111"},
              {"name":"../CON.mp4","destination":"https://gofile.id/play.php?code=bbb222"}
            ]};</script>
            """;

        Assert.True(GofileIdService.TryParseMakerPage(html, new Uri("https://gofile.id/gs/p-1/"), out var probe));
        Assert.Equal(["fetch.mp4", "fetch_bbb222.mp4"], probe.Items.Select(i => i.SaveName));
    }

    [Fact]
    public void Parses_single_play_page_and_rejects_pages_without_video()
    {
        const string html = """
            <!doctype html>
            <html><head><title>1 · Gofile Premium</title></head>
            <body>
            <h1>clip_demo</h1>
            <video controls src="https://abc.r2.cloudflarestorage.com/gofilebid/videos/2yUjzM.mov?X-Amz-Signature=123"></video>
            </body></html>
            """;

        var url = "https://gofile.id/play.php?code=2yUjzM";
        Assert.True(GofileIdService.TryParsePlayPage(html, new Uri(url), out var probe));
        var item = Assert.Single(probe.Items);
        Assert.Equal("clip_demo", probe.Title);
        Assert.Equal("clip_demo.mov", item.SaveName);
        Assert.Equal("https://gofile.id/thumb.php?code=2yUjzM", item.ThumbnailUrl);
        Assert.Equal("https://gofile.id/play.php?code=2yUjzM&download=1", item.DownloadUrl);
        Assert.Equal(@"D:\Saved", MainViewModel.SaveFolderFor(@"D:\Saved", url, probe));

        Assert.False(GofileIdService.TryParsePlayPage("<html><body>Not found</body></html>", new Uri(url), out _));
    }

    [Fact]
    public void Gofile_id_thumbnails_and_referer_are_accepted()
    {
        var thumb = "https://gofile.id/thumb.php?code=2yUjzM";
        Assert.True(ThumbnailUrl.LooksLikeImage(thumb));
        Assert.Equal(new Uri("https://gofile.id/"), ThumbnailUrl.RefererFor(thumb));
        Assert.Equal(new Uri("https://gofile.io/"), ThumbnailUrl.RefererFor("https://gofile.io/d/abc"));
    }
}
