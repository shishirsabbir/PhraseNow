using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PhraseNow
{
    internal sealed class Computer
    {
        internal string Platform, Processor, Graphics, Audio, Problem;
        internal bool Nvidia, NeedsRuntime;
        internal const string RuntimeHelp = "Install the Microsoft Visual C++ x64 Redistributable, then reopen PhraseNow Setup.";
        internal const string RuntimeUrl = "https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist";
        internal static bool RuntimeAvailable() => new[] { "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcomp140.dll" }
            .All(name => File.Exists(Path.Combine(Environment.SystemDirectory,name)));
        internal long Memory, VideoMemory;
        internal int Threads;
        internal SpeechModel Recommend(bool gpu) =>
            (gpu && VideoMemory >= 1500) || (Threads >= 8 && Memory >= 7500) ? SpeechModel.Small : SpeechModel.Base;

        internal static Computer Inspect()
        {
            var pc = new Computer { Threads = Environment.ProcessorCount };
            GetNativeSystemInfo(out var native);
            var ram = new Ram { Size = 64 };
            if (GlobalMemoryStatusEx(ref ram)) pc.Memory = (long)(ram.Total / 1048576);
            var os = Environment.OSVersion.Version;
            bool x64 = native.Architecture == 9 && Environment.Is64BitOperatingSystem;
            pc.Platform = (os.Major == 10 ? os.Build >= 22000 ? "Windows 11" : "Windows 10" : "Windows " + os) +
                (x64 ? "  ·  x64" : "  ·  Unsupported architecture");
            if (!x64 || os.Major < 10 || os.Build < 18362)
                pc.Problem = "This release needs 64-bit Intel or AMD Windows 10 (1903 or later) or Windows 11.";
            else if ((int)(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full","Release",0) ?? 0) < 528040)
                pc.Problem = "Install .NET Framework 4.8 through Windows Update, then reopen Setup.";
            else if (!RuntimeAvailable())
            {
                pc.NeedsRuntime = true;
                pc.Problem = RuntimeHelp;
            }
            pc.Processor = $"{pc.Threads} logical processors  ·  {pc.Memory / 1024d:0.#} GB memory";
            pc.Graphics = "CPU mode available. No compatible NVIDIA driver detected.";
            try
            {
                if (cuInit(0) == 0 && cuDeviceGetCount(out int count) == 0 && count > 0 &&
                    cuDeviceGet(out int device,0) == 0 && cuDriverGetVersion(out int driver) == 0)
                {
                    var name = new StringBuilder(200);
                    cuDeviceGetName(name, name.Capacity,device);
                    cuDeviceTotalMem_v2(out var size,device);
                    pc.VideoMemory = (long)(size.ToUInt64() / 1048576);
                    pc.Nvidia = driver >= 12000;
                    pc.Graphics = $"{name}  ·  {pc.VideoMemory / 1024d:0.#} GB video memory" +
                        (pc.Nvidia ? "  ·  CUDA driver detected" : "  ·  Update the NVIDIA driver or use CPU");
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { }
            try
            {
                pc.Audio = Microphone.Devices().Count > 1 ? "Microphone detected. Test input after installation." :
                    "No microphone found. Connect one before dictating.";
            }
            catch { pc.Audio = "Check Windows microphone access after installation."; }
            return pc;
        }

        [StructLayout(LayoutKind.Explicit, Size=64)] private struct Ram
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(8)] public ulong Total;
        }
        [StructLayout(LayoutKind.Explicit, Size=64)] private struct NativeInfo
        {
            [FieldOffset(0)] public ushort Architecture;
        }
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Ram ram);
        [DllImport("kernel32.dll")] private static extern void GetNativeSystemInfo(out NativeInfo info);
        [DllImport("nvcuda.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int cuInit(int flags);
        [DllImport("nvcuda.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int cuDeviceGetCount(out int count);
        [DllImport("nvcuda.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int cuDeviceGet(out int id,int n);
        [DllImport("nvcuda.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int cuDriverGetVersion(out int version);
        [DllImport("nvcuda.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int cuDeviceTotalMem_v2(out UIntPtr size,int d);
        [DllImport("nvcuda.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int cuDeviceGetName(StringBuilder name,int n,int d);
    }
}
