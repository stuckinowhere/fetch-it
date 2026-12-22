using Avalonia.Controls;
using Avalonia.Threading;
using FetchIt.Services;

namespace FetchIt.Views;

/// <summary>Sign in through real Chrome; use the built-in window only when Chrome cannot run.</summary>
internal static class InstagramSignInFlow
{
    public static async Task<bool> RunAsync(Window owner, CancellationToken cancellationToken)
    {
        if (ChromeSignIn.FindChrome() is { } chrome)
        {
            var result = await new ChromeSignIn(chrome, SessionCookies.ChromeProfile, ChromeSignIn.LoginUrl)
                .RunAsync(cancellationToken);
            if (result.Status == ChromeSignInStatus.SignedIn)
            {
                SessionCookies.Save(result.Cookies);
                return SessionCookies.HasUsableFile();
            }

            if (result.Status == ChromeSignInStatus.Closed)
                return false;
        }

        return await WithBuiltInWindowAsync(owner, cancellationToken);
    }

    public static async Task<bool> RunXAsync(Window owner, CancellationToken cancellationToken)
    {
        // Launch clean Chrome (without --remote-debugging-port) on the persistent
        // x-browser profile so Google/Apple/X sign-in are not blocked.
        if (ChromeSignIn.FindChrome() is { } chrome)
        {
            Directory.CreateDirectory(XBrowserService.ProfileDir);
            var start = new System.Diagnostics.ProcessStartInfo(chrome) { UseShellExecute = false };
            start.ArgumentList.Add($"--user-data-dir={XBrowserService.ProfileDir}");
            start.ArgumentList.Add("--no-first-run");
            start.ArgumentList.Add("--no-default-browser-check");
            start.ArgumentList.Add(ChromeSignIn.XLoginUrl);
            try
            {
                using var proc = System.Diagnostics.Process.Start(start);
                if (proc is not null)
                {
                    await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    return XBrowserService.HasSavedProfile();
                }
            }
            catch (OperationCanceledException)
            {
                return XBrowserService.HasSavedProfile();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not start Chrome for X sign-in: {ex.Message}");
            }
        }

        return await WithBuiltInWindowAsync(owner, cancellationToken, ChromeSignInSite.X);
    }

    private static async Task<bool> WithBuiltInWindowAsync(
        Window owner,
        CancellationToken cancellationToken,
        ChromeSignInSite site = ChromeSignInSite.Instagram)
    {
        var window = new InstagramLoginWindow(site);
        await using var close = cancellationToken.Register(() =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (window.IsVisible)
                    window.Close(false);
            });
        });
        var result = await window.ShowDialog<bool>(owner);
        return result && (site == ChromeSignInSite.X
            ? XSessionCookies.HasUsableFile()
            : SessionCookies.HasUsableFile());
    }
}
