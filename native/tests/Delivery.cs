using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace PhraseNow
{
    // Only clipboard checks require a separate station. Use a hidden desktop for
    // shortcut registration and direct control messages, which never touch the clipboard.
    static class Delivery
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateWindowStation(string name,int flags,int access,IntPtr attr);
        [DllImport("user32.dll",SetLastError=true)] static extern bool SetProcessWindowStation(IntPtr station);
        [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string name,IntPtr dev,IntPtr mode,int flags,int access,IntPtr attr);
        [DllImport("user32.dll",SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint threadId);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateWindowEx(int ex,string kind,string title,int style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int SendMessage(IntPtr hwnd,int msg,int w,int l);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder result,int size);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetWindowText(IntPtr hwnd,string text);
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        static void Test(bool pass,string check)
        {
            if (!pass) throw new Exception(check + " failed, Windows error " + Marshal.GetLastWin32Error());
            Console.WriteLine("OK  " + check);
        }
        static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var stop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            stop.Tick += (_,__) => { stop.Stop(); frame.Continue = false; };
            stop.Start();
            Dispatcher.PushFrame(frame);
        }
        static void EditControls(IntPtr field)
        {
            string Read()
            {
                var buffer = new StringBuilder(32000);
                GetWindowText(field,buffer,buffer.Capacity);
                return buffer.ToString();
            }
            Test(field != IntPtr.Zero, "private edit control");
            SetWindowText(field,"left X right");
            SendMessage(field,0xB1,5,6);
            string sample = new string('a',1800) + " … диктовка ✓ আমার chair-এর পাশে mobile phoneটা আছে।";
            Test(InsertionTarget.ReplaceSelection(field,sample) && Read() == "left " + sample + " right",
                "direct Unicode replacement");
            SetWindowText(field,"hello");
            SendMessage(field,0xC5,5,0); // EM_SETLIMITTEXT
            SendMessage(field,0xB1,1,4);
            Test(!InsertionTarget.ReplaceSelection(field,"long") && Read() == "hello",
                "over-limit selection rejected without truncation");
            Test(InsertionTarget.ReplaceSelection(field,"ipp") && Read() == "hippo",
                "selected characters count toward remaining capacity");
            SendMessage(field,0xB1,0,-1);
            SendMessage(field,0xCF,1,0); // EM_SETREADONLY
            Test(!InsertionTarget.ReplaceSelection(field,"new") && Read() == "hippo",
                "read-only fields rejected without modification");
        }
        static void Shortcuts(IntPtr first, IntPtr second)
        {
            using (var keys = new GlobalShortcut(first))
            using (var conflict = new GlobalShortcut(second))
            {
                // The developer's installed app can already own the production shortcuts.
                var talk = new Shortcut("Ctrl + Alt + Shift + F20", 7, 0x83);
                var other = new Shortcut("Ctrl + Alt + Shift + F21", 7, 0x84);
                var replacement = new Shortcut("Ctrl + Alt + Shift + F22", 7, 0x85);
                int speech = 0;
                keys.Changed += action => speech++;
                Test(first != IntPtr.Zero && second != IntPtr.Zero && keys.Bind(talk), "private dictation registration");
                Test(conflict.Bind(other), "reserve a different dictation shortcut");
                Test(!keys.Bind(other), "reject a shortcut already taken by another window");
                Test(keys.Registered && conflict.Registered, "shortcut conflict keeps previous bindings");
                Test(!conflict.Bind(talk), "original dictation shortcut still reserved");
                Test(keys.Bind(replacement) && conflict.Bind(talk), "changing keys frees old shortcut");
                Test(!keys.HandleHotkey(79) && speech == 0, "ignore the retired language-switch message");
                Test(keys.HandleHotkey(77) && speech == 1, "dictation shortcut starts the gesture");
                keys.Reset();
            }
        }
        [MTAThread] static int Main(string[] args)
        {
            try
            {
                var zero = IntPtr.Zero;
                IntPtr original = GetProcessWindowStation();
                IntPtr Edit() => CreateWindowEx(0,"EDIT","",0x80,0,0,400,40,zero,zero,zero,zero);
                if (args.Length == 1 && args[0] == "--shortcuts")
                {
                    var hidden = CreateDesktop("ShortcutTest-" + Guid.NewGuid().ToString("N"),zero,zero,0,0x1ff,zero);
                    Test(hidden != zero && SetThreadDesktop(hidden) && GetThreadDesktop(GetCurrentThreadId()) == hidden,
                        "shortcut test on private desktop");
                    Shortcuts(Edit(), Edit());
                    EditControls(Edit());
                    Test(LoadLibrary(System.IO.Path.Combine(Environment.SystemDirectory, "Msftedit.dll")) != zero,
                        "load the Windows rich edit control");
                    EditControls(CreateWindowEx(0,"RICHEDIT50W","",0x80,0,0,400,40,zero,zero,zero,zero));
                    return 0;
                }
                // CWF_CREATE_ONLY guarantees we will not open an existing station.
                IntPtr station = CreateWindowStation(null,1,0x37f,zero);
                if (station == zero && Marshal.GetLastWin32Error() == 183)
                    station = CreateWindowStation("PhraseNowTest-" + Guid.NewGuid().ToString("N"),1,0x37f,zero);
                Test(station != zero && station != original, "create private station");
                Test(SetProcessWindowStation(station), "select private station");
                Test(GetProcessWindowStation() == station,"private clipboard station");
                IntPtr desktop = CreateDesktop("ClipboardTest",zero,zero,0,0x1ff,zero);
                Test(desktop != zero && SetThreadDesktop(desktop),"private desktop");
                var owner = Edit();
                var field = Edit();
                Test(owner != zero && field != zero && GetProcessWindowStation() == station,"two hidden controls");
                string Read()
                {
                    var buffer = new StringBuilder(32000);
                    GetWindowText(field,buffer,buffer.Capacity);
                    return buffer.ToString();
                }
                void Copy(string text)
                {
                    SetWindowText(field,text);
                    SendMessage(field,0xB1,0,-1);
                    SendMessage(field,0x301,0,0);
                }
                string PasteField()
                {
                    SetWindowText(field,"");
                    SendMessage(field,0x302,0,0);
                    return Read();
                }
                var sample = new string('a',1800) + " … диктовка ✓ আমার chair-এর পাশে mobile phoneটা আছে।";
                SetWindowText(field,"left X right");
                SendMessage(field,0xB1,5,6);
                var timer = Stopwatch.StartNew();
                var written = InsertionTarget.ReplaceSelection(field,sample);
                timer.Stop();
                Test(written && Read() == "left " + sample + " right","direct Unicode replacement " + timer.Elapsed.TotalMilliseconds.ToString("0.00") + " ms");
                Test(Paste.Begin(owner,sample) && Paste.StillOwned && PasteField() == sample,"single paste with empty clipboard");
                Paste.RestoreNow();
                Test(PasteField() == "","empty clipboard restored");
                Copy("original text ✓");
                timer.Restart();
                bool ok = Paste.Begin(owner,sample) && Paste.StillOwned && PasteField() == sample;
                timer.Stop();
                Test(ok,"single paste with previous text " + timer.Elapsed.TotalMilliseconds.ToString("0.00") + " ms");
                Pump(380);
                Test(!Paste.StillOwned && PasteField() == "original text ✓","timer restored previous text");
                Test(Paste.Begin(owner,"temporary") && OpenClipboard(field),"simulate busy private clipboard");
                try { Pump(1800); }
                finally { CloseClipboard(); }
                Pump(450);
                Test(!Paste.StillOwned && PasteField() == "original text ✓","restore after a prolonged clipboard lock");
                Test(Paste.Begin(owner,"temporary"),"second transfer");
                Copy("newer user copy");
                Paste.RestoreNow();
                Test(PasteField() == "newer user copy","newer copy wins");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
