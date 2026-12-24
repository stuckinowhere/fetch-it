using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FetchIt.Models;
using FetchIt.Services;

namespace FetchIt.ViewModels;

public enum JobState
{
    Waiting,
    Running,
    Done,
    Failed,
    Stopped
}

/// <summary>One saved file in the review list: unchecked files are set aside on confirm.</summary>
public sealed partial class SavedFile : ObservableObject
{
    public string Name { get; }

    public SavedFile(string name, bool isSelected = true)
    {
        Name = name;
        _isSelected = isSelected;
    }

    [ObservableProperty] private bool _isSelected = true;
}

/// <summary>One link being saved: a row in the downloads list with its own progress.</summary>
public sealed partial class DownloadJob : ObservableObject
{
    private readonly Action<DownloadJob> _openFolder;
    private readonly Func<DownloadJob, Task> _separate;
    private readonly Func<DownloadJob, Task> _confirmSeparate;
    private readonly Action<DownloadJob> _remove;
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal DownloadJob(
        string url,
        string title,
        string firstStatus,
        Func<DownloadJob, CancellationToken, Task<string>> work,
        Action<DownloadJob> openFolder,
        Func<DownloadJob, Task> separate,
        Func<DownloadJob, Task> confirmSeparate,
        Action<DownloadJob> remove)
    {
        Url = url;
        _title = title;
        _firstStatus = firstStatus;
        Work = work;
        _openFolder = openFolder;
        _separate = separate;
        _confirmSeparate = confirmSeparate;
        _remove = remove;
        _statusText = L.T("Waiting…");
        Progress = new Progress<FetchProgress>(Report);
    }

    public string Url { get; }
    private readonly string _firstStatus;

    /// <summary>Does the job and returns the line the row shows when it is done.</summary>
    internal Func<DownloadJob, CancellationToken, Task<string>> Work { get; }
    internal CancellationTokenSource Cancel { get; private set; } = new();
    internal IProgress<FetchProgress> Progress { get; }

    /// <summary>Completes when the job is done, failed or stopped.</summary>
    internal Task Finished => _finished.Task;

    internal string Folder { get; set; } = "";
    internal IReadOnlyList<string> SavedNames { get; set; } = [];
    internal bool IsSeparating { get; set; }
    internal bool HasSaved { get; private set; }

    [ObservableProperty] private string _title;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _isIndeterminate = true;

    public ObservableCollection<SavedFile> Files { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSeparate))]
    [NotifyPropertyChangedFor(nameof(ShowConfirm))]
    private bool _showFiles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(IsFinished))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    [NotifyPropertyChangedFor(nameof(IsOk))]
    [NotifyPropertyChangedFor(nameof(IsQuiet))]
    [NotifyPropertyChangedFor(nameof(ShowBar))]
    [NotifyPropertyChangedFor(nameof(ShowOpenFolder))]
    [NotifyPropertyChangedFor(nameof(ShowSeparate))]
    [NotifyPropertyChangedFor(nameof(ShowConfirm))]
    private JobState _state = JobState.Waiting;

    public bool IsActive => State is JobState.Waiting or JobState.Running;
    public bool IsFinished => !IsActive;
    public bool IsError => State == JobState.Failed;
    public bool IsOk => State == JobState.Done;
    public bool IsQuiet => State is JobState.Waiting or JobState.Running or JobState.Stopped;
    public bool ShowBar => State == JobState.Running;
    public bool ShowOpenFolder => (State == JobState.Done || HasSaved) && !IsActive && Folder.Length > 0;
    public bool ShowSeparate => State == JobState.Done && !ShowFiles && SavedNames.Count > 1;
    public bool ShowConfirm => State == JobState.Done && ShowFiles;

    private void Report(FetchProgress update)
    {
        if (State != JobState.Running)
            return;
        if (update.HasPercent || update.Percent > 0)
        {
            IsIndeterminate = false;
            Percent = update.Percent;
        }
        if (!string.IsNullOrWhiteSpace(update.Status))
            StatusText = L.Translate(update.Status);
    }

    internal void Begin(string? status = null)
    {
        if (Cancel.IsCancellationRequested)
        {
            var old = Cancel;
            Cancel = new CancellationTokenSource();
            old.Dispose();
        }
        Percent = 0;
        IsIndeterminate = true;
        StatusText = L.Translate(status ?? _firstStatus);
        State = JobState.Running;
    }

    internal void End(JobState state, string status)
    {
        if (state == JobState.Done)
            HasSaved = true;
        StatusText = status;
        State = state;
        OnPropertyChanged(nameof(ShowOpenFolder));
        OnPropertyChanged(nameof(ShowSeparate));
        OnPropertyChanged(nameof(ShowConfirm));
        _finished.TrySetResult();
    }

    internal void Dispose() => Cancel.Dispose();

    [RelayCommand]
    private void Stop()
    {
        if (!IsActive)
            return;
        var waiting = State == JobState.Waiting;
        Cancel.Cancel();
        // A waiting job has no work to notice the cancel.
        if (waiting)
            End(JobState.Stopped, L.T("Stopped."));
    }

    [RelayCommand]
    private void OpenFolder() => _openFolder(this);

    [RelayCommand]
    private Task Separate() => _separate(this);

    [RelayCommand]
    private Task ConfirmSeparate() => _confirmSeparate(this);

    [RelayCommand]
    private void Remove()
    {
        if (IsFinished)
            _remove(this);
    }
}
