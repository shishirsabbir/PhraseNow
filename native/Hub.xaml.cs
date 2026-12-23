using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PhraseNow
{
    public partial class Hub : Window
    {
        private static readonly string[] Titles = { "Overview", "History", "Dictionary", "Snippets", "Settings" };
        private static readonly int[] Retention = Preferences.RetentionChoices;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private readonly App app;
        private readonly Button[] buttons;
        private readonly DispatcherTimer testTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private Microphone testMic;
        private DateTime testUntil;
        private SoundPlayer player;
        private MemoryStream playback;
        private Phrase editing;
        private int page;
        private bool changing = true;
        private bool viewing;
        private bool narrow;
        private string caps;
        private CancellationTokenSource modelTransfer;
        private List<Phrase> Entries => page == 2 ? app.Settings.Dictionary : app.Settings.Snippets;
        private Dictation Selected => Results.SelectedItem as Dictation;
        internal bool Testing => testMic != null;
        private bool CanChangeModel => !app.Recording && !app.Processing && !Testing && !app.Loading && !app.Exiting && modelTransfer == null;
        private static Visibility ShowIf(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

        internal Hub(App application)
        {
            app = application;
            InitializeComponent();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height * .94);
            buttons = Navigation.Children.Cast<Button>().Concat(new[] { SettingsNav }).ToArray();
            var settings = app.Settings;
            ShortcutMenu.ItemsSource = Shortcut.Options;
            ShortcutMenu.SelectedItem = app.Binding;
            Position.ItemsSource = new[] { "Bottom left", "Bottom center", "Bottom right" };
            Position.SelectedIndex = settings.Alignment;
            Range.ItemsSource = new[] { "All dates", "Today", "Last 7 days", "Last 30 days" };
            Range.SelectedIndex = 0;
            Keep.ItemsSource = new[] { "Until I clear it", "30 days", "90 days" };
            Keep.SelectedIndex = Array.IndexOf(Retention, settings.RetentionDays);
            Dark.IsChecked = settings.Dark;
            ShowBar.IsChecked = settings.ShowBar;
            SaveHistory.IsChecked = settings.SaveHistory;
            SaveAudio.IsChecked = settings.SaveAudio;
            SaveAudio.IsEnabled = settings.SaveHistory;
            Fast.IsChecked = settings.FastPaste;
            Models.ItemsSource = SpeechModel.Options;
            Models.SelectedItem = app.Engine.Model;
            try { Launch.IsChecked = Registry.GetValue("HKEY_CURRENT_USER\\" + RunKey, Product.InstallationId, null) != null; }
            catch { Launch.IsEnabled = false; }
            SourceInitialized += (_, __) => Theme();
            testTimer.Tick += (_, __) =>
            {
                if (testMic != null) Level.Value = testMic.ReadLevel();
                if (DateTime.UtcNow >= testUntil) StopTest();
            };
            Closed += (_, __) => { modelTransfer?.Cancel(); StopTest(); StopPlayer(); };
            StateChanged += (_, __) => { if (WindowState == WindowState.Minimized) StopTest(); };
            Activated += (_, __) =>
            {
                if (page == 0)
                {
                    Subtitle.Text = DateTime.Today.ToString("dddd, MMMM d");
                    RefreshHistory();
                }
                else if (page == 1) LoadResults(Selected?.Id);
            };
            Theme();
            changing = false;
            Navigate(0);
        }

        private void WindowClosing(object sender, CancelEventArgs e)
        {
            if (app.Exiting) return;
            e.Cancel = true;
            StopTest();
            StopPlayer();
            Hide();
        }

        private void Theme()
        {
            bool dark = app.Settings.Dark;
            string[] names = { "Canvas", "Surface", "Ink", "Soft", "Line", "Tint", "Accent", "Danger", "ControlLine" };
            string[] palette = dark ?
                new[] { "#101522", "#192133", "#F0F4FF", "#B0BFD7", "#2D3950", "#233963", "#99B7FF", "#FF98A6", "#485A77" } :
                new[] { "#F6F8FD", "#FFFFFF", "#18233D", "#596987", "#DFE5F0", "#E8EFFF", "#3256D9", "#BD3649", "#C9D4E7" };
            for (int i = 0; i < names.Length; i++)
                app.Resources[names[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette[i]));
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int enabled = dark ? 1 : 0;
            if (hwnd != IntPtr.Zero) DwmSetWindowAttribute(hwnd, 20, ref enabled, 4);
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int option, ref int value, int size);
        private void NavClick(object sender, RoutedEventArgs e) => Navigate(int.Parse((string)((Button)sender).Tag));

        internal void Navigate(int index)
        {
            if (index != 4) StopTest();
            if (index != 1) StopPlayer();
            page = index;
            for (int i = 0; i < buttons.Length; ++i)
            {
                buttons[i].SetResourceReference(ForegroundProperty, i == page ? "Accent" : "Soft");
                if (i == page) buttons[i].SetResourceReference(BackgroundProperty, "Tint");
                else buttons[i].Background = Brushes.Transparent;
            }
            PageTitle.Text = Titles[page];
            Overview.Visibility = ShowIf(page == 0);
            Setup.Visibility = ShowIf(page == 0 && (ActualWidth == 0 || ActualWidth >= 620));
            HistoryPage.Visibility = Export.Visibility = ShowIf(page == 1);
            Library.Visibility = Add.Visibility = ShowIf(page == 2 || page == 3);
            Configuration.Visibility = ShowIf(page == 4);
            UpdateStatus();
            switch (page)
            {
                case 0:
                    Subtitle.Text = DateTime.Today.ToString("dddd, MMMM d");
                    RefreshHistory();
                    Overview.ScrollToTop();
                    break;
                case 1:
                    viewing = false;
                    LoadResults();
                    break;
                case 2:
                case 3:
                    Subtitle.Text = page == 2 ? "Set the spelling of names and phrases." : "Speak a short phrase to insert longer text.";
                    Editor.Visibility = Visibility.Collapsed;
                    RefreshPhrases();
                    break;
                case 4:
                    Subtitle.Text = "Manage dictation on this PC.";
                    RefreshInputs(null, EventArgs.Empty);
                    Configuration.ScrollToTop();
                    break;
            }
        }

        private void ResizeLayout(object sender, SizeChangedEventArgs args) => Fit(ActualWidth, ActualHeight);
        internal void Fit(double width, double height)
        {
            if (buttons == null) return;
            bool slim = width < 845;
            Setup.Visibility = ShowIf(page == 0 && width >= 620);
            Rail.Width = new GridLength(slim ? 64 : 199);
            EngineBox.Visibility = ShowIf(!slim && height > 535);
            Brand.Visibility = ShowIf(!slim);
            foreach (var button in buttons) ((StackPanel)button.Content).Children[1].Visibility = ShowIf(!slim);
            MainArea.Margin = width < 680 ? new Thickness(15,14,21,12) : new Thickness(28,22,28,18);
            Hero.Margin = width < 680 ? new Thickness(17,17,13,17) : new Thickness(26,23,26,23);
            HeroWave.Visibility = ShowIf(width >= (slim ? 755 : 910));
            KeyCaps.Visibility = ShowIf(width >= 660);
            Metric0.Visibility = Metric1.Visibility = Metric2.Visibility = ShowIf(width >= 625);
            bool previouslyNarrow = narrow;
            narrow = width < 810;
            if (narrow != previouslyNarrow && page == 1 && !viewing)
                Results.SelectedIndex = narrow || Results.Items.Count == 0 ? -1 : 0;
            LayoutResults();
        }

        internal void UpdateStatus()
        {
            bool busy = app.Recording || app.Processing;
            string key = app.Settings.Shortcut;
            string gesture = $"Hold {app.Binding.ModifierText} and tap {app.Binding.Trigger} twice for hands-free dictation.";
            if (caps != key)
            {
                caps = key;
                KeyCaps.Children.Clear();
                foreach (var part in key.Split(new[] { " + " }, StringSplitOptions.None))
                {
                    if (KeyCaps.Children.Count != 0)
                        KeyCaps.Children.Add(new TextBlock { Text = "+", Foreground = Brushes.White, Margin = new Thickness(6,0,6,0), VerticalAlignment = VerticalAlignment.Center });
                    KeyCaps.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(34,255,255,255)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(115,255,255,255)),
                        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(9,4,9,5),
                        Child = new TextBlock { Text = part, Foreground = Brushes.White, FontSize = 13 }
                    });
                }
            }
            Backend.Text = app.Ready ? $"{app.Engine.Backend} · Ready" : app.Loading ? "Loading…" : "Offline";
            Health.Fill = app.Ready ? Brushes.MediumSeaGreen : Brushes.Orange;
            Device.Text = app.Ready ? $"{app.Engine.Backend}  ·  {app.Engine.Device}" +
                (app.Engine.GpuError == null ? "" : "\nGPU unavailable. Using the CPU.") : app.Error ?? "Loading the local model…";
            CurrentModel.Text = $"Whisper {app.Engine.Model.Name}   ·   English";
            Timings.Text = app.LastTiming;
            Timings.Visibility = ShowIf(app.LastTiming != null);
            RefreshModel();
            Retry.IsEnabled = !busy && !app.Loading && modelTransfer == null;
            Retry.Content = app.Loading ? "Loading…" : "Reload engine";
            RetryKey.Visibility = ShowIf(!app.Registered);
            KeyInstructions.Text = app.Registered ? $"Hold to talk. {gesture}" : $"{key} is in use. Free it in the other app and retry, or choose another shortcut.";
            Alert.Visibility = ShowIf(page != 4 && (!app.Registered || app.Error != null));
            AlertText.Text = app.Error != null ? "The local engine needs attention." : $"{key} is in use by another app.";
            HeroTitle.Text = app.Processing ? "Transcribing…" : app.Recording ? app.HandsFree ? "Listening hands-free" : "Listening…" :
                "Dictate in any app";
            Hint.Text = app.Processing ? "Converting speech to text on your PC." :
                app.Recording ? app.HandsFree ? $"Click the check mark or press {key} to finish." : "Release your shortcut to insert the text." :
                app.Registered ? $"Hold {key} to speak. Release to insert.\n{gesture}" : "Click the floating bar to dictate into the focused app.";
            RecordText.Text = app.Recording ? "Finish dictation" : app.Processing ? "Cancel" : app.Loading ? "Loading model…" : "Start dictation";
            Record.IsEnabled = app.Ready && !Testing;
            ShortcutMenu.IsEnabled = RetryKey.IsEnabled = !busy;
            Input.IsEnabled = !busy && !Testing;
            Test.IsEnabled = !busy;
            CopyLatest.Visibility = ShowIf(app.Latest != null);
            if (!app.Recording) HeroWave.Rest();
        }

        private void RecordClick(object sender, RoutedEventArgs e)
        {
            if (app.Recording) app.FinishRecording();
            else if (app.Processing) app.CancelRecording();
            else app.StartRecording(true, false);
        }

        internal void RefreshHistory()
        {
            try
            {
                var totals = app.History.Totals();
                Count.Text = totals.Count.ToString("N0");
                Words.Text = totals.Words.ToString("N0");
                Pace.Text = totals.Wpm.ToString("N0");
                Recent.ItemsSource = app.History.Find("", DateTime.MinValue, 4);
                Empty.Visibility = ShowIf(totals.Count == 0);
                EmptyTitle.Text = app.Settings.SaveHistory ? "Your first dictation will appear here" : "History is off";
                EmptyHint.Text = app.Settings.SaveHistory ? "Focus a text field, then hold your shortcut and speak." : "Use Copy latest to retrieve your most recent text.";
                CopyLatest.Visibility = ShowIf(app.Latest != null);
                if (page == 1) LoadResults(Selected?.Id);
            }
            catch (Exception ex) { Warn("Couldn’t read local history.\n" + ex.Message); }
        }

        private void FilterChanged(object sender, RoutedEventArgs e)
        {
            if (changing) return;
            viewing = false;
            LoadResults();
        }

        private void LoadResults(long? select = null)
        {
            DateTime since = Range.SelectedIndex == 1 ? DateTime.Today :
                Range.SelectedIndex == 2 ? DateTime.Today.AddDays(-6) : Range.SelectedIndex == 3 ? DateTime.Today.AddDays(-29) : DateTime.MinValue;
            SearchHint.Visibility = ShowIf(Search.Text.Length == 0);
            var items = app.History.Find(Search.Text, since, -1);
            Subtitle.Text = items.Count == 1 ? "1 dictation" : $"{items.Count:N0} dictations";
            Export.IsEnabled = items.Count > 0;
            NoResults.Visibility = ShowIf(items.Count == 0);
            changing = true;
            Results.ItemsSource = items;
            Results.SelectedItem = items.FirstOrDefault(d => d.Id == select) ?? (narrow && !viewing ? null : items.FirstOrDefault());
            changing = false;
            ShowDetails();
            if (Selected != null) Results.ScrollIntoView(Selected);
        }

        private void LayoutResults()
        {
            bool show = Selected != null && (!narrow || viewing);
            ResultsPanel.Visibility = ShowIf(!narrow || !show);
            Detail.Visibility = ShowIf(show);
            Detail.Margin = new Thickness(narrow ? 0 : 14,0,0,0);
            ResultColumn.Width = new GridLength(narrow && show ? 0 : .9, GridUnitType.Star);
            DetailColumn.Width = new GridLength(show ? 1 : 0, GridUnitType.Star);
            Back.Visibility = ShowIf(narrow);
        }

        private void ShowDetails()
        {
            StopPlayer();
            LayoutResults();
            DetailDate.Text = Selected?.Time.ToString("D");
            Caption.Text = Selected?.Caption;
            Transcript.Text = Selected?.Text ?? "";
            Transcript.ScrollToHome();
            Listen.Visibility = ShowIf(Selected?.HasAudio == true);
        }

        private void SelectResult(object sender, SelectionChangedEventArgs e)
        {
            if (changing) return;
            viewing = Selected != null;
            ShowDetails();
        }
        private void ViewResult(object sender, MouseButtonEventArgs e) => SelectResult(sender, null);
        private void BackToResults(object sender, RoutedEventArgs e) => Results.SelectedItem = null;

        private void OpenRecent(object sender, RoutedEventArgs e)
        {
            var entry = (Dictation)((Button)sender).DataContext;
            changing = true;
            Search.Clear();
            Range.SelectedIndex = 0;
            changing = false;
            Navigate(1);
            viewing = true;
            LoadResults(entry.Id);
        }
        private void CopyLatestClick(object sender, RoutedEventArgs e) => app.Copy(app.Latest?.Text);
        private void CopyRecent(object sender, RoutedEventArgs e) => app.Copy(((Dictation)((Button)sender).DataContext).Text);
        private void CopyDetail(object sender, RoutedEventArgs e) => app.Copy(Selected?.Text);

        private void Delete(object sender, RoutedEventArgs e)
        {
            var item = Selected;
            if (item == null || !Confirm("Delete this dictation and its saved audio?")) return;
            try
            {
                app.History.Delete(item.Id);
                if (app.Latest?.Id == item.Id) app.Latest = app.History.Find("", DateTime.MinValue, 1).FirstOrDefault();
                viewing = false;
                RefreshHistory();
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private void ExportHistory(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog { Filter = "Text file|*.txt", FileName = $"PhraseNow {DateTime.Today:yyyy-MM-dd}.txt" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllLines(dialog.FileName, Results.Items.Cast<Dictation>().Select(d => $"{d.Time:g}   {d.Source}\r\n{d.Text}\r\n"));
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private void Play(object sender, RoutedEventArgs e)
        {
            if (player != null) { StopPlayer(); return; }
            if (Selected == null || app.Recording) return;
            try
            {
                playback = new MemoryStream(app.History.Recording(Selected.Id));
                player = new SoundPlayer(playback);
                player.Play();
                Listen.Content = "Stop audio";
                playbackTimer.Interval = TimeSpan.FromMilliseconds(Selected.Milliseconds + 150);
                playbackTimer.Tick += EndPlayback;
                playbackTimer.Start();
            }
            catch (Exception ex) { StopPlayer(); Warn(ex.Message); }
        }
        private readonly DispatcherTimer playbackTimer = new DispatcherTimer();
        private void EndPlayback(object sender, EventArgs e) => StopPlayer();
        internal void StopPlayer()
        {
            playbackTimer.Stop();
            playbackTimer.Tick -= EndPlayback;
            player?.Stop();
            player?.Dispose();
            player = null;
            playback?.Dispose();
            playback = null;
            Listen.Content = "Play audio";
        }

        private void RefreshPhrases()
        {
            Phrases.ItemsSource = Entries.OrderBy(p => p.Spoken).ToList();
            LibraryHint.Visibility = ShowIf(Entries.Count == 0);
            LibraryHint.Text = page == 2 ? "Add a word or name to correct its spelling automatically." :
                "Add a phrase to expand when spoken on its own.";
        }

        private void AddPhrase(object sender, RoutedEventArgs e) => Edit(null);
        private void EditPhrase(object sender, RoutedEventArgs e) => Edit((Phrase)((Button)sender).DataContext);
        private void Edit(Phrase entry)
        {
            editing = entry;
            Spoken.Text = entry?.Spoken ?? "";
            Written.Text = entry?.Written ?? "";
            Editor.Visibility = Visibility.Visible;
            Written.AcceptsReturn = page == 3;
            Spoken.Focus();
        }
        private void CloseEditor(object sender, RoutedEventArgs e) => Editor.Visibility = Visibility.Collapsed;
        private void RemovePhrase(object sender, RoutedEventArgs e)
        {
            var entry = (Phrase)((Button)sender).DataContext;
            if (!Confirm($"Remove “{entry.Spoken}”?")) return;
            Entries.Remove(entry);
            if (editing == entry) CloseEditor(null, null);
            Save();
            RefreshPhrases();
        }
        private void SavePhrase(object sender, RoutedEventArgs e)
        {
            string trigger = Spoken.Text.Trim();
            if (page == 3) trigger = trigger.TrimEnd('.', '?', '!', '।').Trim();
            string replacement = Written.Text.Trim();
            if (trigger.Length == 0 || replacement.Length == 0) { Warn("Fill in both fields."); return; }
            if (Entries.Any(p => p != editing && p.Spoken.Normalize().Equals(trigger.Normalize(), StringComparison.OrdinalIgnoreCase)))
            {
                Warn("That phrase already has a replacement.");
                return;
            }
            if (editing == null) { editing = new Phrase(); Entries.Add(editing); }
            editing.Spoken = trigger;
            editing.Written = replacement;
            Save();
            RefreshPhrases();
            CloseEditor(null, null);
        }

        private void ChangeOption(object sender, RoutedEventArgs e)
        {
            if (changing) return;
            var settings = app.Settings;
            settings.ShowBar = ShowBar.IsChecked == true;
            settings.Alignment = Position.SelectedIndex;
            settings.Dark = Dark.IsChecked == true;
            settings.FastPaste = Fast.IsChecked == true;
            settings.SaveHistory = SaveHistory.IsChecked == true;
            SaveAudio.IsEnabled = settings.SaveHistory;
            if (!settings.SaveHistory) SaveAudio.IsChecked = false;
            settings.SaveAudio = SaveAudio.IsChecked == true;
            if (sender == Dark) Theme();
            Save();
            RefreshHistory();
            app.Refresh();
        }

        private void ChangeRetention(object sender, SelectionChangedEventArgs e)
        {
            if (changing || Keep.SelectedIndex < 0) return;
            int days = Retention[Keep.SelectedIndex];
            if (days > 0 && !Confirm($"Permanently delete history and recordings older than {days} days and keep this limit?"))
            {
                changing = true;
                Keep.SelectedIndex = Array.IndexOf(Retention, app.Settings.RetentionDays);
                changing = false;
                return;
            }
            try
            {
                app.History.Prune(days);
                if (days > 0 && app.Latest?.Time < DateTime.Now.AddDays(-days)) app.Latest = null;
                app.Settings.RetentionDays = days;
                Save();
                RefreshHistory();
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private void ClearHistory(object sender, RoutedEventArgs e)
        {
            if (!Confirm("Permanently delete all local transcripts and recordings?")) return;
            try
            {
                app.History.Clear();
                app.Latest = null;
                Results.ItemsSource = null;
                Transcript.Clear();
                RefreshHistory();
            }
            catch (Exception ex) { Warn(ex.Message); }
        }

        private void ChangeShortcut(object sender, SelectionChangedEventArgs e)
        {
            if (changing) return;
            if (!(ShortcutMenu.SelectedItem is Shortcut choice)) return;
            if (!app.BindShortcut(choice))
            {
                changing = true;
                ShortcutMenu.SelectedItem = app.Binding;
                changing = false;
                Warn($"Couldn’t register {choice.Label}. Close the app using it or choose another shortcut.");
            }
            else Save();
            app.Refresh();
        }
        private void RetryShortcut(object sender, RoutedEventArgs e) => ChangeShortcut(sender, null);

        private void RefreshInputs(object sender, EventArgs e)
        {
            changing = true;
            try
            {
                var devices = Microphone.Devices();
                string current = app.Settings.DeviceId;
                if (devices.All(d => d.Id != current))
                    devices.Add(new Microphone.Choice { Id = current, Name = "Disconnected input" });
                Input.ItemsSource = devices;
                Input.SelectedItem = devices.First(d => d.Id == current);
            }
            catch (Exception ex) { Warn("Unable to list microphones.\n" + ex.Message); }
            finally { changing = false; }
        }
        private void ChangeInput(object sender, SelectionChangedEventArgs e)
        {
            if (changing || !(Input.SelectedItem is Microphone.Choice choice)) return;
            app.Settings.DeviceId = choice.Id;
            Save();
        }

        private async void TestInput(object sender, RoutedEventArgs e)
        {
            if (Testing) { StopTest(); return; }
            if (app.Recording || app.Processing) return;
            testMic = new Microphone(app.Settings.DeviceId, true);
            testUntil = DateTime.UtcNow.AddSeconds(6);
            Level.Visibility = Visibility.Visible;
            Test.Content = "Stop test";
            UpdateStatus();
            testTimer.Start();
            try { await testMic.Completion; }
            catch (Exception) { if (IsVisible) Warn("Couldn’t open the microphone. Check the input and Windows microphone permissions."); }
            finally
            {
                testTimer.Stop();
                testMic = null;
                Test.Content = "Test input";
                Level.Visibility = Visibility.Collapsed;
                UpdateStatus();
            }
        }
        internal void StopTest()
        {
            testTimer.Stop();
            testMic?.Stop();
        }

        private void ChangeLaunch(object sender, RoutedEventArgs e)
        {
            try
            {
                using (var registry = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (Launch.IsChecked == true)
                        registry.SetValue(Product.InstallationId, "\"" + Assembly.GetExecutingAssembly().Location + "\" --tray");
                    else registry.DeleteValue(Product.InstallationId, false);
                }
            }
            catch (Exception ex)
            {
                Launch.IsChecked = Launch.IsChecked != true;
                Warn(ex.Message);
            }
        }
        private void Save()
        {
            try { app.Settings.Save(); }
            catch (Exception ex) { Warn("Couldn’t save your settings.\n" + ex.Message); }
        }
        private void ModelSelected(object sender, SelectionChangedEventArgs e) => RefreshModel();
        private void RefreshModel()
        {
            if (!(Models.SelectedItem is SpeechModel model)) return;
            Models.IsEnabled = CanChangeModel;
            ApplyModel.IsEnabled = modelTransfer != null ? !modelTransfer.IsCancellationRequested : Models.IsEnabled;
            if (modelTransfer != null) return;
            bool installed = model.Available(LocalEngine.Home);
            ModelInfo.Text = installed ? "Stored on this PC. Works offline." : "This model needs a one-time download.";
            ApplyModel.Visibility = ShowIf(model != app.Engine.Model || !installed);
            ApplyModel.Content = installed ? "Use model" : "Download and use";
        }

        private async void UseModel(object sender, RoutedEventArgs e)
        {
            if (modelTransfer != null)
            {
                modelTransfer.Cancel();
                ApplyModel.IsEnabled = false;
                ModelInfo.Text = "Cancelling…";
                return;
            }
            if (!(Models.SelectedItem is SpeechModel model) || !CanChangeModel) return;
            modelTransfer = new CancellationTokenSource();
            var token = modelTransfer.Token;
            ApplyModel.Content = "Cancel";
            UpdateStatus();
            ModelInfo.Text = "Verifying model…";
            string error = null;
            try
            {
                int last = -1;
                var progress = new Progress<int>(percent =>
                {
                    if (modelTransfer?.Token == token && !token.IsCancellationRequested && !app.Loading)
                        ModelInfo.Text = $"Downloading {model.Name}   ·   {percent}%";
                });
                await Task.Run(async () =>
                {
                    if (model.Available(LocalEngine.Home)) return;
                    await Assets.FetchAsync(model.Url, model.Location(LocalEngine.Home), model.Hash, model.Bytes,
                        (bytes,total) =>
                        {
                            int percent = (int)(100 * bytes / model.Bytes);
                            if (last != percent) ((IProgress<int>)progress).Report(last = percent);
                        }, token);
                }, token);
                if (app.Exiting || token.IsCancellationRequested || app.Recording || app.Processing) return;
                ModelInfo.Text = "Loading " + model.Name + "…";
                if (await app.LoadEngineAsync(model, token: token))
                {
                    model.SaveInstalledChoice(LocalEngine.Home);
                    app.Settings.ModelId = model.Id;
                    Save();
                }
            }
            catch (Exception ex) { if (!token.IsCancellationRequested) error = "Model unavailable. " + ex.Message; }
            finally
            {
                modelTransfer.Dispose();
                modelTransfer = null;
                if (token.IsCancellationRequested) Models.SelectedItem = app.Engine.Model;
                UpdateStatus();
                if (error != null) ModelInfo.Text = error;
            }
        }

        private void Reload(object sender, RoutedEventArgs e) => app.LoadEngine();
        private void Quit(object sender, RoutedEventArgs e) => app.Quit();
        private void Warn(string message) => MessageBox.Show(this, message, "PhraseNow", MessageBoxButton.OK, MessageBoxImage.Warning);
        private bool Confirm(string message) => MessageBox.Show(this, message, "PhraseNow", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
