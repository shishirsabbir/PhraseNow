using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace PhraseNow
{
    internal static class Payload
    {
        public const string CpuHash = "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b";
        public const string CudaUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-win-cuda-12.4.0-x64.zip";
        public const string CudaHash = "34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039";
        public const long CudaBytes = 735571214;
        public const string Sample = ".local/sample.wav";
        public const string VoiceActivity = ".local/models/ggml-silero-v6.2.0.bin";
        public const string CudaPrefix = ".local/cuda/";
        public const string ModelPrefix = ".local/models/";
        public const string Index = "contents.sha256";

        public static readonly string[] CpuEngineFiles =
        {
            "whisper-server.exe", "whisper.dll", "ggml.dll", "ggml-base.dll",
            "ggml-cpu-alderlake.dll", "ggml-cpu-cannonlake.dll", "ggml-cpu-cascadelake.dll",
            "ggml-cpu-haswell.dll", "ggml-cpu-icelake.dll", "ggml-cpu-sandybridge.dll",
            "ggml-cpu-skylakex.dll", "ggml-cpu-sse42.dll", "ggml-cpu-x64.dll"
        };
        public static readonly string[] CudaEngineFiles = CpuEngineFiles.Concat(new[]
        {
            "ggml-cuda.dll", "cublas64_12.dll", "cublaslt64_12.dll", "cudart64_12.dll"
        }).ToArray();
        public static string Under(string root, string path)
        {
            if (path.Contains(":") || Path.IsPathRooted(path) || path.Contains(".."))
                throw new InvalidDataException("Unexpected package path.");
            var file = Path.GetFullPath(Path.Combine(root,path));
            if (!file.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid installation path.");
            return file;
        }

        public static void Extract(ZipArchiveEntry entry, string path, CancellationToken token, Action<int> progress)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var input = entry.Open())
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[262144];
                int read;
                while ((read = input.Read(buffer,0,buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer,0,read);
                    progress?.Invoke(read);
                }
                if (output.Length != entry.Length) throw new InvalidDataException("Incomplete installation file.");
            }
        }

        public static Dictionary<string,string> Manifest(ZipArchive zip)
        {
            var files = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = new StreamReader(zip.GetEntry(Index).Open()))
            {
                string line;
                while ((line=reader.ReadLine()) != null)
                    files.Add(line.Substring(66),line.Substring(0,64));
            }
            return files;
        }
    }
}
