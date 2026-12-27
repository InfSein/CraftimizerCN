using CraftZero;
using System.Net;
using CraftimizerCN.Solver.Live;

namespace CraftimizerCN.Test.Solver;

public sealed partial class CraftZeroTests
{
    private sealed class Hub : HttpMessageHandler
    {
        public readonly List<Uri> Requests = [];
        public byte[] Weights { get; set; } = [];
        public bool InvalidManifest { get; set; }
        public TaskCompletionSource? Gate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Assert.AreEqual("https", uri.Scheme);
            Assert.IsNull(request.Headers.Authorization);
            Requests.Add(uri);
            if (Gate != null) await Gate.Task.WaitAsync(token).ConfigureAwait(false);
            if (uri.Host == "huggingface.co") return new(HttpStatusCode.ServiceUnavailable);
            Assert.AreEqual("hf-mirror.com", uri.Host);
            var data = Weights;
            if (uri.AbsolutePath.EndsWith("/manifest.json", StringComparison.Ordinal))
            {
                using var input = typeof(Hub).Assembly.GetManifestResourceStream("CraftZero-v44.json")!;
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                data = buffer.ToArray();
                if (InvalidManifest) data[0] = 0;
            }
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        }
    }

    [TestMethod]
    public async Task Check_OnlyRetrievesManifestAndSharesInFlightWork()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var hub = new Hub { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            using var client = new HttpClient(hub);
            using var models = new CraftZeroModels(new ModelUpdates(Path.Combine(dir.FullName, "missing"), dir.FullName, client));
            await models.InspectAsync();
            Assert.IsEmpty(hub.Requests);
            var check = models.CheckAsync();
            Assert.IsTrue(models.Status.Busy);
            Assert.AreSame(check, models.CheckAsync());
            hub.Gate.SetResult();
            await check;
            Assert.IsFalse(models.Status.Busy);
            Assert.IsFalse(models.Status.Failed, models.Status.Message);
            StringAssert.Contains(models.Status.Message, "v44", StringComparison.Ordinal);
            Assert.AreEqual(2, hub.Requests.Count);
            Assert.IsTrue(hub.Requests.TrueForAll(u => u.AbsolutePath.EndsWith("/manifest.json", StringComparison.Ordinal)));
            Assert.IsEmpty(dir.GetFiles());
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task Download_ErrorLeavesBundledModelUsable()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var bundled = Path.Combine(dir.FullName, "bundled.safetensors");
            File.WriteAllText(bundled, "bundled");
            using var hub = new Hub { InvalidManifest = true };
            using var client = new HttpClient(hub);
            using var models = new CraftZeroModels(new ModelUpdates(bundled, dir.FullName, client));
            await models.DownloadAsync();
            Assert.IsTrue(models.Status.Failed);
            Assert.IsTrue(models.Status.Bundled);
            Assert.AreEqual("bundled.safetensors", models.Status.Local);
            Assert.AreEqual("bundled", File.ReadAllText(bundled));
            Assert.IsFalse(File.Exists(Path.Combine(dir.FullName, "manifest.json")));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task Download_VerifiesRealWeightsAndPreservesCacheAfterCorruption()
    {
        var file = Environment.GetEnvironmentVariable("CRAFTZERO_TEST_WEIGHTS");
        if (file == null) Assert.Inconclusive("Set CRAFTZERO_TEST_WEIGHTS to the v44 model file.");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var hub = new Hub { Weights = File.ReadAllBytes(file) };
            using var client = new HttpClient(hub);
            var updates = new ModelUpdates(Path.Combine(dir.FullName, "missing"), dir.FullName, client);
            using var models = new CraftZeroModels(updates);
            await models.DownloadAsync();
            Assert.IsFalse(models.Status.Failed, models.Status.Message);
            var installed = updates.LocalModel()!;
            Assert.AreEqual(44, installed.Version);
            Assert.IsFalse(installed.Bundled);
            Assert.AreEqual(4, hub.Requests.Count);
            await models.CheckAsync();
            StringAssert.Contains(models.Status.Message, "已是最新版本", StringComparison.Ordinal);
            hub.Weights[0] ^= 1;
            await models.DownloadAsync();
            Assert.IsTrue(models.Status.Failed);
            Assert.AreEqual(installed, updates.LocalModel());
            Assert.IsEmpty(dir.GetFiles("*.tmp"));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task LocalEngine_ActivatesDownloadedWeightsOnlyOnNextCraft()
    {
        var file = Environment.GetEnvironmentVariable("CRAFTZERO_TEST_WEIGHTS");
        if (file == null || Environment.GetEnvironmentVariable("CRAFTZERO_NATIVE_TEST") != "1")
            Assert.Inconclusive("Set CRAFTZERO_TEST_WEIGHTS and CRAFTZERO_NATIVE_TEST for the native integration test.");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var bundled = Path.Combine(dir.FullName, "bundled.safetensors");
            File.Copy(file, bundled);
            using var hub = new Hub { Weights = File.ReadAllBytes(file), Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            using var client = new HttpClient(hub);
            using var solver = new CraftZeroSolver(null, new ModelUpdates(bundled, dir.FullName, client));
            var download = solver.Models.DownloadAsync();
            var frame = Board();
            await solver.Solve(frame).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual("bundled.safetensors", solver.LoadedModel);
            hub.Gate.SetResult();
            await download;
            Assert.IsFalse(solver.Models.Status.Failed, solver.Models.Status.Message);
            Assert.IsFalse(solver.Models.Status.Bundled);
            await solver.Solve(frame);
            Assert.AreEqual("bundled.safetensors", solver.LoadedModel);
            await solver.Solve(frame with { CraftId = "next" });
            await solver.Models.InspectAsync();
            Assert.AreEqual("exit44_soup.safetensors · v44", solver.LoadedModel);
            Assert.HasCount(4, hub.Requests);
        }
        finally { dir.Delete(true); }
    }
}
