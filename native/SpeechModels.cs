using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PhraseNow
{
    internal sealed class SpeechModel
    {
        private const string Origin = "https://huggingface.co/ggerganov/whisper.cpp/resolve/98aa99a0a9db05ae2342309f5096248665f7cba3/";
        internal static readonly SpeechModel Turbo = new SpeechModel("turbo", "High accuracy", "Large v3 Turbo", "ggml-large-v3-turbo-q5_0.bin", 574041195,
            "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2");
        internal static readonly SpeechModel Small = new SpeechModel("small", "Balanced", "Small.en", "ggml-small.en-q5_1.bin", 190098681,
            "bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30");
        internal static readonly SpeechModel Base = new SpeechModel("base", "Lightweight", "Base.en", "ggml-base.en-q5_1.bin", 59721011,
            "4baf70dd0d7c4247ba2b81fafd9c01005ac77c2f9ef064e00dcf195d0e2fdd2f");
        internal static readonly SpeechModel[] Options = { Turbo, Small, Base };
        public readonly string Id, Label, Name, FileName, Hash;
        public readonly long Bytes;
        private readonly object verification = new object();
        private string verifiedPath;
        private DateTime verifiedWriteTime;
        private bool verified;
        public string Url => Origin + FileName;

        private SpeechModel(string id, string label, string name, string file, long bytes, string hash)
        {
            Id = id; Label = label; Name = name; FileName = file; Bytes = bytes; Hash = hash;
        }

        public string Location(string root) => Path.Combine(root, "models", FileName);
        public bool Available(string root)
        {
            var info = new FileInfo(Location(root));
            if (!info.Exists || info.Length != Bytes) return false;
            // The UI asks on every status update. Recheck when the model changes.
            lock (verification)
            {
                if (info.FullName == verifiedPath && info.LastWriteTimeUtc == verifiedWriteTime)
                    return verified;
                try { verified = Assets.Verified(info.FullName, Hash); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                verifiedPath = info.FullName;
                verifiedWriteTime = info.LastWriteTimeUtc;
                return verified;
            }
        }
        public override string ToString() => $"{Label}  ·  {Name}  ·  {Bytes / 1e6:N0} MB";
        public static SpeechModel Resolve(string root, string selection = null)
        {
            string config = Path.Combine(root, "profile.txt");
            string id = File.Exists(config) ? File.ReadAllText(config).Trim() : selection;
            var preferred = Options.FirstOrDefault(m => m.Id == id && m.Available(root));
            if (preferred != null) return preferred;
            if (id != selection)
            {
                preferred = Options.FirstOrDefault(m => m.Id == selection && m.Available(root));
                if (preferred != null) return preferred;
            }
            // Small.en balances recognition quality with a smaller model and faster CPU fallback.
            if (Small.Available(root)) return Small;
            if (Base.Available(root)) return Base;
            return Turbo;
        }
        public void SaveInstalledChoice(string root)
        {
            string config = Path.Combine(root, "profile.txt");
            if (!File.Exists(config)) return;
            File.WriteAllText(config + ".tmp", Id);
            File.Replace(config + ".tmp", config, null);
        }
    }

    internal static class Assets
    {
        internal const string VadHash = "2aa269b785eeb53a82983a20501ddf7c1d9c48e33ab63a41391ac6c9f7fb6987";
        private static readonly HttpClient Web = new HttpClient { Timeout = TimeSpan.FromSeconds(50) };

        internal static string Digest(Stream input)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        internal static bool Verified(string file, string hash)
        {
            if (!File.Exists(file)) return false;
            using (var stream = File.OpenRead(file))
                return string.Equals(Digest(stream), hash, StringComparison.OrdinalIgnoreCase);
        }

        // Cache incomplete downloads on the same volume. Never run or rename an unverified asset.
        public static async Task FetchAsync(string url, string file, string hash, long expected,
            Action<long,long> progress, CancellationToken token)
        {
            if (new Uri(url).Scheme != "https") throw new InvalidDataException("A secure download address is required.");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            if (Verified(file, hash)) { progress?.Invoke(expected, expected); return; }
            string partial = file + ".part";
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                    if (offset == 0 || offset != expected || !Verified(partial, hash))
                    {
                        if (offset >= expected && expected > 0) offset = 0;
                        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset,null);
                            using (var response = await Web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                            {
                                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                                {
                                    File.Delete(partial);
                                    throw new IOException("The interrupted download needs to restart.");
                                }
                                response.EnsureSuccessStatusCode();
                                if (response.RequestMessage.RequestUri.Scheme != "https") throw new InvalidDataException("Insecure redirect.");
                                if (response.StatusCode != HttpStatusCode.PartialContent) offset = 0;
                                else if (response.Content.Headers.ContentRange?.From != offset) throw new IOException("Unexpected download offset.");
                                long total = expected > 0 ? expected : (response.Content.Headers.ContentLength ?? 0) + offset;
                                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (var output = new FileStream(partial, offset > 0 ? FileMode.Append : FileMode.Create,
                                    FileAccess.Write, FileShare.None, 131072, true))
                                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                                using (timeout.Token.Register(input.Dispose))
                                {
                                    var buffer = new byte[131072];
                                    while (true)
                                    {
                                        timeout.CancelAfter(TimeSpan.FromSeconds(45));
                                        int read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false);
                                        if (read == 0) break;
                                        if (output.Position + read > (expected > 0 ? expected : 2000000000L))
                                            throw new InvalidDataException("Unexpected download size.");
                                        await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                                        progress?.Invoke(output.Position, total);
                                    }
                                }
                            }
                        }
                    }
                    if (expected > 0 && new FileInfo(partial).Length < expected) throw new IOException("Download interrupted.");
                    if (!Verified(partial, hash))
                    {
                        File.Delete(partial);
                        throw new InvalidDataException("Download verification failed. Please retry.");
                    }
                    token.ThrowIfCancellationRequested();
                    if (File.Exists(file)) File.Replace(partial, file, null);
                    else File.Move(partial,file);
                    return;
                }
                catch (Exception ex) when (attempt < 2 && (ex is IOException || ex is HttpRequestException ||
                                                         ex is OperationCanceledException || ex is ObjectDisposedException))
                {
                    await Task.Delay(1000 * (attempt + 1), token).ConfigureAwait(false);
                }
            }
        }
    }
}
