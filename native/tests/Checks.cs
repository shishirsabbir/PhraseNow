using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhraseNow
{
    public partial class App
    {
        // Compiled only into the check runner. No access to the user's data or microphone.
        internal void ConfigureForChecks(string directory)
        {
            Settings = new Preferences();
            History = new HistoryStore(directory);
            Engine = new LocalEngine();
            LastTiming = "360 ms from stop to send   ·   Single paste   ·   3 segments\nAudio 10 ms   ·   Final recognition 345 ms   ·   Delivery 5 ms";
            Ready = true;
        }

        internal bool BlocksModelChangesDuringSpeech(Hub window)
        {
            Recording = true;
            window.UpdateStatus();
            bool blocked = !window.Models.IsEnabled && !window.ApplyModel.IsEnabled;
            Recording = false;
            Processing = true;
            window.UpdateStatus();
            blocked &= !window.Models.IsEnabled && !window.ApplyModel.IsEnabled;
            Processing = false;
            window.UpdateStatus();
            return blocked && window.Models.IsEnabled;
        }

        internal bool ExpiresWhileIdle(Hub window)
        {
            hub = window;
            Settings.RetentionDays = 30;
            Settings.SaveHistory = false;
            Latest = new Dictation { Time = DateTime.Now.AddDays(-31), Source = "Test", Text = "Expired" };
            History.Add(Latest, new byte[] { 1, 2 });
            long id = Latest.Id;
            CheckRetention(null, EventArgs.Empty);
            Settings.SaveHistory = true;
            Settings.RetentionDays = 0;
            return Latest == null && History.Recording(id) == null && History.Totals().Count == 0;
        }
    }

    internal static class Checks
    {
        private static void Check(bool passed, string name)
        {
            if (!passed) throw new Exception("Failed check: " + name);
            Console.WriteLine("OK  " + name);
        }

        private static void Gestures()
        {
            var g = new Gesture();
            Check(g.Press(10) == Gesture.Action.Start && g.Poll(true, 500) == Gesture.Action.Ignore &&
                g.Poll(false, 550) == Gesture.Action.Finish && !g.Tracking, "hold and release");
            g.Press(600);
            Check(g.Poll(false, 665) == Gesture.Action.Ignore && g.Press(750) == Gesture.Action.Lock &&
                g.Poll(false, 880) == Gesture.Action.Ignore && g.HandsFree, "double tap stays open");
            Check(g.Press(940) == Gesture.Action.Finish && !g.HandsFree, "next press finishes");
            g.Press(1000);
            g.Poll(false, 1100);
            Check(g.Poll(false, 1470) == Gesture.Action.Cancel && !g.Tracking, "ignore accidental taps");
            g.Press(1500);
            Check(g.Press(1600) == Gesture.Action.Lock, "rapid double tap between release polls");
            g.Reset();
            Check(!g.Tracking && !g.HandsFree, "cancel resets the gesture");
        }

        private static RenderTargetBitmap Render(Hub hub, string name, int width = 1050, int height = 700, double scale = 1)
        {
            var content = (FrameworkElement)hub.Content;
            // Exercise WPF layout rounding at the requested monitor DPI before rasterizing.
            Visual root = content;
            while (VisualTreeHelper.GetParent(root) is Visual parent) root = parent;
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            hub.Fit(width, height);
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            var picture = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            picture.Render(content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using (var file = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".png"))) png.Save(file);
            return picture;
        }

        private static void VerifyOutlines(Hub hub, BitmapSource image, params Control[] controls)
        {
            // Check actual pixels halfway along all four sides. A missing edge still measures correctly in WPF.
            double scale = image.DpiX / 96;
            var stroke = ((SolidColorBrush)hub.FindResource("ControlLine")).Color;
            var surface = ((SolidColorBrush)hub.FindResource("Surface")).Color;
            var pixels = new byte[3 * 3 * 4];
            bool HasOutline(double x, double y)
            {
                image.CopyPixels(new Int32Rect((int)Math.Round(x * scale) - 1, (int)Math.Round(y * scale) - 1, 3, 3), pixels, 12, 0);
                for (int i = 0; i < pixels.Length; i += 4)
                    if (Math.Abs(pixels[i + 1] - stroke.G) < Math.Abs(pixels[i + 1] - surface.G)) return true;
                return false;
            }
            foreach (var control in controls)
            {
                Rect box = control.TransformToAncestor((Visual)hub.Content).TransformBounds(new Rect(control.RenderSize));
                double x = box.Left + box.Width / 2, y = box.Top + box.Height / 2;
                if (!HasOutline(x, box.Top) || !HasOutline(x, box.Bottom) || !HasOutline(box.Left, y) || !HasOutline(box.Right, y))
                    throw new Exception($"Missing outline on {control.Name} at {scale:P0} in {box}");
            }
        }

        private static void VerifyScrolling(ScrollViewer viewer)
        {
            var scrollbar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
            var track = (Track)scrollbar.Template.FindName("PART_Track", scrollbar);
            var thumb = track.Thumb;
            var handle = (Border)thumb.Template.FindName("Handle", thumb);
            var body = (FrameworkElement)viewer.Content;
            var gap = handle.TranslatePoint(new Point(), viewer).X - body.ActualWidth;
            Check(gap >= 6 && handle.ActualWidth <= 5 && thumb.ActualWidth >= 13, viewer.Name + " scroll spacing and drag target");
            ScrollBar.PageDownCommand.Execute(null, track.IncreaseRepeatButton);
            viewer.UpdateLayout();
            Check(viewer.VerticalOffset > 0 && Math.Abs(scrollbar.Value - viewer.VerticalOffset) < 1, viewer.Name + " page down");
            ScrollBar.PageUpCommand.Execute(null, track.DecreaseRepeatButton);
            viewer.UpdateLayout();
            Check(viewer.VerticalOffset == 0, viewer.Name + " page up");
        }

        private static void SettingsAtScale(Hub hub, string theme)
        {
            foreach (int percent in new[] { 100, 125, 150, 175 })
            {
                var scale = percent / 100d;
                hub.Configuration.ScrollToTop();
                var top = Render(hub, theme + "Controls" + percent, 1076, 648, scale);
                VerifyOutlines(hub, top, hub.ShortcutMenu, hub.Input, hub.Test);
                if (percent == 125)
                {
                    VerifyScrolling(hub.Configuration);
                    hub.Configuration.ScrollToVerticalOffset(310);
                    var middle = Render(hub, theme + "Scrolled" + percent, 1076, 648, scale);
                    VerifyOutlines(hub, middle, hub.Position, hub.Keep);
                }
                hub.Configuration.ScrollToEnd();
                var bottom = Render(hub, theme + "Engine" + percent, 1076, 648, scale);
                VerifyOutlines(hub, bottom, hub.Keep, hub.Clear, hub.Models, hub.Retry);
                Check(VisualTreeHelper.GetDpi(hub.Retry).DpiScaleX == scale, $"{theme} control edges at {percent}%");
            }
            var wide = Render(hub, theme + "Wide", 1344, 1420);
            VerifyOutlines(hub, wide, hub.Position, hub.Keep, hub.Clear, hub.Retry);
            Check(hub.Configuration.ComputedVerticalScrollBarVisibility == Visibility.Collapsed, theme + " hides scrollbar when everything fits");
        }

        private static void Segments()
        {
            Func<byte[],CancellationToken,Task<string>> decode = (wave, token) =>
            {
                if (BitConverter.ToInt32(wave,40) != wave.Length - 44 || wave.Length > 384044)
                    throw new Exception("Unexpected segment length");
                return Task.FromResult("test");
            };
            using (var buffer = new MemoryStream())
            using (var session = new SpeechSession(decode))
            using (var cancelled = new SpeechSession(decode))
            {
                var voice = Enumerable.Repeat((byte)9, 32000).ToArray();
                var silence = new byte[16000];
                buffer.Position = 44;
                for (int i = 0; i < 20; ++i)
                {
                    for (int j = 0; j < 5; ++j) buffer.Write(voice,0,voice.Length);
                    buffer.Write(silence,0,silence.Length);
                    session.Offer(buffer);
                }
                Check(session.Chunks == 20, "queued chunks during capture");
                Check(session.FinishAsync(buffer.ToArray()).GetAwaiter().GetResult().Split(' ').Length == 20, "preserve intentional repetition across pauses");
                cancelled.Cancel();
                cancelled.Offer(buffer);
                Check(cancelled.FinishAsync(buffer.ToArray()).Result == "", "cancel prevents delivery");
            }
            using (var buffer = new MemoryStream())
            using (var session = new SpeechSession(decode))
            {
                // A loud first segment followed by a pause, then speech below the pause threshold.
                buffer.Position = 44;
                var voice = Enumerable.Repeat((byte)100, 5 * 32000).ToArray();
                buffer.Write(voice, 0, voice.Length);
                buffer.Write(new byte[16000], 0, 16000);
                var quiet = Enumerable.Repeat((byte)1, 32000).ToArray();
                buffer.Write(quiet, 0, quiet.Length);
                session.Offer(buffer);
                Check(session.FinishAsync(buffer.ToArray()).Result == "test test", "keep a quiet final segment after a loud one");
            }
            var started = new TaskCompletionSource<bool>();
            var waiting = new TaskCompletionSource<string>();
            using (var session = new SpeechSession((wave, token) =>
            {
                token.Register(() => waiting.TrySetCanceled());
                started.SetResult(true);
                return waiting.Task;
            }))
            {
                var result = session.FinishAsync(new byte[32044]);
                Check(started.Task.Wait(3000), "recognition started");
                session.Cancel();
                Check(session.DrainAsync().Wait(3000) && waiting.Task.IsCanceled &&
                    (result.IsCanceled || result.Result == ""), "cancel interrupts active recognition and suppresses delivery");
            }
            Check(SpeechSession.Join("Pay $500", "$500 today", true) == "Pay $500 today" &&
                SpeechSession.Join("Balance -20", "-20 dollars", true) == "Balance -20 dollars" &&
                SpeechSession.Join("Say (hello", "(hello)", true) == "Say (hello)", "overlap preserves a single symbol prefix");
            Check(SpeechSession.Join("Bring the new plans.", "New plans tomorrow.", true) == "Bring the New plans tomorrow.", "remove repeated boundary words");
            Check(SpeechSession.Join("Meet at the café", "café tomorrow.", true) == "Meet at the café tomorrow.",
                "overlap keeps accented words");
            Check(SpeechSession.Join("I read books", "book reviews", true) == "I read books book reviews",
                "distinct word endings survive overlap");
        }

        private static void EnglishFormatting()
        {
            var prefs = new Preferences();
            const string input = "My mobile phone is next to the chair.";
            Check(prefs.Format(input) == input, "English text needs no automatic formatting");
            prefs.Dictionary.Add(new Phrase { Spoken = "mobile phone", Written = "iPhone" });
            prefs.Dictionary.Add(new Phrase { Spoken = "user", Written = "person" });
            prefs.Snippets.Add(new Phrase { Spoken = "my address", Written = "Dhaka 1212" });
            Check(prefs.Format("My mobile phone") == "My iPhone" &&
                prefs.Format("My address.") == "Dhaka 1212", "English dictionary and literal snippets");
            const string addresses = "user@example.com https://example.com/api/v1/windows www.example.com/api example.org/api";
            Check(prefs.Format(addresses) == addresses && prefs.Format("user") == "person",
                "leave email addresses and URLs intact");
            Check(SpeechModel.Options.Select(m => m.Id).SequenceEqual(new[] { "turbo", "small", "base" }),
                "three English speech models available");
        }

        private static void StorageChecks(string folder)
        {
            string settings = Path.Combine(folder, "settings.json");
            foreach (string retired in new[] { @"""Banglish"":true", @"""Language"":1", @"""Language"":2" })
            {
                File.WriteAllText(settings, @"{""Shortcut"":""Ctrl + Alt + Space"",""ModelId"":""small"",
                    ""LanguageShortcut"":""Ctrl + Shift + L"",""SaveHistory"":false,""Dark"":true,
                    ""Dictionary"":[{""Spoken"":""my company"",""Written"":""Acme""}],
                    ""Snippets"":[{""Spoken"":""sign off"",""Written"":""Best wishes""}],"+retired+"}");
                var upgraded = Preferences.Load(folder);
                Check(upgraded.RecoveredTo == null && upgraded.Shortcut == "Ctrl + Alt + Space" &&
                    upgraded.ModelId == "small" && !upgraded.SaveHistory && upgraded.Dark &&
                    upgraded.Format("my company") == "Acme" && upgraded.Format("Sign off.") == "Best wishes",
                    "older settings retain shortcuts, English profile, privacy and custom phrases");
                upgraded.Save(folder);
                string saved = File.ReadAllText(settings);
                Check(!saved.Contains("\"Language\"") && !saved.Contains("\"LanguageShortcut\"") &&
                    !saved.Contains("\"Banglish\""), "settings save only supported preferences");
            }
            File.WriteAllText(settings, "{");
            var recovered = Preferences.Load(folder);
            Check(File.ReadAllText(Path.Combine(recovered.RecoveredTo, "settings.json")) == "{" &&
                !recovered.SaveHistory && !recovered.SaveAudio && !Preferences.Load(folder).SaveHistory,
                "back up invalid preferences and keep history off after restart");
            File.WriteAllText(settings, @"{""RetentionDays"":""invalid""}");
            Check(Preferences.Load(folder).RecoveredTo != null, "recover from invalid numeric preferences");
            File.WriteAllText(settings, @"{""RetentionDays"":2147483647,""Alignment"":-9,""SaveHistory"":false,""SaveAudio"":true}");
            var safe = Preferences.Load(folder);
            Check(safe.Alignment == 1 && safe.RetentionDays == 0 && !safe.SaveAudio, "validate out-of-range preferences");
            using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { Preferences.Load(folder); throw new Exception("Locked settings were reset"); }
                catch (IOException) { Check(File.Exists(settings), "leave temporarily locked settings in place"); }
            }
            File.WriteAllText(settings, @"{""Dictionary"":[null,{""Spoken"":""echo"",""Written"":""old""},
                {""Spoken"":""Echo"",""Written"":""Echo""}],""Snippets"":[{}]}");
            Check(Preferences.Load(folder).Format("echo") == "Echo", "ignore incomplete and duplicate phrases");
            string path = Path.Combine(folder, "history.sqlite");
            File.WriteAllText(path, "damaged history");
            using (var db = new HistoryStore(folder))
            {
                Check(File.ReadAllText(Path.Combine(db.RecoveredTo, "history.sqlite")) == "damaged history" &&
                    db.Totals().Count == 0, "preserve damaged database and open a fresh history");
                var item = new Dictation { Time = DateTime.Now, Source = "Café", Text = "চেয়ার" };
                db.Add(item, null);
                db.Add(new Dictation { Time = DateTime.Now, Source = "Other", Text = "Newest" }, null);
                Check(db.Find("চেয়ার", DateTime.MinValue, 1).Single().Id == item.Id &&
                    db.Find("CAFE\u0301", DateTime.MinValue, 1).Single().Id == item.Id &&
                    db.Find("", DateTime.MinValue, 0).Count == 0, "normalize Unicode search before limiting matches");
            }
            using (var db = new HistoryStore(folder))
                Check(db.RecoveredTo == null && db.Totals().Count == 2, "reopen recovered database without further resets");
            var model = SpeechModel.Base;
            Directory.CreateDirectory(Path.Combine(folder, "models"));
            using (var file = File.Create(model.Location(folder))) file.SetLength(model.Bytes);
            Check(!model.Available(folder), "reject corrupt model with the expected length");
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                Gestures();
                Segments();
                EnglishFormatting();
                string folder = Path.Combine(Path.GetTempPath(), "PhraseNow-check-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                StorageChecks(Directory.CreateDirectory(Path.Combine(folder, "storage")).FullName);
                var app = new App();
                app.InitializeComponent();
                app.ConfigureForChecks(folder);
                using (app.Engine)
                using (var db = app.History)
                {
                    app.Settings.Dictionary.Add(new Phrase { Spoken = "whisper", Written = "Whisper" });
                    app.Settings.Snippets.Add(new Phrase { Spoken = "my signature", Written = "Best wishes" });
                    Check(app.Settings.Format("Hello whisper, whispering.") == "Hello Whisper, whispering.", "whole word replacement");
                    Check(app.Settings.Format("My signature!") == "Best wishes" && app.Settings.Format("Show my signature.") == "Show my signature.", "standalone snippet");
                    var early = new Dictation { Time = DateTime.Today.AddDays(-40), Source = "Test", Text = "Old", Milliseconds = 900 };
                    db.Add(early, null);
                    db.Prune(30);
                    Check(db.Totals().Count == 0, "history retention");
                    var entry = new Dictation { Time = DateTime.Now, Source = "Editor", Text = "It’s local 中文", Milliseconds = 1500 };
                    db.Add(entry, new byte[] { 1, 2, 3 });
                    Check(db.Totals().Words == 3 && db.Totals().Wpm == 120 && db.Recording(entry.Id).Length == 3, "totals and optional recording");
                    Check(db.Find("LOCAL", DateTime.MinValue, -1).Single().Text == entry.Text, "Unicode storage and case insensitive filter");
                    db.Delete(entry.Id);
                    Check(db.Totals().Count == 0, "delete");
                    var hub = new Hub(app);
                    Check(app.ExpiresWhileIdle(hub), "expire stored audio and text while idle with history off");
                    Check(app.BlocksModelChangesDuringSpeech(hub), "model selection locked through recording and final transcription");
                    Render(hub, "Empty");
                    foreach (var text in new [] { "Can we meet at the office?", "Let’s move the review to Thursday morning.", "I'll share the draft as soon as I get back.", "Could you send over the updated schedule?" })
                    {
                        app.Latest = new Dictation { Time = DateTime.Now, Source = "Editor", Text = text, Milliseconds = 3780 };
                        db.Add(app.Latest, null);
                    }
                    hub.RefreshHistory();
                    Render(hub, "Overview");
                    Render(hub, "Overview125", 1076, 648, 1.25);
                    Render(hub, "Compact", 489, 530);
                    VerifyScrolling(hub.Overview);
                    hub.Navigate(1);
                    hub.Search.Text = "Thursday";
                    Check(hub.Results.Items.Count == 1, "search in History");
                    hub.Search.Clear();
                    hub.Results.SelectedIndex = 0;
                    Render(hub, "History");
                    Render(hub, "HistoryCompact", 493, 448, 1.25);
                    hub.Navigate(2);
                    Render(hub, "Dictionary");
                    hub.Navigate(3);
                    Render(hub, "Snippets");
                    hub.Navigate(4);
                    Render(hub, "Settings", 1040, 900);
                    SettingsAtScale(hub, "Light");
                    app.Settings.Dark = true;
                    var dark = new Hub(app);
                    Render(dark, "Dark");
                    dark.Navigate(4);
                    Render(dark, "SettingsCompact", 490, 540);
                    SettingsAtScale(dark, "Dark");
                    Check(dark.Models.Items.Count == 3 && dark.Models.SelectedItem == app.Engine.Model &&
                        dark.Models.Visibility == Visibility.Visible, "English model selector always available");
                    var legacy = new Dictation { Time = DateTime.Now, Source = "Editor", Text = "আমার mobile phoneটা", Milliseconds = 1700 };
                    db.Add(legacy,null);
                    Check(db.Find("আমার", DateTime.MinValue, 1).Single().Text == legacy.Text, "older Unicode entries survive history and search");
                    db.Clear();
                    Check(db.Totals().Count == 0, "clear history");
                    Console.WriteLine("Rendered UI to " + AppDomain.CurrentDomain.BaseDirectory);
                }
                Directory.Delete(folder, true);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
