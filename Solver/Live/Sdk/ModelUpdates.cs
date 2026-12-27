// Adapted for .NET 10 from CraftZero e9d3174. See LICENSE.
using System;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CraftZero;

internal sealed record ModelFile(string Path, string Name, int? Version, bool Bundled)
{
    public string Label => Version is int version ? $"{Name} · v{version}" : Name;
}

internal enum ModelOperation { Inspect, Check, Download, Automatic }

/// Anonymous, signed model downloads for the local CraftZero engine.
/// Run outside the UI thread. Only open a new Inference between crafts.
internal sealed partial class ModelUpdates
{
    private static readonly string[] Sources = {
        "https://huggingface.co/Loskh/CraftZero/resolve/main/",
        "https://hf-mirror.com/Loskh/CraftZero/resolve/main/"
    };
    private const int MaxSize = 64 * 1024 * 1024;
    private const string PublicModulus = "oEsTGqiuBCM2x8m6VenOA3v8GF5BX/GMwYPL/NDG2YXXWqY1vFCXmh6GWXSHQQ21SiJQcnY89So4r5IgJ71Es47MhyxSPMDn3/ps9JHYu+ppK23vSqr6dBbhEcWL6M5AHlZcSq8lK0KhX69HhE5X/PG3+fuRkDYOLiQF/bH9+10U13NiBApKCSRWHDTeRHtqIQ5jG3V0PSQXWKKEr2sPZM1F7uyg9ytNG1ejMOy4pnstX/5cMIWK4wtagjGghT44Ym3+cAVOAD/5o0l/pmrYQkev7DxydbtpxryM4kfnttFmVfp5GKy1GEVbW36w1X0bMe0FdXVqBg+niJC23uB4G2gZ7pus4OzeCiUlj0eujF5Th3AR70uwRCKLYFYrgILooHmOedqXHklvE/Mk0Hme6gGbivJheMvxx1GtRyzF6t0sWisanKRgetJTGzV0c1O8iC3vk6/gmzc4SmaviiOScfSyOtHo9SBENit0JN3zsefvYCrTbjmjKNf6qEdjZbhd";
    private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = MaxSize
    };
    private readonly HttpClient http;
    private readonly string directory;
    private readonly string manifestPath;
    private readonly string bundled;

    public ModelUpdates(string bundledPath)
        : this(bundledPath, Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "CraftZero", "models"), Client) { }

    internal ModelUpdates(string bundledPath, string directory, HttpClient http)
    {
        bundled = bundledPath;
        this.directory = directory;
        this.http = http;
        manifestPath = Path.Combine(directory, "manifest.json");
    }

    [DataContract]
    private sealed partial class Release
    {
        [DataMember(IsRequired = true)] public int version { get; set; }
        [DataMember(IsRequired = true)] public string filename { get; set; } = "";
        [DataMember(IsRequired = true)] public int size { get; set; }
        [DataMember(IsRequired = true)] public string sha256 { get; set; } = "";
        [DataMember(IsRequired = true)] public string schema { get; set; } = "";
        [DataMember(IsRequired = true)] public string encoder { get; set; } = "";
        [DataMember(IsRequired = true)] public int input_dim { get; set; }
        [DataMember(IsRequired = true)] public int num_actions { get; set; }
        [DataMember(IsRequired = true)] public string rules_version { get; set; } = "";
        [DataMember(IsRequired = true)] public int min_abi_version { get; set; }
        [DataMember(IsRequired = true)] public string signature { get; set; } = "";

        [GeneratedRegex(@"\A[a-zA-Z0-9_-]{1,96}\.safetensors\z", RegexOptions.CultureInvariant, 100)]
        private static partial Regex FilenamePattern();

        [GeneratedRegex(@"\A[a-f0-9]{64}\z", RegexOptions.CultureInvariant, 100)]
        private static partial Regex DigestPattern();

        public static Release Verify(byte[] bytes)
        {
            if (bytes.Length > 8192) throw new InvalidDataException("Oversized manifest.");
            using var stream = new MemoryStream(bytes);
            var r = new DataContractJsonSerializer(typeof(Release)).ReadObject(stream) as Release;
            if (r == null || r.version < 44 || r.size < 1 || r.size > MaxSize ||
                r.schema != "cz-v4.1" || r.encoder != "C" || r.input_dim != 131 ||
                r.num_actions != 38 || r.rules_version != "7.x-20261226.1" || r.min_abi_version != 1 ||
                !FilenamePattern().IsMatch(r.filename ?? "") ||
                !DigestPattern().IsMatch(r.sha256 ?? ""))
                throw new InvalidDataException("Incompatible CraftZero release.");

            // Canonical ASCII fields in sign_model.py order, each including a final LF.
            var message = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"CraftZero model v1\n{r.version}\n{r.filename}\n{r.size}\n{r.sha256}\n{r.schema}\n{r.encoder}\n{r.input_dim}\n{r.num_actions}\n{r.rules_version}\n{r.min_abi_version}\n");
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters {
                Modulus = Convert.FromBase64String(PublicModulus), Exponent = new byte[] { 1, 0, 1 }
            });
            if (!rsa.VerifyData(Encoding.ASCII.GetBytes(message), Convert.FromBase64String(r.signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("Invalid CraftZero release signature.");
            return r;
        }

        public bool Matches(Stream stream)
        {
            if (stream.Length != size) return false;
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase);
        }
    }

    private Release? CachedRelease()
    {
        try
        {
            if (File.Exists(manifestPath) && new FileInfo(manifestPath).Length <= 8192)
                return Release.Verify(File.ReadAllBytes(manifestPath));
        }
        catch (Exception) { /* Invalid or unreadable cache. Keep the bundled fallback. */ }
        return null;
    }

    private string WeightPath(Release r) => Path.Combine(directory, r.sha256 + ".safetensors");

    private string? FindVerified(Release r)
    {
        foreach (var path in new[] { WeightPath(r), bundled })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var file = File.OpenRead(path);
                if (r.Matches(file)) return path;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    public string DirectoryPath => directory;
    public string BundledPath => bundled;

    // Called only on a worker. Verifying a cached model reads the entire file.
    public ModelFile? LocalModel()
    {
        var cached = CachedRelease();
        if (cached != null && FindVerified(cached) is { } path)
            return new(path, cached.filename, cached.version, path == bundled);
        return File.Exists(bundled) ? new(bundled, Path.GetFileName(bundled), null, true) : null;
    }

    // Each file is replaced on its own volume. Publish manifest last so a failed
    // download or interrupted write leaves the last known good release selectable.
    private static void Publish(string path, byte[] data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    private async Task<(T Value, byte[] Bytes)> Download<T>(string file, int? size,
        Func<byte[], T> verify, Action<string, float?> report, CancellationToken token)
    {
        Exception? failure = null;
        foreach (var source in Sources)
        {
            token.ThrowIfCancellationRequested();
            var host = new Uri(source).Host;
            try
            {
                report(size == null ? $"正在检查更新 · {host}" : $"正在下载模型 · {host}", null);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(size == null ? 8 : 45));
                using var response = await http.GetAsync(source + file, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > (size ?? 8192))
                    throw new InvalidDataException("文件超过预期大小");
                using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                byte[] bytes;
                if (size is int length)
                {
                    bytes = new byte[length];
                    var offset = 0;
                    while (offset < length)
                    {
                        var count = Math.Min(128 * 1024, length - offset);
                        await input.ReadExactlyAsync(bytes.AsMemory(offset, count), timeout.Token).ConfigureAwait(false);
                        offset += count;
                        report($"正在下载模型 · {host}", (float)offset / length);
                    }
                    if (await input.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false) != 0)
                        throw new InvalidDataException("模型大小与清单不一致");
                }
                else
                {
                    var buffer = new byte[8193];
                    var count = await input.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token).ConfigureAwait(false);
                    bytes = buffer[..count];
                }
                return (verify(bytes), bytes);
            }
            catch (Exception e) when (!token.IsCancellationRequested &&
                e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
                    or SerializationException or FormatException or CryptographicException or ArgumentException)
            {
                failure = e;
            }
        }
        throw new IOException($"主站和镜像均失败，无法获取 {file}。", failure);
    }

    // Checking only reads the signed manifest. Manual downloads bypass the automatic 12h cache.
    public async Task<string> RunAsync(ModelOperation operation, Action<string, float?> report, CancellationToken token)
    {
        var previous = CachedRelease();
        if (operation == ModelOperation.Automatic && previous != null &&
            File.GetLastWriteTimeUtc(manifestPath) > DateTime.UtcNow.AddHours(-12) && FindVerified(previous) != null)
            return "本地模型已验证，12 小时内已检查更新。";

        var (release, manifest) = await Download("manifest.json", null, Release.Verify, report, token).ConfigureAwait(false);
        var label = $"{release.filename} · v{release.version} · {release.size / 1048576f:F1} MiB";
        if (operation == ModelOperation.Check)
        {
            CheckVersion(previous, release);
            return FindVerified(release) == null ? $"可下载 {label}" : $"已是最新版本 · {label}";
        }

        Directory.CreateDirectory(directory);
        using var updateLock = new FileStream(Path.Combine(directory, "update.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        // Another process may have installed a newer version during the request.
        CheckVersion(CachedRelease(), release);
        if (operation == ModelOperation.Download || FindVerified(release) == null)
        {
            var download = await Download(release.filename, release.size, bytes =>
            {
                using var stream = new MemoryStream(bytes);
                if (!release.Matches(stream)) throw new InvalidDataException("模型校验失败");
                return true;
            }, report, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Publish(WeightPath(release), download.Bytes);
        }
        Publish(manifestPath, manifest);
        return $"模型已就绪 · {label}";
    }

    private static void CheckVersion(Release? previous, Release release)
    {
        if (previous != null && (release.version < previous.version ||
            (release.version == previous.version && release.sha256 != previous.sha256)))
            throw new InvalidDataException("签名清单版本回退或同版本权重冲突。");
    }
}
