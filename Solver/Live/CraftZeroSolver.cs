using CraftZero;

namespace CraftimizerCN.Solver.Live;

// The UI owns the newest task. Only the serial worker touches native resources.
public sealed class CraftZeroSolver(string? pluginDirectory = null) : IDisposable
{
    private Task tail = Task.CompletedTask;
    private CancellationTokenSource? pending;
    private Inference? engine;
    private string? currentCraft;
    private string? loaded;
    private Task? update;
    private bool disposed;

    public Task<CraftZeroAdvice> Solve(CraftZeroFrame frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Cancel();
        pending = new();
        var token = pending.Token;
        var job = tail.ContinueWith(async _ =>
        {
            token.ThrowIfCancellationRequested();
            if (engine == null || currentCraft != frame.CraftId)
            {
                await Prepare().ConfigureAwait(false);
                currentCraft = frame.CraftId;
            }

            token.ThrowIfCancellationRequested();
            var result = engine!.AdviseJson(CraftimizerAdapter.CreateRequest(frame));
            token.ThrowIfCancellationRequested();
            return CraftZeroAdvice.Parse(result);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        // Observe faults even when the helper discarded a stale result.
        tail = job.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
        return job;
    }

    private async Task Prepare()
    {
        var dir = pluginDirectory ?? Path.GetDirectoryName(typeof(CraftZeroSolver).Assembly.Location)!;
        if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(dir, "craftzero_inference.dll")))
            throw new FileNotFoundException("请将 craftzero_inference.dll 放入插件目录并重新加载插件。");
        var bundled = Path.Combine(dir, "exit44_soup.safetensors");
        var models = new ModelUpdates(bundled);
        var path = models.LocalPath();
        if (!File.Exists(path) && engine == null)
            path = await models.UpdateAsync().ConfigureAwait(false);
        if (loaded != path && File.Exists(path))
        {
            Inference next;
            var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CraftZero", "cache", "solver");
            try { next = new(dir, path, cache); }
            catch (InvalidOperationException) when (engine != null) { return; }
            catch (InvalidOperationException) when (path != bundled && File.Exists(bundled))
            {
                path = bundled;
                next = new(dir, path, cache);
            }
            engine?.Dispose();
            engine = next;
            loaded = path;
        }
        if (update == null || update.IsCompleted)
            update = CheckUpdate(models);
    }

    private static async Task CheckUpdate(ModelUpdates models)
    {
        try { await models.UpdateAsync().ConfigureAwait(false); }
        catch (Exception) { } // Keep playing offline with the last verified weights.
    }

    public void Cancel()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Cancel();
        _ = tail.ContinueWith(_ => engine?.Dispose(), TaskScheduler.Default);
    }
}
