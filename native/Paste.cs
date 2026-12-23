using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace PhraseNow
{
    // Only copy known memory-backed clipboard formats, never deserialize objects.
    // A complex, delayed or very large clipboard is left untouched.
    internal sealed class Paste
    {
        private readonly List<KeyValuePair<uint,byte[]>> saved = new List<KeyValuePair<uint,byte[]>>();
        private readonly IntPtr owner;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        private uint sequence;
        private int tries;
        private static Paste pending;
        private static readonly uint exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        private static readonly uint sync = RegisterClipboardFormat("CanUploadToCloudClipboard");
        private static readonly uint history = RegisterClipboardFormat("CanIncludeInClipboardHistory");

        private Paste(IntPtr hwnd)
        {
            owner = hwnd;
            timer.Tick += (_, __) => Restore();
        }

        private bool Capture()
        {
            long available = 8 * 1024 * 1024;
            uint id = 0;
            while ((id = EnumClipboardFormats(id)) != 0)
            {
                // Bitmap and metafile handles cannot be cloned as raw bytes.
                if (id != 1 && id != 7 && id != 8 && id != 13 && id != 15 && id != 16 && id != 17 &&
                    id != exclude && id != sync && id != history)
                {
                    var name = new StringBuilder(128);
                    GetClipboardFormatName(id,name,name.Capacity);
                    switch (name.ToString())
                    {
                        case "HTML Format": case "Rich Text Format": case "Preferred DropEffect":
                        case "FileName": case "FileNameW": case "PNG": case "UTF8_STRING": break;
                        default: return false;
                    }
                }
                var data = GetClipboardData(id);
                if (data == IntPtr.Zero) return false;
                long size = GlobalSize(data).ToInt64();
                if (size <= 0 || size > available) return false;
                available -= size;
                IntPtr pointer = GlobalLock(data);
                if (pointer == IntPtr.Zero) return false;
                var bytes = new byte[(int)size];
                try { Marshal.Copy(pointer,bytes,0,bytes.Length); }
                finally { GlobalUnlock(data); }
                saved.Add(new KeyValuePair<uint,byte[]>(id,bytes));
            }
            return Marshal.GetLastWin32Error() == 0;
        }

        private static bool Put(uint format, byte[] bytes)
        {
            if (format == 0) return false;
            IntPtr handle = GlobalAlloc(2, new UIntPtr((uint)bytes.Length));
            if (handle == IntPtr.Zero) return false;
            IntPtr buffer = GlobalLock(handle);
            if (buffer == IntPtr.Zero) { GlobalFree(handle); return false; }
            try { Marshal.Copy(bytes,0,buffer,bytes.Length); }
            finally { GlobalUnlock(handle); }
            if (SetClipboardData(format,handle) != IntPtr.Zero) return true;
            GlobalFree(handle);
            return false;
        }

        internal static bool Begin(IntPtr owner, string text)
        {
            if (owner == IntPtr.Zero || pending != null || !OpenClipboard(owner)) return false;
            var temp = new Paste(owner);
            try
            {
                if (!temp.Capture() || !EmptyClipboard()) return false;
                if (!Put(exclude,BitConverter.GetBytes(1)) || !Put(history,BitConverter.GetBytes(0)) ||
                    !Put(sync,BitConverter.GetBytes(0)) || !Put(13,Encoding.Unicode.GetBytes(text + "\0")))
                {
                    temp.RestoreContents();
                    return false;
                }
                pending = temp;
            }
            finally { CloseClipboard(); }
            temp.sequence = GetClipboardSequenceNumber();
            temp.timer.Start();
            return GetClipboardOwner() == owner;
        }

        internal static bool StillOwned => pending != null && GetClipboardOwner() == pending.owner &&
                                            GetClipboardSequenceNumber() == pending.sequence;
        internal static void RestoreNow() => pending?.Restore();

        private void RestoreContents()
        {
            if (!EmptyClipboard()) return;
            foreach (var pair in saved) Put(pair.Key, pair.Value);
        }

        private void Restore()
        {
            if (StillOwned)
            {
                if (!OpenClipboard(owner))
                {
                    // Keep the original while the temporary copy is still ours.
                    timer.Interval = TimeSpan.FromMilliseconds(++tries < 20 ? 50 : 250);
                    return;
                }
                else
                {
                    try { if (StillOwned) RestoreContents(); }
                    finally { CloseClipboard(); }
                }
            }
            timer.Stop();
            saved.Clear();
            pending = null;
        }

        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll",SetLastError=true)] private static extern uint EnumClipboardFormats(uint format);
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format,IntPtr handle);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClipboardFormatName(uint id,StringBuilder name,int length);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalSize(IntPtr value);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr value);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr value);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr value);
    }
}
