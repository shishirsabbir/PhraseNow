using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PhraseNow
{
    // Shared-mode WASAPI. The audio thread sleeps until Windows has a packet or the user stops.
    internal sealed class Microphone
    {
        public const int SampleRate = 16000;
        public const int LimitSeconds = 120;
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly object sync = new object();
        private bool finished;
        private int peak;
        public bool Started => Volatile.Read(ref started);
        private bool started;
        public Task<byte[]> Completion { get; }
        public double ReadLevel() => Math.Min(1, Math.Sqrt(Interlocked.Exchange(ref peak, 0) / 12000.0));

        public Microphone(string deviceId, bool testOnly = false, SpeechSession session = null)
        {
            Completion = Task.Factory.StartNew(() => Capture(deviceId, testOnly, session), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Stop()
        {
            lock (sync) { if (!finished) stop.Set(); }
        }

        public sealed class Choice
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public override string ToString() => Name;
        }

        public static List<Choice> Devices()
        {
            var choices = new List<Choice> { new Choice { Id = "", Name = "System default" } };
            var devices = (IDeviceEnumerator)new DeviceEnumerator();
            IDeviceCollection collection = null;
            try
            {
                devices.EnumAudioEndpoints(1, 1, out collection);
                collection.GetCount(out int count);
                for (int i = 0; i < count; ++i)
                {
                    collection.Item(i, out IDevice device);
                    IProperties properties = null;
                    try
                    {
                        device.GetId(out string id);
                        device.OpenPropertyStore(0, out properties);
                        var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
                        properties.GetValue(ref key, out Property value);
                        try
                        {
                            if (value.Type == 31)
                                choices.Add(new Choice { Id = id, Name = Marshal.PtrToStringUni(value.Pointer) });
                        }
                        finally { PropVariantClear(ref value); }
                    }
                    finally { Release(properties); Release(device); }
                }
            }
            finally { Release(collection); Release(devices); }
            return choices;
        }

        private byte[] Capture(string deviceId, bool testOnly, SpeechSession session)
        {
            IDeviceEnumerator devices = null;
            IDevice device = null;
            IAudioClient audio = null;
            ICaptureClient capture = null;
            using (var packetReady = new AutoResetEvent(false))
            using (var pcm = new MemoryStream())
            {
                try
                {
                    devices = (IDeviceEnumerator)new DeviceEnumerator();
                    if (string.IsNullOrEmpty(deviceId)) devices.GetDefaultAudioEndpoint(1, 1, out device);
                    else devices.GetDevice(deviceId, out device);
                    var iid = typeof(IAudioClient).GUID;
                    device.Activate(ref iid, 23, IntPtr.Zero, out audio);
                    var format = new WaveFormat
                    {
                        Tag = 1, Channels = 1, SamplesPerSecond = SampleRate, BytesPerSecond = SampleRate * 2,
                        BlockAlign = 2, BitsPerSample = 16
                    };
                    const uint autoConvertPcm = 0x80000000, sampleRateQuality = 0x08000000, eventCallback = 0x00040000;
                    audio.Initialize(0, autoConvertPcm | sampleRateQuality | eventCallback, 0, 0, ref format, IntPtr.Zero);
                    audio.SetEventHandle(packetReady.SafeWaitHandle.DangerousGetHandle());
                    iid = typeof(ICaptureClient).GUID;
                    audio.GetService(ref iid, out capture);
                    if (stop.WaitOne(0)) return null;
                    var waits = new WaitHandle[] { stop, packetReady };
                    var scratch = new byte[SampleRate * 2];
                    pcm.SetLength(44);
                    pcm.Position = 44;
                    audio.Start();
                    Volatile.Write(ref started, true);
                    while (pcm.Length < 44 + SampleRate * 2 * LimitSeconds)
                    {
                        int signal = WaitHandle.WaitAny(waits, 3000);
                        if (signal == WaitHandle.WaitTimeout)
                            throw new IOException("The microphone stopped sending audio. Check the input device.");
                        if (signal == 0) audio.Stop();
                        capture.GetNextPacketSize(out uint frames);
                        while (frames > 0)
                        {
                            capture.GetBuffer(out IntPtr data, out frames, out uint flags, IntPtr.Zero, IntPtr.Zero);
                            try
                            {
                                int length = checked((int)frames * 2);
                                if (scratch.Length < length) Array.Resize(ref scratch, length);
                                if ((flags & 2) != 0) Array.Clear(scratch, 0, length);
                                else Marshal.Copy(data, scratch, 0, length);
                                int max = 0;
                                for (int i = 0; i < length; i += 2)
                                    max = Math.Max(max, Math.Abs((int)(short)(scratch[i] | scratch[i + 1] << 8)));
                                if (max > Volatile.Read(ref peak)) Interlocked.Exchange(ref peak, max);
                                if (!testOnly) pcm.Write(scratch, 0, length);
                            }
                            finally { capture.ReleaseBuffer(frames); }
                            capture.GetNextPacketSize(out frames);
                        }
                        session?.Offer(pcm);
                        if (signal == 0) break;
                    }
                    if (testOnly || pcm.Length < 44 + SampleRate * 2 * .15) return null;
                    WriteHeader(pcm);
                    return pcm.ToArray();
                }
                catch (COMException ex)
                {
                    throw new IOException("Check your microphone and Windows microphone permissions, or select a different input in Settings.", ex);
                }
                finally
                {
                    Release(capture); Release(audio); Release(device); Release(devices);
                    lock (sync) { finished = true; stop.Dispose(); }
                }
            }
        }

        internal static void WriteHeader(MemoryStream stream)
        {
            stream.Position = 0;
            using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write((int)stream.Length - 8);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(SampleRate);
                writer.Write(SampleRate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write((int)stream.Length - 44);
            }
        }

        private static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort Tag, Channels;
            public int SamplesPerSecond, BytesPerSecond;
            public ushort BlockAlign, BitsPerSample, ExtraSize;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { public Guid Format; public uint Id; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct Property { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Property value);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class DeviceEnumerator { }

        // Unused slots are retained in the order specified by the Core Audio COM interfaces.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int mask, out IDeviceCollection collection);
            void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            void GetCount(out int count);
            void Item(int index, out IDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid iid, uint context, IntPtr parameters, out IAudioClient client);
            void OpenPropertyStore(int mode, out IProperties properties);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProperties
        {
            void GetCount();
            void GetAt();
            void GetValue(ref PropertyKey key, out Property value);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            void Initialize(int mode, uint flags, long bufferDuration, long period, ref WaveFormat format, IntPtr session);
            void GetBufferSize();
            void GetStreamLatency();
            void GetCurrentPadding();
            void IsFormatSupported();
            void GetMixFormat();
            void GetDevicePeriod();
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid iid, out ICaptureClient capture);
        }
        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICaptureClient
        {
            void GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr devicePosition, IntPtr clockPosition);
            void ReleaseBuffer(uint frames);
            void GetNextPacketSize(out uint frames);
        }
    }
}
