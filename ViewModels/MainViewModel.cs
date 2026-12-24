using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FetchIt.Models;
using FetchIt.Services;

namespace FetchIt.ViewModels;

public interface IUiHost
{
    Task<string?> PickFolderAsync();
    Task<string?> ReadClipboardAsync();
    Task<bool> SignInInstagramAsync(CancellationToken cancellationToken);
    Task<bool> SignInXAsync(CancellationToken cancellationToken);
    Task ShowUpdateAsync(UpdateCheckResult result);
    Task ShowAlertAsync(string heading, string message, bool isError);
    Task<string?> AskQualityAsync(string title, IReadOnlyList<MediaQuality> qualities);
    Task<bool?> AskIncludeVideosAsync(int images, int videos);
    Task<bool> AskPasteLinkAsync(string link);
    Task ShowAccountAsync();
}

public partial class MainViewModel : ObservableObject
{
    private readonly MediaFetcher _fetcher;
    private CancellationTokenSource? _probeCts;
    private int _probeVersion;
    private string? _probingUrl;
    private CancellationTokenSource? _peopleCts;
    private readonly object _peopleGate = new();
    private const int MaxPreviewPeopleCheck = 200;
    private int _checkingUpdates;
    private double _viewportWidth;
    private double _viewportHeight;
    private string? _pasteOffer;
    private bool _askingPaste;

    public MainViewModel() : this(new MediaFetcher())
    {
    }

    public MainViewModel(MediaFetcher fetcher)
    {
        _fetcher = fetcher;
        FolderPath = FolderStore.Load();
        IsDark = ThemeStore.IsDark();
        RefreshAccount();
    }

    public IUiHost? Ui { get; set; }

    public ObservableCollection<PreviewCard> PreviewCards { get; } = [];
    [ObservableProperty] private IReadOnlyList<PreviewRow> _previewRows = [];
    private int _columns = 1;

