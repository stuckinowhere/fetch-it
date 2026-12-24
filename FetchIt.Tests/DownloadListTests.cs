using FetchIt.Models;
using FetchIt.Services;
using FetchIt.ViewModels;

namespace FetchIt.Tests;

/// <summary>Several links at the same time, each with its own row.</summary>
public sealed class DownloadListTests : IDisposable
{
    private readonly string _settings = Path.Combine(Path.GetTempPath(), "fetchit-parallel-" + Guid.NewGuid().ToString("N") + ".json");

    public DownloadListTests()
    {
        // The setting is saved on every change; keep it away from the user's file.
        ParallelStore.PathOverride = _settings;
        ParallelStore.Reload();
    }

    public void Dispose()
    {
        ParallelStore.PathOverride = null;
        ParallelStore.Reload();
        try { File.Delete(_settings); } catch { }
    }

    private static (DownloadJob Job, TaskCompletionSource<string> Work) Add(MainViewModel vm, string url)
    {
        var work = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = vm.Enqueue(url, "", "Saving…", (_, token) =>
        {
            token.Register(() => work.TrySetCanceled(token));
            return work.Task;
        });
        return (job, work);
    }

    [Fact]
    public async Task Only_as_many_links_run_as_the_setting_allows_and_the_next_starts_when_one_ends()
    {
        var vm = new MainViewModel { LinksAtOnce = 2 };
        var first = Add(vm, "https://x.com/a/status/1");
        var second = Add(vm, "https://x.com/a/status/2");
        var third = Add(vm, "https://x.com/a/status/3");
        vm.StartWaitingJobs();

        Assert.Equal(JobState.Running, first.Job.State);
        Assert.Equal(JobState.Running, second.Job.State);
        Assert.Equal(JobState.Waiting, third.Job.State);
        // Newest on top.
        Assert.Same(third.Job, vm.Downloads[0]);

        first.Work.SetResult("Saved to Downloads.");
        await first.Job.Finished;
        await WaitFor(() => third.Job.State == JobState.Running);

        Assert.Equal(JobState.Done, first.Job.State);
        Assert.Equal("Saved to Downloads.", first.Job.StatusText);
        Assert.True(first.Job.ShowOpenFolder);
        Assert.Equal(JobState.Running, second.Job.State);
    }

    [Fact]
    public async Task A_higher_setting_starts_the_waiting_links_at_once()
    {
        var vm = new MainViewModel { LinksAtOnce = 1 };
        var first = Add(vm, "https://x.com/a/status/1");
        var second = Add(vm, "https://x.com/a/status/2");
        vm.StartWaitingJobs();
        Assert.Equal(JobState.Waiting, second.Job.State);

        vm.LinksAtOnce = 2;

        Assert.Equal(JobState.Running, second.Job.State);
        Assert.Equal(2, ParallelStore.Links);
        first.Work.SetResult("ok");
        second.Work.SetResult("ok");
        await Task.WhenAll(first.Job.Finished, second.Job.Finished);
    }

    [Fact]
    public async Task Stop_ends_one_link_and_leaves_the_others_running()
    {
        var vm = new MainViewModel { LinksAtOnce = 2 };
        var first = Add(vm, "https://x.com/a/status/1");
        var second = Add(vm, "https://x.com/a/status/2");
        var third = Add(vm, "https://x.com/a/status/3");
        vm.StartWaitingJobs();

        // A waiting link stops with no work to cancel.
        third.Job.StopCommand.Execute(null);
        Assert.Equal(JobState.Stopped, third.Job.State);

        first.Job.StopCommand.Execute(null);
        await first.Job.Finished;

        Assert.Equal(JobState.Stopped, first.Job.State);
        Assert.Equal(JobState.Running, second.Job.State);
        Assert.False(first.Job.ShowOpenFolder);

        first.Job.RemoveCommand.Execute(null);
        Assert.DoesNotContain(first.Job, vm.Downloads);
        // A running link cannot be taken off the list.
        second.Job.RemoveCommand.Execute(null);
        Assert.Contains(second.Job, vm.Downloads);
        second.Work.SetResult("ok");
        await second.Job.Finished;
    }

    [Fact]
    public async Task A_failed_link_shows_why_in_its_row_and_the_next_one_starts()
    {
        var vm = new MainViewModel { LinksAtOnce = 1 };
        var first = Add(vm, "https://x.com/a/status/1");
        var second = Add(vm, "https://x.com/a/status/2");
        vm.StartWaitingJobs();

        first.Work.SetException(new InvalidOperationException("Could not save those files."));
        await first.Job.Finished;
        await WaitFor(() => second.Job.State == JobState.Running);

        Assert.Equal(JobState.Failed, first.Job.State);
        Assert.True(first.Job.IsError);
        Assert.Equal(L.Translate("Could not save those files."), first.Job.StatusText);
        second.Work.SetResult("ok");
        await second.Job.Finished;
    }

