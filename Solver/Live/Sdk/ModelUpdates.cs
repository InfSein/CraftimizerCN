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

    /// Never requires network access. The plugin-supplied file is the offline baseline.
    public string LocalPath()
    {
        var cached = CachedRelease();
        return cached == null ? bundled : FindVerified(cached) ?? bundled;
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

    private async Task<(T Value, byte[] Bytes)> Download<T>(string file, Func<byte[], T> verify)
    {
        Exception? failure = null;
        foreach (var source in Sources)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(file == "manifest.json" ? 8 : 45));
                using var response = await http.GetAsync(source + file, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                return (verify(bytes), bytes);
            }
            catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException ||
                e is IOException || e is InvalidDataException || e is SerializationException ||
                e is FormatException || e is CryptographicException || e is ArgumentException)
            {
                failure = e;
            }
        }
        throw new IOException("Both CraftZero download sources failed for " + file, failure);
    }

    /// Checks at most twice daily after success. Throws on failure, retaining the old cache.
    public async Task<string> UpdateAsync(bool force = false)
    {
        Directory.CreateDirectory(directory);
        using var updateLock = new FileStream(Path.Combine(directory, "update.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var previous = CachedRelease();
        var local = previous == null ? null : FindVerified(previous);
        if (!force && local != null && File.GetLastWriteTimeUtc(manifestPath) > DateTime.UtcNow.AddHours(-12))
            return local;

        var (release, manifest) = await Download("manifest.json", Release.Verify).ConfigureAwait(false);
        if (previous != null && (release.version < previous.version ||
            (release.version == previous.version && release.sha256 != previous.sha256)))
            throw new InvalidDataException("Rejected stale or conflicting CraftZero release.");

        var path = FindVerified(release);
        if (path == null)
        {
            var download = await Download(release.filename, bytes =>
            {
                using var stream = new MemoryStream(bytes);
                if (!release.Matches(stream)) throw new InvalidDataException("Incorrect weight hash or size.");
                return true;
            }).ConfigureAwait(false);
            path = WeightPath(release);
            Publish(path, download.Bytes);
        }
        Publish(manifestPath, manifest);
        return path;
    }
}
