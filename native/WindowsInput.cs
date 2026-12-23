using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PhraseNow
{
    internal sealed class Shortcut
    {
        public static readonly Shortcut[] Options =
        {
            new Shortcut("Alt + W", 1, 'W'),
            new Shortcut("Ctrl + Alt + Space", 3, 0x20),
            new Shortcut("Ctrl + Shift + Space", 6, 0x20),
            new Shortcut("Alt + Shift + Space", 5, 0x20)
        };
        public string Label { get; }
        public uint Modifiers { get; }
        public uint Key { get; }
        public string Trigger => Key == 32 ? "Space" : ((char)Key).ToString();
        public string ModifierText => Label.Substring(0, Label.LastIndexOf(" + ", StringComparison.Ordinal));
        internal Shortcut(string label, uint modifiers, uint key)
        {
            Label = label;
            Modifiers = modifiers;
            Key = key;
        }
        public override string ToString() => Label;
    }

    // A short tap stays provisional until the second press. A normal hold ends immediately.
    internal sealed class Gesture
    {
        internal enum Action { Ignore, Start, Lock, Finish, Cancel }
        private enum Mode { Idle, Held, FirstTap, HandsFree }
        private Mode mode;
        private long pressedAt;
        private long releasedAt;
        public bool Tracking => mode == Mode.Held || mode == Mode.FirstTap;
        public bool HandsFree => mode == Mode.HandsFree;

        public Action Press(long milliseconds)
        {
            if (mode == Mode.HandsFree) { Reset(); return Action.Finish; }
            if (mode == Mode.FirstTap && milliseconds - releasedAt <= 360 ||
                mode == Mode.Held && milliseconds - pressedAt <= 500)
            {
                // MOD_NOREPEAT means a second notification also proves a release between polls.
                Lock();
                return Action.Lock;
            }
            if (mode != Mode.Idle) return Action.Ignore;
            pressedAt = milliseconds;
            mode = Mode.Held;
            return Action.Start;
        }

        public Action Poll(bool held, long milliseconds)
        {
            if (mode == Mode.Held && !held)
            {
                if (milliseconds - pressedAt >= 250) { Reset(); return Action.Finish; }
                mode = Mode.FirstTap;
                releasedAt = milliseconds;
            }
            if (mode == Mode.FirstTap && milliseconds - releasedAt > 360) { Reset(); return Action.Cancel; }
            return Action.Ignore;
        }

        public void Lock() => mode = Mode.HandsFree;
        public void Reset() => mode = Mode.Idle;
    }

    internal sealed class GlobalShortcut : IDisposable
    {
        private const int TalkId = 77, CancelId = 78, WmHotkey = 0x0312;
        private const uint NoRepeat = 0x4000;
        private readonly IntPtr window;
        private readonly HwndSource source;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly DispatcherTimer releasePoll = new DispatcherTimer(DispatcherPriority.Input);
        private readonly Gesture gesture = new Gesture();
        private Shortcut current;
        private bool escape;
        public event Action<Gesture.Action> Changed;
        public bool Registered => current != null;
        public bool HandsFree => gesture.HandsFree;

        public GlobalShortcut(IntPtr handle)
        {
            window = handle;
            source = HwndSource.FromHwnd(handle);
            source?.AddHook(WindowProc);
            releasePoll.Interval = TimeSpan.FromMilliseconds(12);
            releasePoll.Tick += CheckRelease;
        }

        public bool Bind(Shortcut shortcut)
        {
            if (current == shortcut) return true;
            var previous = current;
            if (previous != null) UnregisterHotKey(window, TalkId);
            current = null;
            if (RegisterHotKey(window, TalkId, shortcut.Modifiers | NoRepeat, shortcut.Key))
            {
                current = shortcut;
                return true;
            }
            if (previous != null && RegisterHotKey(window, TalkId, previous.Modifiers | NoRepeat, previous.Key))
                current = previous;
            return false;
        }

        private IntPtr WindowProc(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WmHotkey) return IntPtr.Zero;
            handled = HandleHotkey(wParam.ToInt32());
            return IntPtr.Zero;
        }

        internal bool HandleHotkey(int id)
        {
            if (id == TalkId && current != null)
            {
                Dispatch(gesture.Press(clock.ElapsedMilliseconds));
            }
            else if (id == CancelId && escape)
            {
                Dispatch(Gesture.Action.Cancel);
            }
            else return false;
            return true;
        }

        private void CheckRelease(object sender, EventArgs e)
        {
            bool held = Down(current.Key) &&
                ((current.Modifiers & 1) == 0 || Down(0x12)) &&
                ((current.Modifiers & 2) == 0 || Down(0x11)) &&
                ((current.Modifiers & 4) == 0 || Down(0x10));
            Dispatch(gesture.Poll(held, clock.ElapsedMilliseconds));
        }

        private void Dispatch(Gesture.Action action)
        {
            if (action != Gesture.Action.Ignore) Changed?.Invoke(action);
            releasePoll.IsEnabled = gesture.Tracking;
        }

        public void Begin(bool handsFree)
        {
            if (handsFree) gesture.Lock();
            if (!escape) escape = RegisterHotKey(window, CancelId, NoRepeat, 0x1B);
        }

        public void Reset(bool keepEscape = false)
        {
            releasePoll.Stop();
            gesture.Reset();
            if (escape && !keepEscape)
            {
                UnregisterHotKey(window, CancelId);
                escape = false;
            }
        }

        public void Dispose()
        {
            Reset();
            if (Registered) UnregisterHotKey(window, TalkId);
            source?.RemoveHook(WindowProc);
        }

        internal static bool Down(uint key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll",SetLastError=true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }

    internal sealed class InsertionTarget
    {
        private readonly IntPtr window;
        private readonly IntPtr focus;
        private readonly uint pid;
        public string Name { get; }
        public string Method { get; private set; } = "Copy latest";

        private InsertionTarget(GuiInfo info, uint processId)
        {
            window = info.Active;
            focus = info.Focus;
            pid = processId;
            try
            {
                using (var process = Process.GetProcessById((int)pid)) Name = process.ProcessName;
            }
            catch (Exception) { Name = "Windows app"; }
        }

        private static bool TryFocus(out GuiInfo info)
        {
            info = new GuiInfo { Size = Marshal.SizeOf(typeof(GuiInfo)) };
            return GetGUIThreadInfo(0, ref info) && info.Active != IntPtr.Zero && info.Focus != IntPtr.Zero
                && info.Active == GetForegroundWindow() && (info.Flags & 0x1c) == 0;
        }

        public static InsertionTarget Capture()
        {
            if (!TryFocus(out GuiInfo info)) return null;
            GetWindowThreadProcessId(info.Active, out uint pid);
            if (pid == GetCurrentProcessId() || pid == 0) return null;
            return new InsertionTarget(info, pid);
        }

        private bool StillFocused()
        {
            if (!TryFocus(out GuiInfo info) || info.Active != window || info.Focus != focus) return false;
            GetWindowThreadProcessId(info.Active, out uint current);
            return current == pid;
        }

        public async Task<bool> InsertAsync(string text, Func<bool> cancelled, IntPtr owner, bool fast)
        {
            var clock = Stopwatch.StartNew();
            while (GlobalShortcut.Down(0x12) || GlobalShortcut.Down(0x11) || GlobalShortcut.Down(0x10) ||
                   GlobalShortcut.Down(0x5b) || GlobalShortcut.Down(0x5c))
            {
                if (cancelled() || clock.ElapsedMilliseconds > 1800 || !StillFocused()) return false;
                await Task.Delay(15);
            }

            if (cancelled() || !StillFocused()) return false;
            var kind = new System.Text.StringBuilder(96);
            GetClassName(focus, kind, kind.Capacity);
            string control = kind.ToString();
            bool edit = control.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                        control.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
            bool direct = fast && !Name.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase) &&
                !Name.Equals("cmd", StringComparison.OrdinalIgnoreCase) && !Name.Equals("conhost", StringComparison.OrdinalIgnoreCase);
            if (edit)
            {
                if (direct)
                {
                    if (!ReplaceSelection(focus, text, () => !cancelled() && StillFocused())) return false;
                    Method = "Direct insertion";
                    return true;
                }
                if (!CanReplace(focus, text)) return false;
            }
            else if (direct)
            {
                if (Paste.Begin(owner, text))
                {
                    bool submitted = false;
                    try
                    {
                        if (cancelled() || !StillFocused() || !Paste.StillOwned) return false;
                        var paste = new[] {
                            new KeyboardInput { Kind=1, Key=0x11 }, new KeyboardInput { Kind=1, Key=0x56 },
                            new KeyboardInput { Kind=1, Key=0x56, Flags=2 }, new KeyboardInput { Kind=1, Key=0x11, Flags=2 }
                        };
                        Method = "Single paste";
                        submitted = SendInput(4, paste, Marshal.SizeOf(typeof(KeyboardInput))) == 4;
                        return submitted;
                    }
                    finally { if (!submitted) Paste.RestoreNow(); }
                }
            }
            Method = "Unicode typing";
            var inputs = new KeyboardInput[text.Length * 2];
            for (int i = 0; i < text.Length; ++i)
            {
                inputs[i * 2] = new KeyboardInput { Kind = 1, Scan = text[i], Flags = 4 };
                inputs[i * 2 + 1] = new KeyboardInput { Kind = 1, Scan = text[i], Flags = 6 };
            }
            if (cancelled() || !StillFocused()) return false;
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(KeyboardInput))) == inputs.Length;
        }

        // EM_REPLACESEL can succeed even when a control silently truncates the text.
        private static bool CanReplace(IntPtr handle, string text)
        {
            const int GwlStyle = -16, EsReadOnly = 0x800;
            const uint GetLimit = 0xD5, GetLength = 0xE, GetSelection = 0xB0;
            if (!IsWindowEnabled(handle) || (GetWindowLong(handle, GwlStyle) & EsReadOnly) != 0) return false;
            if (SendMessageTimeout(handle, GetLimit, IntPtr.Zero, IntPtr.Zero, 2, 300, out var limit) == IntPtr.Zero ||
                SendMessageTimeout(handle, GetLength, IntPtr.Zero, IntPtr.Zero, 2, 300, out var length) == IntPtr.Zero ||
                SendMessageTimeout(handle, GetSelection, out int start, out int end, 2, 300, out _) == IntPtr.Zero)
                return false;
            return start >= 0 && end >= start && end <= length.ToInt64() &&
                   length.ToInt64() - (end - start) + text.Length <= limit.ToInt64();
        }

        internal static bool ReplaceSelection(IntPtr handle, string text, Func<bool> ready = null) =>
            CanReplace(handle, text) && (ready == null || ready()) &&
            SendMessageTimeout(handle, 0x00C2, new IntPtr(1), text, 2, 300, out _) != IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiInfo
        {
            public int Size;
            public uint Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct KeyboardInput
        {
            [FieldOffset(0)] public uint Kind;
            [FieldOffset(8)] public ushort Key;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int length);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr param, IntPtr value, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, out int start, out int end, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr param, string value, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, KeyboardInput[] input, int size);
    }
}