    [Fact]
    public void Review_unchecks_only_files_without_people()
    {
        var vm = new MainViewModel();
        var added = Add(vm, "https://x.com/a/status/1");

        MainViewModel.ShowReview(added.Job, [
            new PeopleSorter.Classification("a.jpg", PeopleCheck.HasPeople),
            new PeopleSorter.Classification("b.jpg", PeopleCheck.NoPeople),
            new PeopleSorter.Classification("c.jpg", PeopleCheck.Unknown)]);

        Assert.True(added.Job.ShowFiles);
        Assert.Equal(["a.jpg", "b.jpg", "c.jpg"], added.Job.Files.Select(file => file.Name));
        Assert.Equal([true, false, true], added.Job.Files.Select(file => file.IsSelected));
    }

    [Fact]
    public void Several_links_split_at_spaces_and_line_ends_and_one_link_stays_whole()
    {
        Assert.Equal(
            ["https://x.com/a/status/1", "https://youtu.be/abc", "https://x.com/a/status/2"],
            MainViewModel.SplitLinks("https://x.com/a/status/1\r\nhttps://youtu.be/abc  not-a-link\thttps://x.com/a/status/2 https://youtu.be/abc"));
        // A link inside a link is one link.
        Assert.Single(MainViewModel.SplitLinks("https://example.com/go?to=https://x.com/a/status/1"));
        Assert.Empty(MainViewModel.SplitLinks(null));
    }

    [Fact]
    public void The_fetch_button_says_how_many_links_it_will_download()
    {
        var vm = new MainViewModel { Url = "https://x.com/a/status/1" };
        Assert.Equal(L.Fetch, vm.FetchLabel);

        vm.Url = "https://x.com/a/status/1 https://x.com/a/status/2 https://x.com/a/status/3";
        Assert.Equal(L.Format("Download {0}", 3), vm.FetchLabel);
    }

    [Fact]
    public async Task Confirm_moves_only_unchecked_files()
    {
        var folder = Path.Combine(Path.GetTempPath(), "fetchit-confirm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "keep.jpg"), "keep");
            File.WriteAllText(Path.Combine(folder, "drop.jpg"), "drop");

            var vm = new MainViewModel();
            var added = Add(vm, "https://x.com/a/status/1");
            added.Job.Folder = folder;
            added.Job.SavedNames = ["keep.jpg", "drop.jpg"];
            MainViewModel.ShowReview(added.Job, [
                new PeopleSorter.Classification("keep.jpg", PeopleCheck.HasPeople),
                new PeopleSorter.Classification("drop.jpg", PeopleCheck.NoPeople)]);
            added.Job.Begin();
            added.Job.End(JobState.Done, "ok");

            await added.Job.ConfirmSeparateCommand.ExecuteAsync(null);

            Assert.True(File.Exists(Path.Combine(folder, "keep.jpg")));
            Assert.False(File.Exists(Path.Combine(folder, "drop.jpg")));
            Assert.True(File.Exists(Path.Combine(folder, L.WithoutPeople, "drop.jpg")));
            Assert.False(added.Job.ShowFiles);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_setting_keeps_only_the_offered_values_and_survives_a_reload()
    {
        ParallelStore.Save(8, 3);
        ParallelStore.Reload();
        Assert.Equal(8, ParallelStore.Files);
        Assert.Equal(3, ParallelStore.Links);

        ParallelStore.Save(500, 0);
        ParallelStore.Reload();
        Assert.Equal(ParallelStore.DefaultFiles, ParallelStore.Files);
        Assert.Equal(ParallelStore.DefaultLinks, ParallelStore.Links);

        File.WriteAllText(_settings, "not json");
        ParallelStore.Reload();
        Assert.Equal(ParallelStore.DefaultFiles, ParallelStore.Files);
    }

    [Fact]
    public async Task A_separating_job_does_not_take_a_parallel_download_slot_and_keeps_open_folder_on_error()
    {
        var vm = new MainViewModel { LinksAtOnce = 1 };
        var first = Add(vm, "https://x.com/a/status/1");
        vm.StartWaitingJobs();
        first.Work.SetResult("Saved.");
        await first.Job.Finished;

        // Simulate people-check running on the finished download.
        first.Job.IsSeparating = true;
        first.Job.Begin("Checking people…");

        var second = Add(vm, "https://x.com/a/status/2");
        vm.StartWaitingJobs();

        Assert.Equal(JobState.Running, second.Job.State);

        // Even if people-check fails, the finished download keeps Open folder.
        first.Job.IsSeparating = false;
        first.Job.End(JobState.Failed, "error");
        Assert.True(first.Job.ShowOpenFolder);

        second.Work.SetResult("ok");
        await second.Job.Finished;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }
}
