using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Winstall.Models;

namespace Atlas;

/// <summary>Performs the actual package-manager work for a queued op. Split out of
/// <see cref="InstallQueue"/> so the queue's concurrency behaviour can be tested without winget,
/// choco or a network.</summary>
public interface IAppOperationExecutor
{
    /// <summary>Stage 1, run in parallel: validate the op and gather anything needed to run it
    /// (resolve the package source, warn about processes holding the app's files). Throwing here
    /// fails the op before it reaches the serialized install stage.</summary>
    Task PrepareAsync(AppOperation op, CancellationToken ct);

    /// <summary>Stage 2, run one at a time: actually install / update / uninstall.</summary>
    Task<ActionResult> ExecuteAsync(AppOperation op, CancellationToken ct);
}

/// <summary>A two-stage install pipeline, modelled on how PatchMyPC Home Updater sequences work:
/// several ops are prepared in parallel, but only ever **one installs at a time** - concurrent
/// installers fight over the MSI mutex, the same files and the same registry keys.
///
/// Replaces Atlas's original one-global-Busy-flag model, where a single install locked the whole
/// window and a batch could not be cancelled. Each op carries its own cancellation, a per-app
/// failure never aborts the batch, and a caller can await either one op or a whole batch.
///
/// UI-thread safety: every mutation of an observable <see cref="AppOperation"/> is routed through
/// the <c>marshal</c> callback supplied to the constructor (<c>Dispatcher.UIThread.Post</c> in the
/// app, inline in tests).</summary>
public sealed class InstallQueue : IAsyncDisposable
{
    private readonly IAppOperationExecutor _executor;
    private readonly Action<string>? _log;
    private readonly Action<Action> _marshal;
    private readonly CancellationTokenSource _shutdown = new();

    private readonly Channel<AppOperation> _prepareQueue = Channel.CreateUnbounded<AppOperation>();
    private readonly Channel<AppOperation> _installQueue = Channel.CreateUnbounded<AppOperation>();

    private readonly List<Task> _workers = new();

    /// <param name="executor">Does the real work for each op.</param>
    /// <param name="log">Receives one line per interesting step. Called from worker threads.</param>
    /// <param name="marshal">Runs an action where observable state may safely be mutated.
    /// Defaults to running it inline, which is what tests want.</param>
    /// <param name="prepareWorkers">How many ops may be prepared concurrently. The install stage is
    /// always single-threaded regardless.</param>
    public InstallQueue(
        IAppOperationExecutor executor,
        Action<string>? log = null,
        Action<Action>? marshal = null,
        int? prepareWorkers = null)
    {
        _executor = executor;
        _log = log;
        _marshal = marshal ?? (a => a());

        var workers = prepareWorkers ?? Math.Clamp(Environment.ProcessorCount, 2, 4);
        for (var i = 0; i < workers; i++)
            _workers.Add(Task.Run(() => PrepareWorkerAsync(_shutdown.Token)));
        _workers.Add(Task.Run(() => InstallWorkerAsync(_shutdown.Token)));
    }

    /// <summary>Queue one or more ops. The returned task completes when every op passed in has
    /// reached a terminal state; it does not throw, even if some of them failed.</summary>
    public Task EnqueueAsync(params AppOperation[] ops) => EnqueueAsync((IEnumerable<AppOperation>)ops);

    public Task EnqueueAsync(IEnumerable<AppOperation> ops)
    {
        var batch = ops.ToList();
        if (batch.Count == 0) return Task.CompletedTask;

        foreach (var op in batch)
        {
            Set(op, AppOperationStatus.Queued);
            // If the channel refuses the write the queue is shutting down; fail the op rather than
            // leave a caller awaiting a completion that can never arrive.
            if (!_prepareQueue.Writer.TryWrite(op))
                Finish(op, AppOperationStatus.Failed, "The queue is shutting down.");
        }

        return Task.WhenAll(batch.Select(o => o.Completion));
    }

    /// <summary>Cancel every op that hasn't finished yet. Ops already queued still drain, but each
    /// sees its token cancelled and ends as <see cref="AppOperationStatus.Cancelled"/>.</summary>
    public void CancelAll(IEnumerable<AppOperation> ops)
    {
        foreach (var op in ops.Where(o => o.IsActive)) op.Cancel();
    }

    private async Task PrepareWorkerAsync(CancellationToken shutdown)
    {
        await foreach (var op in _prepareQueue.Reader.ReadAllAsync(shutdown).ConfigureAwait(false))
        {
            if (op.Cancellation.IsCancellationRequested)
            {
                Finish(op, AppOperationStatus.Cancelled, $"{op.Tile.Name}: cancelled before it started.");
                continue;
            }

            Set(op, AppOperationStatus.Preparing);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(op.Cancellation.Token, shutdown);
                await _executor.PrepareAsync(op, linked.Token).ConfigureAwait(false);

                if (!_installQueue.Writer.TryWrite(op))
                    Finish(op, AppOperationStatus.Failed, "The queue is shutting down.");
            }
            catch (OperationCanceledException)
            {
                Finish(op, AppOperationStatus.Cancelled, $"{op.Tile.Name}: cancelled.");
            }
            catch (Exception ex)
            {
                Log($"{op.Tile.Name}: {ex.Message}");
                Finish(op, AppOperationStatus.Failed, ex.Message);
            }
        }
    }

    /// <summary>The single install worker. Everything here is strictly serialized.</summary>
    private async Task InstallWorkerAsync(CancellationToken shutdown)
    {
        await foreach (var op in _installQueue.Reader.ReadAllAsync(shutdown).ConfigureAwait(false))
        {
            if (op.Cancellation.IsCancellationRequested)
            {
                Finish(op, AppOperationStatus.Cancelled, $"{op.Tile.Name}: cancelled before it started.");
                continue;
            }

            Set(op, AppOperationStatus.Running);
            Log($"{op.Verb} {op.Tile.Name}…");
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(op.Cancellation.Token, shutdown);
                var result = await _executor.ExecuteAsync(op, linked.Token).ConfigureAwait(false);

                Log($"{op.Tile.Name}: {result.Message}");
                Finish(op,
                    result.Skipped ? AppOperationStatus.Skipped
                        : result.Success ? AppOperationStatus.Done
                        : AppOperationStatus.Failed,
                    result.Message);
            }
            catch (OperationCanceledException)
            {
                Finish(op, AppOperationStatus.Cancelled, $"{op.Tile.Name}: cancelled.");
            }
            catch (Exception ex)
            {
                // One app's installer blowing up must never stop the queue.
                Log($"{op.Tile.Name}: {ex.Message}");
                Finish(op, AppOperationStatus.Failed, ex.Message);
            }
        }
    }

    private void Set(AppOperation op, AppOperationStatus status) =>
        _marshal(() => op.Status = status);

    private void Finish(AppOperation op, AppOperationStatus status, string message)
    {
        _marshal(() =>
        {
            op.Message = message;
            op.Status = status;
        });
        op.MarkFinished();
    }

    private void Log(string line) => _log?.Invoke(line);

    public async ValueTask DisposeAsync()
    {
        _prepareQueue.Writer.TryComplete();
        _installQueue.Writer.TryComplete();
        _shutdown.Cancel();
        try { await Task.WhenAll(_workers).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* expected on shutdown */ }
        _shutdown.Dispose();
    }
}
