using FetchIt.Services;

namespace FetchIt.Tests;

public class GalleryDlServiceTests
{
    [Theory]
    [InlineData(@"C:\Users\a\Downloads\post_1.jpg", true)]
    [InlineData(@"# C:\Users\a\Downloads\post_1.jpg", true)]
    [InlineData("instagram/user/123.jpg", true)]
    [InlineData("[instagram][info] Visiting https://www.instagram.com/p/abc/", false)]
    [InlineData("[instagram][error] HttpError: 401 Unauthorized for 'https://www.instagram.com/p/abc/'", false)]
    [InlineData(@"[download][error] Failed to write C:\Users\a\Downloads\post_1.jpg", false)]
    [InlineData("[instagram][warning] Rate limit for https://www.instagram.com/", false)]
    [InlineData("", false)]
    public void LooksLikeSavedFile_ignores_log_and_error_lines(string line, bool saved)
        => Assert.Equal(saved, GalleryDlService.LooksLikeSavedFile(line));

    [Theory]
    [InlineData(true, true, "HTTP redirect to login page (https://www.instagram.com/accounts/login/)", true)]
    [InlineData(true, true, "HTTP redirect to home page (https://www.instagram.com/)", true)]
    [InlineData(true, true, "HttpError: 401 Unauthorized", true)]
    [InlineData(true, true, "Redirected to Challenge page", true)]
    [InlineData(true, true, "NotFoundError: post not found", false)]
    [InlineData(true, true, "", false)]
    [InlineData(true, false, "NotFoundError: post not found", true)]
    [InlineData(false, true, "HTTP redirect to login page", false)]
    [InlineData(false, true, "HTTP redirect to home page (https://www.instagram.com/)", false)]
    public void Saved_session_survives_failures_that_are_not_about_login(
        bool social, bool hasSavedSession, string toolOutput, bool asksToSignIn)
    {
        var expected = asksToSignIn ? MediaRouter.InstagramSessionMessage : "Could not read that link.";
        Assert.Equal(expected, GalleryDlService.ReadError(social, hasSavedSession, toolOutput));
    }

    [Fact]
    public void EnsureToolSucceeded_exit_zero_is_ok()
        => GalleryDlService.EnsureToolSucceeded(0, done: 0, fileCount: 3);

    [Fact]
    public void EnsureToolSucceeded_nonzero_without_saves_fails()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => GalleryDlService.EnsureToolSucceeded(1, done: 0, fileCount: 3));
        Assert.Equal("Could not save those files.", ex.Message);
    }

    [Fact]
    public void EnsureToolSucceeded_nonzero_after_partial_save_fails()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => GalleryDlService.EnsureToolSucceeded(1, done: 2, fileCount: 5));
        Assert.Equal("Saved 2 of 5 files.", ex.Message);
        Assert.True(MediaFetcher.IsPartialSaveMessage(ex.Message));
    }

    [Theory]
    [InlineData(0, 200, 0L, 0, "0 / 200")]
    [InlineData(1, 200, 0L, 1, "1 / 200")]
    [InlineData(100, 200, 0L, 60, "100 / 200  ·  about 1 min left")]
    [InlineData(100, 200, 0L, 300, "100 / 200  ·  about 5 min left")]
    [InlineData(190, 200, 0L, 190, "190 / 200  ·  about 10 s left")]
    [InlineData(200, 200, 0L, 60, "200 / 200")]
    [InlineData(10, 20, 5242880L, 5, "10 / 20  ·  1.0 MB/s  ·  about 5 s left")]
    public void BatchStatus_shows_only_what_is_known(int done, int total, long bytes, int seconds, string expected)
        => Assert.Equal(expected, GalleryDlService.BatchStatus(done, total, bytes, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Whole_profile_asks_for_every_photo_tab_and_not_metadata_or_reels()
    {
        var tabs = GalleryDlService.InstagramTabs.Split(',');
        Assert.Equal(["avatar", "highlights", "posts", "stories", "tagged"], tabs.Order());
    }
}
