using System.Collections.Concurrent;
using Winstall.Models;
using Xunit;

namespace Atlas.Tests;

/// <summary>A tile host that records nothing - tiles in these tests are only carriers for a name
/// and an op, never clicked.</summary>
internal sealed class StubTileHost : IAppTileHost
{
    public void OnTileSelectionChanged() { }
    public Task InstallAsync(AppTileViewModel tile) => Task.CompletedTask;
    public Task UpdateAsync(AppTileViewModel tile) => Task.CompletedTask;
    public Task UninstallAsync(AppTileViewModel tile) => Task.CompletedTask;

    /// <summary>Flips the tile's own flag only - these tests never persist settings.</summary>
    public void TogglePin(AppTileViewModel tile) => tile.IsPinned = !tile.IsPinned;
}

/// <summary>A scriptable executor: records concurrency for both stages and lets a test decide what
/// each app does (succeed, fail, throw, or block until released).</summary>
internal sealed class FakeExecutor : IAppOperationExecutor
{
    private readonly Func<AppOperation, CancellationToken, Task<ActionResult>> _execute;
    private readonly Func<AppOperation, CancellationToken, Task>? _prepare;

    private int _prepareConcurrency;
    private int _executeConcurrency;

    public FakeExecutor(
        Func<AppOperation, CancellationToken, Task<ActionResult>> execute,
        Func<AppOperation, CancellationToken, Task>? prepare = null)
    {
        _execute = execute;
        _prepare = prepare;
    }

    public int PeakPrepareConcurrency { get; private set; }
    public int PeakExecuteConcurrency { get; private set; }
    public ConcurrentQueue<string> Executed { get; } = new();

    public async Task PrepareAsync(AppOperation op, CancellationToken ct)
    {
        var now = Interlocked.Increment(ref _prepareConcurrency);
        lock (this) PeakPrepareConcurrency = Math.Max(PeakPrepareConcurrency, now);
        try
        {
            if (_prepare is not null) await _prepare(op, ct);
        }
        finally { Interlocked.Decrement(ref _prepareConcurrency); }
    }

    public async Task<ActionResult> ExecuteAsync(AppOperation op, CancellationToken ct)
    {
        var now = Interlocked.Increment(ref _executeConcurrency);
        lock (this) PeakExecuteConcurrency = Math.Max(PeakExecuteConcurrency, now);
        try
        {
            var result = await _execute(op, ct);
            Executed.Enqueue(op.Tile.Name);
            return result;
        }
        finally { Interlocked.Decrement(ref _executeConcurrency); }
    }
}

public sealed class InstallQueueTests
{
    private static readonly StubTileHost Host = new();

    private static AppOperation Op(string name, DeployOperation operation = DeployOperation.Install)
    {
        var package = new PackageSearchResult(name + ".Id", name, "1.0", "winget", null, "");
        return new AppOperation(new AppTileViewModel(package, Host), operation);
    }

    private static Task<ActionResult> Ok(AppOperation op, CancellationToken ct) =>
        Task.FromResult(ActionResult.Ok("installed"));

    [Fact]
    public async Task Runs_a_single_op_to_Done()
    {
        var executor = new FakeExecutor(Ok);
        await using var queue = new InstallQueue(executor);
        var op = Op("7zip");

        await queue.EnqueueAsync(op);

        Assert.Equal(AppOperationStatus.Done, op.Status);
        Assert.Equal("installed", op.Message);
        Assert.True(op.IsFinished);
    }

    [Fact]
    public async Task A_failed_result_marks_the_op_Failed_without_throwing()
    {
        var executor = new FakeExecutor((op, ct) => Task.FromResult(ActionResult.Fail("exit 1603")));
        await using var queue = new InstallQueue(executor);
        var op = Op("BadApp");

        await queue.EnqueueAsync(op);

        Assert.Equal(AppOperationStatus.Failed, op.Status);
        Assert.Equal("exit 1603", op.Message);
    }