    [ObservableProperty] private string _url = "";
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(IsSinglePreview))]
    private bool _hasPreview;
    [ObservableProperty] private string _folderPath = "";
    [ObservableProperty] private string _folderLabel = L.Downloads;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyHint))]
    [NotifyPropertyChangedFor(nameof(FetchLabel))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    private bool _isProbing;
    [ObservableProperty] private bool _showProgress;
    [ObservableProperty] private bool _progressIsIndeterminate;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";

    /// <summary>Every link being saved or already saved in this run of the app, newest first.</summary>
    public ObservableCollection<DownloadJob> Downloads { get; } = [];
    public bool HasDownloads => Downloads.Count > 0;

    public IReadOnlyList<int> FileChoices => ParallelStore.FileChoices;
    public IReadOnlyList<int> LinkChoices => ParallelStore.LinkChoices;

    /// <summary>Files of one link saved at the same time.</summary>
    [ObservableProperty] private int _filesAtOnce = ParallelStore.Files;

    /// <summary>Links saved at the same time; the rest wait in the list.</summary>
    [ObservableProperty] private int _linksAtOnce = ParallelStore.Links;

    partial void OnFilesAtOnceChanged(int value) => ParallelStore.Save(value, LinksAtOnce);

    partial void OnLinksAtOnceChanged(int value)
    {
        ParallelStore.Save(FilesAtOnce, value);
        StartWaitingJobs();
    }

    [ObservableProperty] private bool _isDark;
    [ObservableProperty] private bool _isSignedIn;
    [ObservableProperty] private double _tileWidth = 320;
    [ObservableProperty] private double _tileImageHeight = 180;

    public MediaProbe? Probe { get; private set; }
    public bool ShowEmptyHint => !HasPreview && !IsProbing;
    public bool IsSinglePreview => HasPreview && PreviewCards.Count == 1;
    public bool HasManyPreviews => PreviewCards.Count > 1;
    public PreviewCard? Hero => PreviewCards.Count == 1 ? PreviewCards[0] : null;
    public string FetchLabel => IsProbing && string.Equals(Url.Trim(), _probingUrl, StringComparison.Ordinal)
        ? L.Stop
        : SplitLinks(Url).Count is > 1 and var many ? L.Format("Download {0}", many) : L.Fetch;
    public string DownloadLabel => L.Download;
    public bool CanDownload => HasPreview && Probe is not null && !IsProbing && (!CanSelect || SelectedCount > 0);

    /// <summary>The list has several files and Download saves them one by one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    private bool _canSelect;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(SelectionText))]
    private int _selectedCount;

    public string SelectionText => L.Format("{0} of {1} selected", SelectedCount, PreviewCards.Count);

    // Marking thousands of tiles counts once, not once for each tile.
    private bool _countingPaused;

    private void CountSelected()
    {
        if (!_countingPaused)
            SelectedCount = PreviewCards.Count(card => card.IsSelected);
    }

    [RelayCommand]
    private void SelectAll() => SetAllSelected(true);

    [RelayCommand]
    private void SelectNone() => SetAllSelected(false);

    private void SetAllSelected(bool selected)
    {
        _countingPaused = true;
        try
        {
            foreach (var card in PreviewCards)
                card.IsSelected = selected;
        }
        finally
        {
            _countingPaused = false;
        }
        CountSelected();
    }

    /// <summary>The list with only the files the user left marked.</summary>
    internal MediaProbe SelectedProbe(MediaProbe probe)
    {
        if (!CanSelect || PreviewCards.All(card => card.IsSelected))
            return probe;

        var marked = PreviewCards.Where(card => card.IsSelected).Select(card => card.Item).ToHashSet();
        return probe.WithItems(probe.Items.Where(marked.Contains).ToList());
    }

    // A new link stops the reading of the old one. Downloads in the list go on.
    partial void OnUrlChanged(string value)
    {
        Interlocked.Increment(ref _probeVersion);
        _probingUrl = null;
        _probeCts?.Cancel();
        IsProbing = false;
        ClearResult();
        HideWork();
        OnPropertyChanged(nameof(FetchLabel));
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        if (Application.Current is { } app)
            IsDark = ThemeStore.Toggle(app);
    }

    private void OpenFolder(DownloadJob job)
    {
        try
        {
            var folder = job.Folder.Length > 0 ? job.Folder : FolderPath;
            if (!Directory.Exists(folder))
                return;
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Open folder failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ShowAccountAsync()
    {
        if (Ui is null)
            return;
        await Ui.ShowAccountAsync();
        RefreshAccount();
    }

    private void RefreshAccount()
        => IsSignedIn = SessionCookies.GetStatus().State == SessionState.Active
                        || XSessionCookies.GetStatus().State == SessionState.Active;

    public Task CheckUpdatesOnLaunchAsync() => CheckForUpdatesCoreAsync(notifyWhenCurrent: false);

    [RelayCommand]
    private Task CheckForUpdatesAsync() => CheckForUpdatesCoreAsync(notifyWhenCurrent: true);

    private async Task CheckForUpdatesCoreAsync(bool notifyWhenCurrent)
    {
        if (Interlocked.CompareExchange(ref _checkingUpdates, 1, 0) != 0)
            return;

        try
        {
            using var client = new GitHubUpdateClient();
            var result = await client.CheckAsync().ConfigureAwait(true);
            if (result.Status == UpdateCheckStatus.Current && !notifyWhenCurrent)
                return;
            if (Ui is null)
                return;
            await Ui.ShowUpdateAsync(result);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Update check failed: {ex.Message}");
            if (!notifyWhenCurrent || Ui is null)
                return;
            await Ui.ShowUpdateAsync(new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                AppVersion.Current,
                null,
                null,
                null,
                null,
                "Could not check for updates."));
        }
        finally
        {
            Interlocked.Exchange(ref _checkingUpdates, 0);
        }
    }

    partial void OnFolderPathChanged(string value)
    {
        FolderLabel = FolderDisplay(value);
        FolderStore.Save(value);
    }

    [RelayCommand]
    private async Task PickFolderAsync()
    {
        if (Ui is null)
            return;
        var picked = await Ui.PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            FolderPath = picked;
            if (!FolderStore.CanWrite(picked))
                await FailAsync("Windows blocked that folder. Pick another save folder.");
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task FetchAsync()
    {
        // A new fetch replaces the one in flight: the version check below drops
        // the stale result, so the latest links always win. Pressing the button
        // with the same link still being read keeps working as Stop.
        var requestedBox = Url.Trim();
        if (IsProbing && string.Equals(requestedBox, _probingUrl, StringComparison.Ordinal))
        {
            _probeCts?.Cancel();
            return;
        }

        var links = SplitLinks(Url);
        if (links.Count > 1)
        {
            await QueueLinksAsync(links);
            return;
        }

        if (!MediaRouter.TryParseHttpUrl(Url, out _))
        {
            await FailAsync("Not a link.");
            return;
        }

        var version = Interlocked.Increment(ref _probeVersion);
        _probeCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _probeCts = cts;

        var requested = Url.Trim();
        _probingUrl = requested;
        IsProbing = true;
        ShowWork("Reading link…", indeterminate: true);
        AppLog.Info($"fetch {AppLog.SafeUrl(Url)}");
        try
        {
            var probe = await ProbeWithSessionAsync(requested, cts.Token);
            // A partial list comes back after a Stop too, which a new link also triggers.
            if (version != _probeVersion || Url.Trim() != requested)
                return;
            ApplyProbe(probe);
            HideWork();
        }
        catch (OperationCanceledException)
        {
            if (version != _probeVersion)
                return;
            HideWork();
            IsProbing = false;
            if (!cts.IsCancellationRequested)
                await FailAsync(ProbeTimeoutMessage(Url));
        }
        catch (Exception ex)
        {
            if (version != _probeVersion)
                return;
            AppLog.Error($"fetch failed for {AppLog.SafeUrl(Url)}", ex);
            ClearResult();
            HideWork();
            IsProbing = false;
            await FailAsync(Short(ex.Message));
        }
        finally
        {
            if (_probeCts == cts)
                _probeCts = null;
            if (version == _probeVersion)
            {
                _probingUrl = null;
                IsProbing = false;
            }
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task DownloadAsync()
    {
        if (Probe is null || !HasPreview)
        {
            await FailAsync("Fetch first.");
            return;
        }

        var url = Url.Trim();
        var probe = SelectedProbe(Probe!);
        if (probe.Items.Count == 0)
            return;
        if (probe.Items.Count < Probe!.Items.Count)
            AppLog.Info($"selected {probe.Items.Count} of {Probe.Items.Count} files");
        if (probe.Qualities.Count > 1)
        {
            if (Ui is null)
                probe = OkRuService.WithSelectedQuality(probe, probe.Qualities[0].Url);
            else
            {
                string? picked;
                try
                {
                    picked = await Ui.AskQualityAsync(probe.Title, probe.Qualities);
                }
                catch (Exception ex)
                {
                    await FailAsync(Short(ex.Message));
                    return;
                }

                if (picked is null)
                    return;
                probe = OkRuService.WithSelectedQuality(probe, picked);
            }
        }

        try
        {
            if (await ChooseMediaAsync(probe, url) is not { } chosen)
                return;
            probe = chosen;
        }
        catch (Exception ex)
        {
            await FailAsync(Short(ex.Message));
            return;
        }

        // The download goes to the list, and the link box is free for the next link.
        if (IsInTheList(url))
            return;
        var chosenProbe = probe;
        var saveFolder = SaveFolderFor(FolderPath, url, chosenProbe);
        Enqueue(url, probe.Title, "Saving…", (job, token) => SaveAsync(job, chosenProbe, token), saveFolder);
        StartWaitingJobs();
    }

    /// <summary>Several links typed or pasted together, split at the spaces and line ends.</summary>
    internal static IReadOnlyList<string> SplitLinks(string? text)
        => (text ?? "")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => MediaRouter.TryParseHttpUrl(part, out _))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Several links go straight to the list, with no preview: each one is read
    /// and then saved whole, at the first quality the site offers.
    /// </summary>
    private async Task QueueLinksAsync(IReadOnlyList<string> links)
    {
        Interlocked.Increment(ref _probeVersion);
        _probingUrl = null;
        _probeCts?.Cancel();
        IsProbing = false;

        try
        {
            // One sign-in for all of them, before any starts.
            foreach (var link in links)
            {
                await EnsureInstagramSessionAsync(link, CancellationToken.None);
                await EnsureXSessionAsync(link, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            HideWork();
            await FailAsync(Short(ex.Message));
            return;
        }

        HideWork();
        AppLog.Info($"queue {links.Count} links");
        var baseFolder = FolderPath;
        foreach (var link in links)
        {
            if (!IsInTheList(link))
                Enqueue(link, ShortLink(link), "Reading link…", (job, token) => ReadThenSaveAsync(job, baseFolder, token));
        }

        Url = "";
        StartWaitingJobs();
    }

    private readonly object _jobGate = new();
    private bool _separating;

    private bool IsInTheList(string url)
    {
        lock (_jobGate)
            return Downloads.Any(job => job.IsActive && string.Equals(job.Url, url, StringComparison.Ordinal));
    }

    /// <summary>Adds a waiting row at the top of the list. StartWaitingJobs starts it.</summary>
    internal DownloadJob Enqueue(
        string url,
        string title,
        string firstStatus,
        Func<DownloadJob, CancellationToken, Task<string>> work,
        string? folder = null,
        Func<DownloadJob, Task>? confirmSeparate = null)
    {
        var job = new DownloadJob(
            url,
            string.IsNullOrWhiteSpace(title) ? ShortLink(url) : title,
            firstStatus,
            work,
            OpenFolder,
            SeparateAsync,
            confirmSeparate ?? ConfirmSeparateAsync,
            RemoveJob)
        {
            Folder = folder ?? SaveFolderFor(FolderPath, url)
        };
        lock (_jobGate)
            Downloads.Insert(0, job);
        OnPropertyChanged(nameof(HasDownloads));
        return job;
    }

    private void RemoveJob(DownloadJob job)
    {
        lock (_jobGate)
            Downloads.Remove(job);
        job.Dispose();
        OnPropertyChanged(nameof(HasDownloads));
    }

    /// <summary>Starts the oldest waiting links until as many run as the setting allows.</summary>
    internal void StartWaitingJobs()
    {
        lock (_jobGate)
        {
            while (Downloads.Count(job => job.State == JobState.Running && !job.IsSeparating) < LinksAtOnce
                   && Downloads.LastOrDefault(job => job.State == JobState.Waiting) is { } next)
                _ = RunJobAsync(next);
        }
    }

    private async Task RunJobAsync(DownloadJob job)
    {
        job.Begin();
        AppLog.Info($"download {AppLog.SafeUrl(job.Url)} -> {job.Folder}");
        try
        {
            var message = await job.Work(job, job.Cancel.Token);
            job.End(JobState.Done, message);
        }
        catch (OperationCanceledException)
        {
            job.End(JobState.Stopped, L.T("Stopped."));
        }
        catch (Exception ex)
        {
            AppLog.Error($"download failed for {AppLog.SafeUrl(job.Url)}", ex);
            job.End(JobState.Failed, L.Translate(Short(ex.Message)));
        }
        finally
        {
            StartWaitingJobs();
        }
    }

    private async Task<string> ReadThenSaveAsync(DownloadJob job, string baseFolder, CancellationToken token)
    {
        AppLog.Info($"fetch {AppLog.SafeUrl(job.Url)}");
        MediaProbe probe;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(ProbeSeconds(job.Url)));
            try
            {
                probe = await _fetcher.ProbeAsync(job.Url, job.Progress, timeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new InvalidOperationException(ProbeTimeoutMessage(job.Url));
            }
            catch (InvalidOperationException ex) when (
                ex.Message == MediaRouter.InstagramSessionMessage
                && MediaRouter.TryParseHttpUrl(job.Url, out var igUri)
                && MediaRouter.IsInstagram(igUri))
            {
                SessionCookies.SignOut();
                PostOnUi(RefreshAccount);
                throw;
            }
        }

        if (!string.IsNullOrWhiteSpace(probe.Title))
            job.Title = probe.Title;
        job.Folder = SaveFolderFor(baseFolder, job.Url, probe);
        if (probe.Qualities.Count > 1)
            probe = OkRuService.WithSelectedQuality(probe, probe.Qualities[0].Url);
        job.Progress.Report(new FetchProgress { Status = "Saving…" });
        return await SaveAsync(job, probe, token);
    }

    /// <summary>Saves the list and returns the line the row shows when it is done.</summary>
    private async Task<string> SaveAsync(DownloadJob job, MediaProbe probe, CancellationToken token)
    {
        var duplicate = ChoiceFor(probe);
        var existing = SaveClash.ExistingNames(job.Folder, probe);
        if (existing.Count > 0)
            AppLog.Info($"already saved: {existing.Count} of {probe.FileCount}; choice {duplicate}");
        if (IsAllSaved(probe, existing.Count, duplicate))
        {
            job.SavedNames = existing;
            return L.Format("Already saved in {0}.", FolderDisplay(job.Folder));
        }

        var note = await _fetcher.DownloadAsync(probe, job.Url, job.Folder, job.Progress, duplicate, token);
        // Only what this download saved: the folder also holds the user's other files.
        job.SavedNames = SaveClash.ExistingNames(job.Folder, probe);
        return note is null ? L.Format("Saved to {0}.", FolderDisplay(job.Folder)) : L.Translate(note);
    }

    /// <summary>
    /// A name from the site's own id is the same file, so a saved one is not
    /// fetched again: a repeat run of a big profile only brings what is new. A
    /// name taken from a title proves nothing, so that file keeps both copies
    /// unless the bytes match.
    /// </summary>
    internal static DuplicateChoice ChoiceFor(MediaProbe probe)
        => SaveClash.NamesIdentifyFiles(probe) ? DuplicateChoice.Skip : DuplicateChoice.KeepBoth;

    internal static bool IsAllSaved(MediaProbe probe, int existing, DuplicateChoice duplicate)
        => duplicate == DuplicateChoice.Skip && probe.Items.Count > 0 && existing >= probe.Items.Count;

    /// <summary>Asks about videos when the list has both kinds. Null means the user cancelled.</summary>
    internal async Task<MediaProbe?> ChooseMediaAsync(MediaProbe probe, string url)
    {
        if (Ui is null || !MediaFetcher.CanLeaveOutVideos(probe, url))
            return probe;

        return await Ui.AskIncludeVideosAsync(probe.ImageCount, probe.VideoCount) switch
        {
            true => probe,
            false => probe.PhotosOnly(),
            null => null
        };
    }

    /// <summary>A whole profile or X hashtag/search gets its own folder, so it never mixes with other downloads.</summary>
    internal static string SaveFolderFor(string folder, string url)
    {
        if (MediaRouter.InstagramProfileName(url) is { } user)
            return Path.Combine(folder, MediaRouter.SanitizeFolderName(user));
        if (MediaRouter.XCollectionName(url) is { } collection)
            return Path.Combine(folder, MediaRouter.SanitizeFolderName(collection));
        return folder;
    }

    /// <summary>
    /// Any download with more than one file gets its own folder so packs never
    /// spill loose files into the save folder. Profiles and routes that already
    /// organize into subfolders (like Kemono) keep their own layout.
    /// </summary>
    internal static string SaveFolderFor(string folder, string url, MediaProbe probe)
    {
        var baseFolder = SaveFolderFor(folder, url);
        if (MediaRouter.InstagramProfileName(url) is not null
            || MediaRouter.XCollectionName(url) is not null)
            return baseFolder;
        if (MediaRouter.TryParseHttpUrl(url, out var uri) && MediaRouter.IsKemono(uri))
            return baseFolder;
        if (probe.Items.Any(item => item.SaveName is { } name && (name.Contains('/') || name.Contains('\\'))))
            return baseFolder;

        var count = Math.Max(probe.FileCount, probe.Items.Count);
        if (count <= 1)
            return baseFolder;

        return Path.Combine(baseFolder, MediaRouter.SanitizeFolderName(probe.Title));
    }

    /// <summary>Checks a finished download and shows its files with the ones
    /// without people already unchecked, so the user confirms what moves.</summary>
    private async Task SeparateAsync(DownloadJob job)
    {
        // One at a time: the detector is heavy.
        if (_separating || job.State != JobState.Done || job.SavedNames.Count == 0)
            return;

        _separating = true;
        var previousStatus = job.StatusText;
        job.IsSeparating = true;
        job.Begin("Getting the people detector…");
        try
        {
            var found = await PeopleSorter.ClassifySavedAsync(job.Folder, job.SavedNames, job.Progress, job.Cancel.Token);
            ShowReview(job, found);
            job.End(JobState.Done, L.ReviewUnchecked);
        }
        catch (OperationCanceledException)
        {
            job.End(JobState.Done, previousStatus);
        }
        catch (Exception ex)
        {
            AppLog.Error("people check failed", ex);
            job.End(JobState.Failed, L.Translate(Short(ex.Message)));
        }
        finally
        {
            job.IsSeparating = false;
            _separating = false;
            StartWaitingJobs();
        }
    }

    /// <summary>Lists the checked files with the ones without people unchecked.</summary>
    internal static void ShowReview(DownloadJob job, IReadOnlyList<PeopleSorter.Classification> found)
    {
        job.Files.Clear();
        foreach (var item in found)
            job.Files.Add(new SavedFile(item.Name, item.Check != PeopleCheck.NoPeople));
        job.ShowFiles = job.Files.Count > 0;
    }

    /// <summary>Moves the unchecked files of the review list to their own folder.</summary>
    private Task ConfirmSeparateAsync(DownloadJob job)
    {
        if (job.State != JobState.Done || !job.ShowFiles)
            return Task.CompletedTask;

        var aside = job.Files.Where(file => !file.IsSelected).Select(file => file.Name).ToList();
        try
        {
            PeopleSorter.MoveNames(job.Folder, aside);
        }
        catch (Exception ex)
        {
            job.End(JobState.Failed, L.Translate(Short(ex.Message)));
            return Task.CompletedTask;
        }

        // The names are stale now: some files moved.
        job.SavedNames = [];
        job.Files.Clear();
        job.ShowFiles = false;
        job.End(JobState.Done, L.Format("Moved to {0}: {1}.", L.WithoutPeople, aside.Count));
        return Task.CompletedTask;
    }

    public async Task PasteIfEmptyAsync()
    {
        if (!string.IsNullOrWhiteSpace(Url) || Ui is null || _askingPaste || IsProbing)
            return;

        var clip = await Ui.ReadClipboardAsync();
        if (!MediaRouter.TryParseHttpUrl(clip, out _))
            return;

        var link = clip!.Trim();
        if (string.Equals(link, _pasteOffer, StringComparison.Ordinal))
            return;

        _askingPaste = true;
        try
        {
            var paste = await Ui.AskPasteLinkAsync(link);
            _pasteOffer = link;
            if (paste && string.IsNullOrWhiteSpace(Url))
                Url = link;
        }
        finally
        {
            _askingPaste = false;
        }
    }

    /// <summary>A link dropped onto the window: fill the box and start reading it.</summary>
    public Task AcceptDroppedLinkAsync(string? text)
    {
        var links = SplitLinks(text);
        if (links.Count == 0)
            return Task.CompletedTask;
        Url = string.Join(' ', links);
        return FetchCommand.ExecuteAsync(null);
    }

    internal static string ShortLink(string link)
    {
        var text = link.Trim();
        return text.Length <= 72 ? text : text[..69].TrimEnd() + "…";
    }

    private async Task<MediaProbe> ProbeWithSessionAsync(string url, CancellationToken token)
    {
        // The time limit covers reading the link only: signing in (with a 2FA
        // code, say) can take as long as the user needs.
        await EnsureInstagramSessionAsync(url, token);
        await EnsureXSessionAsync(url, token);
        try
        {
            return await ProbeTimedAsync(url, token);
        }
        catch (InvalidOperationException ex) when (
            ex.Message == MediaRouter.InstagramSessionMessage
            && MediaRouter.TryParseHttpUrl(url, out var uri)
            && MediaRouter.IsInstagram(uri))
        {
            SessionCookies.SignOut();
            RefreshAccount();
            await EnsureInstagramSessionAsync(url, token, forceSignIn: true);
            return await ProbeTimedAsync(url, token);
        }
        catch (InvalidOperationException ex) when (
            ex.Message == MediaRouter.XSessionMessage
            && MediaRouter.TryParseHttpUrl(url, out var uri)
            && MediaRouter.IsX(uri))
        {
            XSessionCookies.SignOut();
            RefreshAccount();
            await EnsureXSessionAsync(url, token, forceSignIn: true);
            return await ProbeTimedAsync(url, token);
        }
    }

    private async Task<MediaProbe> ProbeTimedAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(ProbeSeconds(url)));
        return await _fetcher.ProbeAsync(url, UiProgress(), timeout.Token);
    }

    private async Task EnsureInstagramSessionAsync(
        string url,
        CancellationToken token,
        bool forceSignIn = false)
    {
        if (!MediaRouter.TryParseHttpUrl(url, out var uri) || !MediaRouter.IsInstagram(uri))
            return;
        if (!forceSignIn && (SessionCookies.HasUsableFile() || ChromeCookieDb.IsReadable()))
            return;
        if (Ui is null)
            return;

        ShowWork("Sign in to Instagram…", indeterminate: true);
        var signedIn = await Ui.SignInInstagramAsync(token);
        RefreshAccount();
        if (!signedIn)
            throw new InvalidOperationException(MediaRouter.InstagramSessionMessage);
    }

    private async Task EnsureXSessionAsync(
        string url,
        CancellationToken token,
        bool forceSignIn = false)
    {
        if (!forceSignIn)
            return;
        if (!MediaRouter.TryParseHttpUrl(url, out var uri) || !MediaRouter.IsX(uri))
            return;
        if (Ui is null)
            return;

        ShowWork("Sign in to X…", indeterminate: true);
        var signedIn = await Ui.SignInXAsync(token);
        RefreshAccount();
        if (!signedIn)
            throw new InvalidOperationException(MediaRouter.XSessionMessage);
    }

    private IProgress<FetchProgress> UiProgress() => new Progress<FetchProgress>(update =>
    {
        if (update.HasPercent || update.Percent > 0)
        {
            ProgressIsIndeterminate = false;
            Progress = update.Percent;
        }
        if (!string.IsNullOrWhiteSpace(update.Status))
            ProgressText = L.Translate(update.Status);
    });

    private void ShowWork(string status, bool indeterminate)
    {
        ShowProgress = true;
        ProgressIsIndeterminate = indeterminate;
        if (indeterminate)
            Progress = 0;
        ProgressText = L.Translate(status);
    }

    private void HideWork()
    {
        ShowProgress = false;
        ProgressIsIndeterminate = false;
        Progress = 0;
        ProgressText = "";
    }

    internal void ApplyProbe(MediaProbe probe)
    {
        Probe = probe;
        Title = probe.Title;
        Summary = probe.Summary;
        ReplaceCards(probe.Items, probe.Items.Count > 1 && MediaFetcher.DownloadFollowsList(probe, Url));
        HasPreview = PreviewCards.Count > 0;
        NotifyPreviewLayout();
        _ = CheckPreviewPeopleAsync(probe);
    }

    /// <summary>After a selectable preview loads, unchecks the photos without people.</summary>
    private async Task CheckPreviewPeopleAsync(MediaProbe probe)
    {
        if (!CanSelect || PreviewCards.Count > MaxPreviewPeopleCheck)
            return;
        var cts = new CancellationTokenSource();
        lock (_peopleGate)
        {
            _peopleCts?.Cancel();
            _peopleCts = cts;
        }
        var token = cts.Token;
        try
        {
            var cards = PreviewCards
                .Where(card => card.Item.Kind == MediaKind.Image)
                .ToList();
            if (cards.Count == 0)
                return;

            foreach (var card in cards)
                card.Show();

            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (cards.Any(card => card.IsLoading) && DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(Probe, probe))
                    return;
                await Task.Delay(100, token).ConfigureAwait(false);
            }

            if (!ReferenceEquals(Probe, probe))
                return;

            await ToolBootstrapper.EnsureAsync(null, token).ConfigureAwait(false);
            using var detector = await PersonDetector.LoadAsync(token).ConfigureAwait(false);
            using var staging = ToolStaging.Create();

            var staged = await RunOnUiAsync(() =>
            {
                var list = new List<(PreviewCard Card, string Name)>();
                var index = 0;
                foreach (var card in cards)
                {
                    token.ThrowIfCancellationRequested();
                    if (card.Image is null)
                        continue;
                    var name = $"thumb-{index++}.png";
                    using var file = File.OpenWrite(Path.Combine(staging.Folder, name));
                    card.Image.Save(file, PngBitmapEncoderOptions.Default);
                    list.Add((card, name));
                }
                return list;
            }).ConfigureAwait(false);

            if (staged.Count == 0 || !ReferenceEquals(Probe, probe))
                return;

            await RunOnUiAsync(() =>
            {
                if (ReferenceEquals(Probe, probe))
                    ShowWork(L.T("Checking people…"), indeterminate: false);
            }).ConfigureAwait(false);
            try
            {
                var progress = new Progress<FetchProgress>(update => PostOnUi(() =>
                {
                    if (!ReferenceEquals(Probe, probe))
                        return;
                    ProgressText = update.Status;
                    if (update.HasPercent)
                        Progress = update.Percent;
                }));
                var found = await PeopleSorter.ClassifyAsync(
                    staging.Folder,
                    staged.Select(pair => pair.Name).ToList(),
                    (path, ct) => Task.Run(() => detector.CheckImage(path), ct),
                    progress,
                    token).ConfigureAwait(false);
                var uncheckedCount = await RunOnUiAsync(() =>
                    ReferenceEquals(Probe, probe)
                        ? ApplyPreviewCheck(staged.ToDictionary(pair => pair.Name, pair => pair.Card), found)
                        : 0).ConfigureAwait(false);
                AppLog.Info($"preview check: {staged.Count} photos, {uncheckedCount} without people unchecked");
            }
            finally
            {
                await RunOnUiAsync(() =>
                {
                    if (ReferenceEquals(Probe, probe))
                        HideWork();
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // A new link replaces this preview.
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not check the preview for people: {ex.Message}");
        }
        finally
        {
            lock (_peopleGate)
            {
                if (_peopleCts == cts)
                    _peopleCts = null;
            }
            cts.Dispose();
        }
    }

    private static Task RunOnUiAsync(Action action)
    {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    private static Task<T> RunOnUiAsync<T>(Func<T> action)
    {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
            return Task.FromResult(action());
        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    private static void PostOnUi(Action action)
    {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    /// <summary>Unchecks the reviewed photos without people. Returns how many changed.</summary>
    internal static int ApplyPreviewCheck(
        IReadOnlyDictionary<string, PreviewCard> byName,
        IReadOnlyList<PeopleSorter.Classification> found)
    {
        var uncheckedCount = 0;
        foreach (var item in found)
        {
            if (item.Check == PeopleCheck.NoPeople
                && byName.TryGetValue(item.Name, out var card)
                && card.IsSelected)
            {
                card.IsSelected = false;
                uncheckedCount++;
            }
        }
        return uncheckedCount;
    }

    private void ClearResult()
    {
        // Every key typed in the link box lands here, mostly with nothing to clear.
        lock (_peopleGate)
            _peopleCts?.Cancel();
        if (Probe is null && !HasPreview && PreviewCards.Count == 0)
            return;
        Probe = null;
        Title = "";
        Summary = "";
        ReplaceCards([], canSelect: false);
        HasPreview = false;
        NotifyPreviewLayout();
    }

    private void ReplaceCards(IReadOnlyList<MediaItem> items, bool canSelect)
    {
        foreach (var card in PreviewCards)
            card.Dispose();
        PreviewCards.Clear();
        var tiles = items.Count > 1;
        foreach (var item in items)
            PreviewCards.Add(new PreviewCard(item, tiles, canSelect, CountSelected));
        PreviewRows = PreviewRow.Split(PreviewCards, _columns);
        CanSelect = canSelect;
        SelectedCount = PreviewCards.Count;
        OnPropertyChanged(nameof(SelectionText));
    }

    public void FitPreview(double viewportWidth, double viewportHeight)
    {
        _viewportWidth = Math.Max(0, viewportWidth);
        _viewportHeight = Math.Max(0, viewportHeight);
        var width = _viewportWidth;
        var height = _viewportHeight;
        if (PreviewCards.Count <= 1)
        {
            TileWidth = Math.Max(240, width);
            TileImageHeight = Math.Max(180, height);
        }
        else
        {
            var cols = width >= 1000 ? 3 : width >= 640 ? 2 : 1;
            if (cols != _columns)
            {
                _columns = cols;
                PreviewRows = PreviewRow.Split(PreviewCards, cols);
            }

            const double gap = 16;
            TileWidth = Math.Max(200, Math.Floor((width - gap * (cols - 1)) / cols));
            TileImageHeight = Math.Max(120, Math.Floor(TileWidth * 9.0 / 16.0));
        }

        foreach (var card in PreviewCards)
        {
            card.TileWidth = TileWidth;
            card.TileImageHeight = TileImageHeight;
        }
    }

    private void NotifyPreviewLayout()
    {
        OnPropertyChanged(nameof(IsSinglePreview));
        OnPropertyChanged(nameof(HasManyPreviews));
        OnPropertyChanged(nameof(Hero));
        if (_viewportWidth > 0 || _viewportHeight > 0)
            FitPreview(_viewportWidth, _viewportHeight);
    }

    internal static string FolderDisplay(string path)
    {
        var downloads = FolderStore.WindowsDownloads();
        if (string.Equals(path.TrimEnd(Path.DirectorySeparatorChar), downloads.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            return L.Downloads;
        return Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name
            ? name
            : path;
    }

    private async Task FailAsync(string message)
    {
        if (Ui is null)
            return;
        await Ui.ShowAlertAsync(L.Error, L.Translate(message), isError: true);
    }

    // A listing ends by itself or by Stop, and keeps what it found either way.
    private const int WholeProfileSeconds = 30 * 24 * 60 * 60;

    internal static int ProbeSeconds(string url)
    {
        if (!MediaRouter.TryParseHttpUrl(url, out var uri))
            return 35;
        if (MediaRouter.IsGofile(uri))
            return 8;
        if (MediaRouter.IsKemono(uri))
            return 60;
        if (MediaRouter.InstagramProfileUrl(url) is not null
            || MediaRouter.IsXTimeline(url))
            return WholeProfileSeconds;
        if (MediaRouter.IsGalleryHost(uri))
            return (int)GalleryDlService.ReadLimit.TotalSeconds; // Every file is listed.
        return 35;
    }

    internal static string ProbeTimeoutMessage(string url) =>
        MediaRouter.TryParseHttpUrl(url, out var uri) && MediaRouter.IsGofile(uri)
            ? GofileService.UnreachableMessage
            : "That site took too long. Try again.";

    internal static string Short(string message)
    {
        if (message.Contains("invalid start of a value", StringComparison.OrdinalIgnoreCase)
            || message.Contains("BytePositionInLine", StringComparison.OrdinalIgnoreCase))
            return "Could not read that link.";
        if (message.Contains("SSL connection", StringComparison.OrdinalIgnoreCase))
            return "GoFile dropped the connection. Try again.";

        var line = message.Replace('\n', ' ').Trim();
        return line.Length > 72 ? line[..72].Trim() : line;
    }
}
