using CraftZero;

namespace CraftimizerCN.Solver.Live;

// The UI owns the newest task. Only the serial worker touches native resources.
public sealed class CraftZeroSolver : IDisposable
{
    private Task tail = Task.CompletedTask;
    private CancellationTokenSource? pending;
    private Inference? engine;
    private string? currentCraft;
    private readonly string directory;
    private volatile ModelFile? loaded;
    public CraftZeroModels Models { get; }
    public string? LoadedModel => loaded?.Label;
    private bool disposed;

    public CraftZeroSolver(string? pluginDirectory = null) : this(pluginDirectory, null) { }

    internal CraftZeroSolver(string? pluginDirectory, ModelUpdates? updates)
    {
        directory = pluginDirectory ?? Path.GetDirectoryName(typeof(CraftZeroSolver).Assembly.Location)!;
        Models = new(updates ?? new ModelUpdates(Path.Combine(directory, "exit44_soup.safetensors")));
    }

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
        if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(directory, "craftzero_inference.dll")))
            throw new FileNotFoundException("请将 craftzero_inference.dll 放入插件目录并重新加载插件。");
        var model = await Models.ForCraftAsync(loaded).ConfigureAwait(false);
        if (loaded?.Path == model.Path)
        {
            loaded = model;
            return;
        }

        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CraftZero", "cache", "solver");
        Inference next;
        try { next = new(directory, model.Path, cache); }
        catch (InvalidOperationException) when (engine != null) { return; }
        catch (InvalidOperationException) when (!model.Bundled && File.Exists(Models.BundledPath))
        {
            model = new(Models.BundledPath, Path.GetFileName(Models.BundledPath), null, true);
            next = new(directory, model.Path, cache);
        }
        engine?.Dispose();
        engine = next;
        loaded = model;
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
        Models.Dispose();
        _ = tail.ContinueWith(_ => engine?.Dispose(), TaskScheduler.Default);
    }
}
