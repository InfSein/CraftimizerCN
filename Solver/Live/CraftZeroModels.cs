using CraftZero;

namespace CraftimizerCN.Solver.Live;

public sealed record ModelStatus(string? Local, string Message, bool Busy = false, float? Progress = null,
    bool Failed = false, bool Bundled = false);

// Shared by the settings panel and solver. Disk I/O, hashing and downloads stay off the UI thread.
public sealed class CraftZeroModels : IDisposable
{
    private readonly ModelUpdates updates;
    private readonly Lock gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private Task? running;
    private ModelOperation operation;
    private volatile ModelStatus status = new(null, "");
    private bool disposed;

    internal CraftZeroModels(ModelUpdates updates) => this.updates = updates;

    internal string BundledPath => updates.BundledPath;
    public string DirectoryPath => updates.DirectoryPath;
    public ModelStatus Status => status;

    public Task InspectAsync() => Start(ModelOperation.Inspect);
    public Task CheckAsync() => Start(ModelOperation.Check);
    public Task DownloadAsync() => Start(ModelOperation.Download);

    private Task Start(ModelOperation mode)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running is { IsCompleted: false }) return running;
            if (mode == ModelOperation.Inspect && running != null) return running;
            operation = mode;
            status = status with { Busy = true, Failed = false, Message = "正在读取本地模型…", Progress = null };
            var token = lifetime.Token;
            running = Task.Run(() => Run(mode, token), token);
            return running;
        }
    }

    private async Task Run(ModelOperation mode, CancellationToken token)
    {
        void Report(string message, float? progress) => status = status with { Message = message, Progress = progress };
        try
        {
            var local = updates.LocalModel();
            status = status with { Local = local?.Label, Bundled = local?.Bundled == true };
            var message = mode == ModelOperation.Inspect ? "" :
                await updates.RunAsync(mode, Report, token).ConfigureAwait(false);
            if (mode is ModelOperation.Download or ModelOperation.Automatic)
                local = updates.LocalModel();
            status = new(local?.Label, message, Bundled: local?.Bundled == true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            status = status with { Busy = false, Failed = true, Progress = null, Message = e.Message };
        }
    }

    internal async Task<ModelFile> ForCraftAsync(ModelFile? loaded)
    {
        // Never wait for the network when there is already a usable local model.
        if ((updates.LocalModel() ?? loaded) is { } local)
        {
            _ = Start(ModelOperation.Automatic);
            return local;
        }

        Task work;
        ModelOperation mode;
        lock (gate)
        {
            work = Start(ModelOperation.Automatic);
            mode = operation;
        }
        await work.ConfigureAwait(false);
        if (mode is ModelOperation.Inspect or ModelOperation.Check)
            await Start(ModelOperation.Automatic).ConfigureAwait(false);
        return updates.LocalModel() ?? throw new IOException($"未找到可用模型。{status.Message}");
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            if (running == null) lifetime.Dispose();
            else _ = running.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        }
    }
}