    [Fact]
    public async Task An_executor_that_throws_fails_only_that_op()
    {
        var executor = new FakeExecutor((op, ct) => op.Tile.Name == "Boom"
            ? throw new InvalidOperationException("installer exploded")
            : Task.FromResult(ActionResult.Ok("installed")));
        await using var queue = new InstallQueue(executor);
        var ops = new[] { Op("Fine1"), Op("Boom"), Op("Fine2") };

        await queue.EnqueueAsync(ops);

        Assert.Equal(AppOperationStatus.Done, ops[0].Status);
        Assert.Equal(AppOperationStatus.Failed, ops[1].Status);
        Assert.Equal("installer exploded", ops[1].Message);
        // The whole point: one bad installer must not abort the batch.
        Assert.Equal(AppOperationStatus.Done, ops[2].Status);
    }

    [Fact]
    public async Task Installs_are_serialized_even_though_several_are_queued()
    {
        // Each execute lingers, so any parallelism in the install stage would show up as a peak > 1.
        var executor = new FakeExecutor(async (op, ct) =>
        {
            await Task.Delay(25, ct);
            return ActionResult.Ok("installed");
        });
        await using var queue = new InstallQueue(executor);

        await queue.EnqueueAsync(Op("A"), Op("B"), Op("C"), Op("D"));

        Assert.Equal(1, executor.PeakExecuteConcurrency);
        Assert.Equal(4, executor.Executed.Count);
    }

    [Fact]
    public async Task Prepare_runs_in_parallel_while_installs_queue_up()
    {
        // Hold every prepare until all four have arrived; if the stage were serial this would
        // deadlock and the test would time out rather than pass.
        var arrived = new CountdownEvent(4);
        var executor = new FakeExecutor(Ok, async (op, ct) =>
        {
            arrived.Signal();
            await Task.Run(() => arrived.Wait(TimeSpan.FromSeconds(10)), ct);
        });
        await using var queue = new InstallQueue(executor, prepareWorkers: 4);

        await queue.EnqueueAsync(Op("A"), Op("B"), Op("C"), Op("D"));

        Assert.Equal(4, executor.PeakPrepareConcurrency);
    }

    [Fact]
    public async Task Cancelling_before_the_op_starts_never_runs_it()
    {
        var executor = new FakeExecutor(Ok);
        await using var queue = new InstallQueue(executor);
        var op = Op("NeverRuns");
        op.Cancel();

        await queue.EnqueueAsync(op);

        Assert.Equal(AppOperationStatus.Cancelled, op.Status);
        Assert.Empty(executor.Executed);
    }

    [Fact]
    public async Task Cancelling_mid_run_cancels_that_op_and_lets_the_next_one_through()
    {
        var running = new TaskCompletionSource();
        var ops = new[] { Op("Slow"), Op("After") };

        var executor = new FakeExecutor(async (op, ct) =>
        {
            if (op.Tile.Name != "Slow") return ActionResult.Ok("installed");
            running.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct); // until cancelled
            return ActionResult.Ok("unreachable");
        });

        await using var queue = new InstallQueue(executor);
        var batch = queue.EnqueueAsync(ops);

        await running.Task; // the slow op is genuinely in the install stage
        ops[0].Cancel();
        await batch;

        Assert.Equal(AppOperationStatus.Cancelled, ops[0].Status);
        Assert.Equal(AppOperationStatus.Done, ops[1].Status);
    }

    [Fact]
    public async Task CancelAll_cancels_everything_still_in_flight()
    {
        var running = new TaskCompletionSource();
        var executor = new FakeExecutor(async (op, ct) =>
        {
            running.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ActionResult.Ok("unreachable");
        });

        await using var queue = new InstallQueue(executor);
        var ops = new[] { Op("A"), Op("B"), Op("C") };
        var batch = queue.EnqueueAsync(ops);

        await running.Task;
        queue.CancelAll(ops);
        await batch;

        Assert.All(ops, o => Assert.Equal(AppOperationStatus.Cancelled, o.Status));
    }

    [Fact]
    public async Task Enqueueing_nothing_completes_immediately()
    {
        var executor = new FakeExecutor(Ok);
        await using var queue = new InstallQueue(executor);

        await queue.EnqueueAsync(Array.Empty<AppOperation>());

        Assert.Empty(executor.Executed);
    }

    [Fact]
    public async Task The_batch_task_waits_for_every_op()
    {
        var executor = new FakeExecutor(async (op, ct) =>
        {
            await Task.Delay(10, ct);
            return ActionResult.Ok("installed");
        });
        await using var queue = new InstallQueue(executor);
        var ops = Enumerable.Range(0, 6).Select(i => Op("App" + i)).ToArray();

        await queue.EnqueueAsync(ops);

        Assert.All(ops, o => Assert.True(o.IsFinished));
    }

    [Fact]
    public async Task The_tile_tracks_its_op_and_releases_it_when_finished()
    {
        var executor = new FakeExecutor(Ok);
        await using var queue = new InstallQueue(executor);
        var op = Op("Tracked");
        op.Tile.AttachOperation(op);

        Assert.True(op.Tile.Busy);          // queued counts as busy
        Assert.True(op.Tile.ShowCancel);
        Assert.False(op.Tile.ShowInstall);

        await queue.EnqueueAsync(op);

        Assert.False(op.Tile.Busy);         // and the tile goes back to normal afterwards
        Assert.Null(op.Tile.CurrentOperation);
        Assert.True(op.Tile.ShowInstall);
    }
}

