using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PhraseNow
{
    // Keep one model hot in a separate process so a GPU failure can be retried on CPU.
    internal sealed class LocalEngine : IDisposable
    {
        public static readonly string Home = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".local");
        private readonly string root;
        private string vad => Path.Combine(root, "models", "ggml-silero-v6.2.0.bin");
        public SpeechModel Model { get; set; }
        private string model => Model.Location(root);
        private readonly object lifetime = new object();
        private readonly HttpClient client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        private Process worker;
        private Uri endpoint;
        private bool disposed;
        private readonly IntPtr job = CreateJobObject(IntPtr.Zero, null);

        public string Backend { get; private set; }
        public string Device { get; private set; }
        public string GpuError { get; private set; }
        public bool Running => worker != null && !worker.HasExited;

        public LocalEngine() : this(Home) {}
        public LocalEngine(string directory, string selection = null)
        {
            root = directory;
            Model = SpeechModel.Resolve(root, selection);
            // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE prevents orphaned workers after an abrupt exit.
            var limits = new JobLimits { Flags = 0x2000 };
            if (job != IntPtr.Zero) SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits));
        }

        public async Task StartAsync(bool cpuOnly = false, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!Model.Available(root) || !Assets.Verified(vad, Assets.VadHash))
                throw new InvalidDataException("Speech files are missing or damaged. Run PhraseNow Setup to repair the installation.");

            token.ThrowIfCancellationRequested();
            StopWorker();
            if (!cpuOnly && !File.Exists(Path.Combine(root,"cpu-only")) && File.Exists(Path.Combine(root, "cuda", "whisper-server.exe")))
            {
                GpuError = null;
                try
                {
                    await LaunchAsync(true, token).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (!disposed)
                {
                    StopWorker();
                    token.ThrowIfCancellationRequested();
                    GpuError = ex.Message;
                }
            }
            try { await LaunchAsync(false, token).ConfigureAwait(false); }
            catch { StopWorker(); throw; }
        }

        private async Task LaunchAsync(bool gpu, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var folder = Path.Combine(root, gpu ? "cuda" : "cpu");
            var binary = Path.Combine(folder, "whisper-server.exe");
            if (!File.Exists(binary)) throw new FileNotFoundException("The speech engine is missing. Run PhraseNow Setup again to repair it.");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            string route = "/" + Guid.NewGuid().ToString("N");
            endpoint = new Uri($"http://127.0.0.1:{port}{route}/");
            var point = ServicePointManager.FindServicePoint(endpoint, null);
            point.Expect100Continue = false;
            point.UseNagleAlgorithm = false;
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = binary, WorkingDirectory = folder,
                    Arguments = $"--host 127.0.0.1 --port {port} --request-path {route} " +
                        $"--model \"{model}\" --language en --threads {Math.Min(8, Environment.ProcessorCount)} " +
                        $"--no-timestamps --vad --vad-model \"{vad}\" --vad-min-speech-duration-ms 150 " +
                        "--suppress-nst " + (gpu ? "--flash-attn" : "--no-gpu"),
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardError = true, RedirectStandardOutput = true
                }
            };
            int cuda = 0;
            string deviceName = "NVIDIA GPU";
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.Contains("using CUDA")) Interlocked.Exchange(ref cuda, 1);
                if (e.Data.Contains("Device 0:"))
                    deviceName = e.Data.Substring(e.Data.IndexOf("Device 0:", StringComparison.Ordinal) + 9).Split(',')[0].Trim();
            };
            lock (lifetime)
            {
                if (disposed) throw new ObjectDisposedException(nameof(LocalEngine));
                worker = process;
                process.Start();
                if (job != IntPtr.Zero) AssignProcessToJobObject(job, process.Handle);
                process.BeginErrorReadLine();
                process.BeginOutputReadLine();
            }

            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(60))
            {
                if (process.HasExited)
                {
                    if (process.ExitCode == unchecked((int)0xC0000135))
                        throw new InvalidOperationException("A speech engine runtime is missing. Open PhraseNow Setup for installation instructions.");
                    throw new InvalidOperationException($"Speech engine exited during startup ({process.ExitCode}).");
                }
                await Task.Delay(85, token).ConfigureAwait(false);
                try
                {
                    using (var response = await client.GetAsync(new Uri(endpoint, "health"), token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) continue;
                        if (gpu && Volatile.Read(ref cuda) == 0)
                            throw new InvalidOperationException("CUDA could not load the model.");
                        Backend = gpu ? "CUDA" : "CPU";
                        Device = gpu ? deviceName : "Windows processor";
                        return;
                    }
                }
                catch (HttpRequestException) { /* Listening socket is not open yet. */ }
            }
            throw new TimeoutException("The local model took too long to start.");
        }

        public async Task<string> TranscribeAsync(byte[] wave, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Running) throw new HttpRequestException("The speech engine has stopped.");
                return await SendAsync(wave, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!disposed && !token.IsCancellationRequested &&
                                       (ex is HttpRequestException || ex is TaskCanceledException))
            {
                if (Backend == "CUDA") GpuError = "CUDA stopped responding during transcription.";
                await StartAsync(cpuOnly: true, token: token).ConfigureAwait(false);
                return await SendAsync(wave, token).ConfigureAwait(false);
            }
        }

        private async Task<string> SendAsync(byte[] wave, CancellationToken token)
        {
            using (var form = new MultipartFormDataContent())
            {
                form.Add(new StringContent("json"), "response_format");
                var file = new ByteArrayContent(wave);
                file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
                form.Add(file, "file", "dictation.wav");
                using (var response = await client.PostAsync(new Uri(endpoint, "inference"), form, token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var result = new JavaScriptSerializer().Deserialize<TranscriptResponse>(json);
                    if (result?.Text == null) throw new InvalidDataException("The speech engine returned an incomplete result.");
                    string text = Regex.Replace(result.Text, @"\s+", " ").Trim();
                    return text == "[BLANK_AUDIO]" || text == "[Silence]" ? "" : text;
                }
            }
        }

        private sealed class TranscriptResponse { public string Text { get; set; } }

        private void StopWorker()
        {
            lock (lifetime)
            {
                var current = worker;
                worker = null;
                if (current == null) return;
                using (current)
                {
                    try
                    {
                        if (!current.HasExited) current.Kill();
                        current.WaitForExit(1500);
                    }
                    catch (InvalidOperationException) { /* Already stopped or never started. */ }
                }
            }
        }

        public void Dispose()
        {
            lock (lifetime)
            {
                if (disposed) return;
                disposed = true;
                client.Dispose();
                StopWorker();
                if (job != IntPtr.Zero) CloseHandle(job);
            }
        }

        // 64-bit JOBOBJECT_EXTENDED_LIMIT_INFORMATION. Only LimitFlags is populated.
        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct JobLimits { [FieldOffset(16)] public uint Flags; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JobLimits limits, int length);
        [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
