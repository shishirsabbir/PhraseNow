using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PhraseNow
{
    public partial class App : Application
    {
        private const string InstanceName = Product.DesktopMutex;
        private Mutex instance;
        private EventWaitHandle show;
        private RegisteredWaitHandle showWait;
        private Forms.NotifyIcon tray;
        private Forms.ContextMenuStrip menu;
        private Hub hub;
        private Bar bar;
        private GlobalShortcut keys;
        private Microphone capture;
        private SpeechSession session;
        private readonly Stopwatch finishTime = new Stopwatch();
        internal string LastTiming { get; private set; }
        private bool cancelled;
        private readonly DispatcherTimer meter = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(34) };
        private readonly DispatcherTimer retention = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };

        internal Preferences Settings { get; private set; }
        internal HistoryStore History { get; private set; }
        internal LocalEngine Engine { get; private set; }
        internal Shortcut Binding => Shortcut.Options.FirstOrDefault(s => s.Label == Settings.Shortcut) ?? Shortcut.Options[0];
        internal bool Registered => keys?.Registered == true;
        internal bool Ready { get; private set; }
        internal bool Loading { get; private set; }
        internal bool Recording { get; private set; }
        internal bool Processing { get; private set; }
        internal bool HandsFree => keys?.HandsFree == true;
        internal bool Exiting { get; private set; }
        internal string Error { get; private set; }
        internal Dictation Latest { get; set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                instance = new Mutex(false, InstanceName, out bool first);
                show = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
                if (!first) { show.Set(); Shutdown(); return; }
                Settings = Preferences.Load();
                Settings.Shortcut = Binding.Label;
                History = new HistoryStore(Preferences.Folder);
                History.Prune(Settings.RetentionDays);
                Latest = History.Find("", DateTime.MinValue, 1).FirstOrDefault();
                Engine = new LocalEngine(LocalEngine.Home, Settings.ModelId);
                hub = new Hub(this);
                MainWindow = hub;
                keys = new GlobalShortcut(new WindowInteropHelper(hub).EnsureHandle());
                keys.Changed += HandleShortcut;
                keys.Bind(Binding);
                bar = new Bar(this);
                meter.Tick += UpdateMeter;
                retention.Tick += CheckRetention;
                retention.Start();
                SetupTray();
                showWait = ThreadPool.RegisterWaitForSingleObject(show, (_, __) =>
                    Dispatcher.BeginInvoke(new Action(() => Open())), null, Timeout.Infinite, false);
                hub.RefreshHistory();
                if (e.Args.Contains("--settings")) Open(4);
                else if (!e.Args.Contains("--tray") || !Registered) Open();
                bar.Refresh();
                if (Settings.RecoveredTo != null || History.RecoveredTo != null)
                {
                    string message = "PhraseNow saved the damaged files in the following locations.";
                    if (Settings.RecoveredTo != null)
                        message += "\n\nSettings were reset. History and audio saving are off.\n" + Settings.RecoveredTo;
                    if (History.RecoveredTo != null)
                        message += "\n\nPhraseNow started a new history database.\n" + History.RecoveredTo;
                    MessageBox.Show(message, "PhraseNow", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                LoadEngine();
            }
            catch (Exception error)
            {
                MessageBox.Show("PhraseNow could not start.\n\n" + error.Message, "PhraseNow", MessageBoxButton.OK, MessageBoxImage.Error);
                Quit();
            }
        }

        private void SetupTray()
        {
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open PhraseNow", null, (_, __) => Open(0));
            menu.Items.Add("History", null, (_, __) => Open(1));
            var copy = menu.Items.Add("Copy latest text", null, (_, __) => Copy(Latest?.Text));
            menu.Opening += (_, __) => copy.Enabled = Latest != null;
            menu.Items.Add("Settings", null, (_, __) => Open(4));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit PhraseNow", null, (_, __) => Quit());
            tray = new Forms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
                Text = "PhraseNow", ContextMenuStrip = menu, Visible = true
            };
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Open(); };
        }

        internal void OpenTrayMenu() => menu.Show(Forms.Cursor.Position);

        private void Open(int page = -1)
        {
            if (Exiting) return;
            if (page >= 0) hub.Navigate(page);
            hub.Show();
            if (hub.WindowState == WindowState.Minimized) hub.WindowState = WindowState.Normal;
            hub.Activate();
        }

        internal async void LoadEngine() => await LoadEngineAsync(Engine.Model);

        internal async Task<bool> LoadEngineAsync(SpeechModel requested, CancellationToken token = default)
        {
            if (Loading || Recording || Processing || Exiting || token.IsCancellationRequested) return false;
            var previous = Engine.Model;
            Ready = false;
            Loading = true;
            Error = null;
            Engine.Model = requested;
            Refresh();
            try
            {
                await Task.Run(() => Engine.StartAsync(token: token));
                token.ThrowIfCancellationRequested();
                Ready = true;
            }
            catch (Exception ex)
            {
                Error = token.IsCancellationRequested ? null : ex.Message;
                if (!Exiting && (requested != previous || token.IsCancellationRequested))
                {
                    Engine.Model = previous;
                    try
                    {
                        await Task.Run(() => Engine.StartAsync());
                        Ready = true;
                    }
                    catch (Exception restore) { Error = restore.Message; }
                }
            }
            Loading = false;
            if (Exiting) return false;
            Refresh();
            if (!Ready) Open(4);
            if (Ready && Engine.Model != requested && !token.IsCancellationRequested)
            {
                MessageBox.Show($"Couldn’t load {requested.Name}. PhraseNow is using {previous.Name}.\n\n{Error}",
                    "PhraseNow", MessageBoxButton.OK, MessageBoxImage.Warning);
                Error = null;
                Refresh();
            }
            return Ready && Engine.Model == requested && !token.IsCancellationRequested;
        }

        internal void Refresh(string notice = null)
        {
            if (Exiting) return;
            bar.Refresh(notice);
            hub.UpdateStatus();
            tray.Text = "PhraseNow · " + (Recording ? "Listening" : Processing ? "Transcribing" :
                Ready ? (Registered ? Settings.Shortcut : "Shortcut unavailable") : Loading ? "Loading model" : "Engine offline");
        }

        internal bool BindShortcut(Shortcut option)
        {
            if (Recording || Processing || !keys.Bind(option)) return false;
            Settings.Shortcut = option.Label;
            return true;
        }

        private void HandleShortcut(Gesture.Action action)
        {
            switch (action)
            {
                case Gesture.Action.Start: StartRecording(false, true); break;
                case Gesture.Action.Lock: Refresh(); break;
                case Gesture.Action.Finish: FinishRecording(); break;
                case Gesture.Action.Cancel: CancelRecording(); break;
            }
        }

        private void UpdateMeter(object sender, EventArgs e)
        {
            if (!Recording || capture == null) return;
            double level = capture.ReadLevel();
            bar.Meter.Push(level);
            if (hub.IsVisible && hub.WindowState != WindowState.Minimized && hub.HeroWave.IsVisible)
                hub.HeroWave.Push(level);
        }

        internal async void StartRecording(bool handsFree, bool insert)
        {
            if (Exiting || Recording) return;
            if (!Ready || Processing || hub.Testing)
            {
                keys.Reset(Processing);
                Refresh(hub.Testing ? "Stop the microphone test first" : Loading ? "Loading the local model…" : "Check the engine in Settings");
                return;
            }
            cancelled = false;
            string notice = null;
            var target = insert ? InsertionTarget.Capture() : null;
            bar.FollowForeground();
            try
            {
                hub.StopPlayer();
                Recording = true;
                keys.Begin(handsFree);
                session = new SpeechSession(Engine.TranscribeAsync);
                capture = new Microphone(Settings.DeviceId, session: session);
                meter.Start();
                Refresh();
                byte[] wave = await capture.Completion;
                if (cancelled || Exiting) return;
                if (wave == null) { notice = "Hold a little longer to dictate"; return; }
                if (Recording) FinishRecording(); // The per-dictation time limit was reached.
                notice = await ProcessSpeechAsync(wave, target);
            }
            catch (Exception ex)
            {
                if (!cancelled && !Exiting)
                {
                    if (Processing)
                    {
                        Ready = false;
                        Error = ex.Message;
                        notice = "Transcription failed · Retry in Settings";
                    }
                    else notice = "Microphone unavailable · Check input and Windows permissions";
                }
            }
            finally
            {
                meter.Stop();
                if (session != null)
                {
                    session.Cancel();
                    await session.DrainAsync();
                    session.Dispose();
                }
                session = null;
                capture = null;
                Recording = Processing = false;
                if (!Exiting)
                {
                    keys.Reset();
                    Refresh(cancelled ? null : notice);
                }
            }
        }

        private async Task<string> ProcessSpeechAsync(byte[] wave, InsertionTarget target)
        {
            long captured = finishTime.ElapsedMilliseconds;
            string text = await session.FinishAsync(wave);
            long recognized = finishTime.ElapsedMilliseconds;
            if (cancelled || Exiting) return null;
            if (string.IsNullOrWhiteSpace(text)) return "No speech detected";
            bool inserted = false;
            string notice = null;
            try
            {
                string formatted = Settings.Format(text);
                if (string.IsNullOrWhiteSpace(formatted)) notice = "Formatting failed · Copy original text in PhraseNow";
                else text = formatted;
            }
            catch (Exception) { notice = "Formatting failed · Copy original text in PhraseNow"; }
            if (notice == null && target != null)
            {
                try
                {
                    inserted = await target.InsertAsync(text, () => cancelled || Exiting,
                        new WindowInteropHelper(hub).Handle, Settings.FastPaste);
                }
                catch (Exception) { notice = "Insertion failed · Copy latest in PhraseNow"; }
            }
            if (cancelled || Exiting) return null;
            long sent = finishTime.ElapsedMilliseconds;
            string delivery = inserted ? target.Method : "Copy latest";
            string parts = session.Chunks == 1 ? "1 segment" : $"{session.Chunks} segments";
            LastTiming = $"{sent} ms from stop to {(inserted ? "send" : "ready")}   ·   {delivery}   ·   {parts}\n" +
                         $"Audio {captured} ms   ·   Final recognition {recognized - captured} ms   ·   Delivery {sent - recognized} ms";
            Latest = new Dictation
            {
                Text = text, Time = DateTime.Now, Source = target?.Name ?? "PhraseNow",
                Milliseconds = (int)((wave.Length - 44) * 1000L / (2 * Microphone.SampleRate))
            };
            if (!inserted && notice == null) notice = "Text ready · Copy latest in PhraseNow";
            try
            {
                History.Prune(Settings.RetentionDays);
                if (Settings.SaveHistory) History.Add(Latest, Settings.SaveAudio ? wave : null);
            }
            catch (Exception) { notice = "Couldn’t update history · Copy latest in PhraseNow"; }
            if (hub.IsVisible && hub.WindowState != WindowState.Minimized) hub.RefreshHistory();
            return notice;
        }

        private void CheckRetention(object sender, EventArgs e)
        {
            int days = Settings.RetentionDays;
            if (Exiting || days <= 0) return;
            try
            {
                bool changed = History.Prune(days);
                if (Latest != null && Latest.Time.ToUniversalTime() < DateTime.UtcNow.AddDays(-days))
                {
                    Latest = null;
                    changed = true;
                }
                if (changed) hub.RefreshHistory();
            }
            catch (Exception) { bar.Refresh("Couldn’t clear expired history · Will retry"); }
        }

        internal void FinishRecording()
        {
            if (!Recording) return;
            finishTime.Restart();
            Recording = false;
            Processing = true;
            meter.Stop();
            capture.Stop();
            keys.Reset(true);
            Refresh();
        }

        internal void CancelRecording()
        {
            if (!Recording && !Processing) return;
            cancelled = true;
            session?.Cancel();
            capture?.Stop();
            meter.Stop();
            keys.Reset();
            if (Processing) bar.Hide();
        }

        internal void Copy(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); bar.Refresh("Copied to clipboard"); }
            catch (Exception) { bar.Refresh("Clipboard busy · Try again"); }
        }

        internal void Quit()
        {
            if (Exiting) return;
            Exiting = true;
            meter.Stop();
            retention.Stop();
            Paste.RestoreNow();
            session?.Cancel();
            capture?.Stop();
            hub?.StopTest();
            keys?.Dispose();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Exiting = true;
            retention.Stop();
            Paste.RestoreNow();
            session?.Cancel();
            capture?.Stop();
            if (tray != null) { tray.Visible = false; tray.Icon?.Dispose(); tray.Dispose(); }
            menu?.Dispose();
            Engine?.Dispose();
            History?.Dispose();
            showWait?.Unregister(null);
            show?.Dispose();
            instance?.Dispose();
            base.OnExit(e);
        }
    }
}