public sealed class AppOperationTests
{
    private static AppOperation Op(DeployOperation operation)
    {
        var package = new PackageSearchResult("X.Y", "X", "1.0", "winget", null, "");
        return new AppOperation(new AppTileViewModel(package, new StubTileHost()), operation);
    }

    [Theory]
    [InlineData(DeployOperation.Install, "Install")]
    [InlineData(DeployOperation.Upgrade, "Update")]
    [InlineData(DeployOperation.Uninstall, "Uninstall")]
    public void Verb_reads_naturally_in_a_log_line(DeployOperation operation, string expected) =>
        Assert.Equal(expected, Op(operation).Verb);

    [Theory]
    [InlineData(DeployOperation.Install, "Installing…")]
    [InlineData(DeployOperation.Upgrade, "Updating…")]
    [InlineData(DeployOperation.Uninstall, "Uninstalling…")]
    public void Running_status_names_the_operation(DeployOperation operation, string expected)
    {
        var op = Op(operation);
        op.Status = AppOperationStatus.Running;
        Assert.Equal(expected, op.StatusLabel);
    }

    [Fact]
    public void Only_terminal_states_count_as_finished()
    {
        var op = Op(DeployOperation.Install);

        Assert.True(op.IsActive);
        Assert.True(op.CanCancel);

        op.Status = AppOperationStatus.Running;
        Assert.True(op.IsActive);

        op.Status = AppOperationStatus.Done;
        Assert.True(op.IsFinished);
        Assert.False(op.CanCancel);
    }
}

/// <summary>The deploy spec a tile op turns into. The UI mode is the subtle bit: Interactive means a
/// window plus a UAC relaunch per app, which is right for one click and wrong for a batch.</summary>
public sealed class SpecForTests
{
    private static AppTileViewModel Tile(string source = "winget")
    {
        var package = new PackageSearchResult("OBSProject.OBSStudio", "OBS Studio", "30.0", source, null, "");
        return new AppTileViewModel(package, new StubTileHost());
    }

    [Fact]
    public void A_single_click_gets_the_interactive_deploy_window()
    {
        var spec = PackageOperationExecutor.SpecFor(Tile(), DeployOperation.Install);

        Assert.Equal(DeployUiMode.Interactive, spec.Mode);
    }

    [Fact]
    public void A_batch_op_runs_quiet_so_ten_apps_are_not_ten_prompts()
    {
        var spec = PackageOperationExecutor.SpecFor(Tile(), DeployOperation.Upgrade, quiet: true);

        Assert.Equal(DeployUiMode.NonInteractive, spec.Mode);
    }

    [Fact]
    public void Carries_the_winget_identity_and_asks_for_blocker_detection()
    {
        var spec = PackageOperationExecutor.SpecFor(Tile("msstore"), DeployOperation.Upgrade);

        Assert.Equal(InstallKind.Winget, spec.Kind);
        Assert.Equal(DeployOperation.Upgrade, spec.Operation);
        Assert.Equal("OBSProject.OBSStudio", spec.WingetId);
        Assert.Equal("msstore", spec.WingetSource);
        Assert.Equal("OBS Studio", spec.DisplayName);
        Assert.True(spec.AutoDetectBlockers);
    }
}
