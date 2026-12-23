using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PhraseNow
{
    public partial class Wizard : Window
    {
        readonly Deployment deployment;
        readonly bool uninstall;
        Computer pc;
        CancellationTokenSource work;
        bool finished, closed;
        internal Wizard(Deployment plan, bool remove)
        {
            deployment = plan;
            uninstall = remove;
            InitializeComponent();
            Height = Math.Min(Height,SystemParameters.WorkArea.Height-12);
            Width = Math.Min(Width,SystemParameters.WorkArea.Width-12);
            Closed += (_, __) => closed = true;
        }

        private async void CheckMachine(object sender, RoutedEventArgs e)
        {
            if (uninstall)
            {
                Headline.Text = "Remove PhraseNow";
                Caption.Text = "Uninstall the app for this Windows account";
                ProgressCard.Visibility = Help.Visibility = Visibility.Collapsed;
                Result.Visibility = Visibility.Visible;
                ResultTitle.Text = "Uninstall PhraseNow?";
                ResultDetail.Text = "This removes the app, speech models and shortcuts. Your history, audio and settings will stay in your local WhisperDictation folder.\n\nQuit PhraseNow from the tray before continuing.";
                Next.Content = "Uninstall";
                Next.IsEnabled = deployment.Existing;
                if (!deployment.Existing) Error("PhraseNow is already removed.");
                Height = Math.Min(Height,440);
                return;
            }
            try
            {
                var info = await Task.Run(() => { deployment.Inspect(); return Computer.Inspect(); });
                if (closed) return;
                Edition.Text = (deployment.Offline ? "Offline setup" : "Standard setup") + "  ·  " + deployment.Version;
                SystemInfo.Text = info.Platform + "  ·  " + info.Processor;
                Graphics.Text = info.Graphics;
                Audio.Text = info.Audio;
                PathInfo.Text = "Only for you  ·  " + deployment.Target;
                SourceInfo.Text = deployment.Offline ? "Setup includes all speech models and the speech engines. Installation works offline when the Microsoft runtime is already installed." :
                    "Setup includes Lightweight and the CPU engine. Optional models come from Hugging Face and NVIDIA support comes from GitHub. Setup verifies each download before use.";
                Desktop.IsChecked = deployment.Existing ? deployment.DesktopLink : true;
                Cuda.IsEnabled = info.Nvidia;
                string home = Path.Combine(deployment.Target,".local");
                Cuda.IsChecked = info.Nvidia && (deployment.Existing ?
                    Directory.Exists(Path.Combine(home,"cuda")) && !File.Exists(Path.Combine(home,"cpu-only")) :
                    info.VideoMemory >= 1500);
                Profile.ItemsSource = SpeechModel.Options;
                pc = info;
                ProgressCard.Visibility = Visibility.Collapsed;
                Options.Visibility = Visibility.Visible;
                if (deployment.Existing)
                {
                    Headline.Text = "Update or repair PhraseNow";
                    Caption.Text = "Your settings and dictation history will be kept.";
                    Next.Content = "Update or repair";
                }
                Profile.SelectedItem = deployment.Existing ? SpeechModel.Resolve(home) : pc.Recommend(Cuda.IsChecked == true);
                RuntimeDownload.Visibility = pc.NeedsRuntime ? Visibility.Visible : Visibility.Collapsed;
                if (pc.Problem != null) Error(pc.Problem);
            }
            catch (Exception)
            {
                ProgressCard.Visibility = Visibility.Collapsed;
                Error("Setup could not read the installation files or check this PC. Reopen the complete installer.");
            }
        }
        private void ToggleGPU(object sender, RoutedEventArgs e)
        {
            if (pc == null) return;
            Profile.SelectedItem = pc.Recommend(Cuda.IsChecked == true);
            Refresh();
        }
        private void Changed(object sender, SelectionChangedEventArgs e) => Refresh();
        private void Refresh()
        {
            if (pc == null || !(Profile.SelectedItem is SpeechModel model)) return;
            bool gpu = Cuda.IsChecked == true;
            var recommended = pc.Recommend(gpu);
            Advice.Text = recommended.Label + " is recommended for " + (gpu ? "this GPU." : "this CPU.") +
                " You can change models later.";
            long bytes = deployment.Download(model,gpu);
            string data = deployment.Offline ? "All three English models are included." :
                bytes == 0 ? "This choice works without a download." :
                $"Up to {Math.Ceiling(bytes/1e6):N0} MB to download.";
            Details.Text = data + " Setup will time a speech sample on " + (gpu ? "your GPU and try the CPU if needed." : "your CPU. NVIDIA is optional.");
            long needed = deployment.Space(model,gpu), free = deployment.Free;
            Space.Text = $"{Math.Ceiling(needed / 1e6):N0} MB needed during installation  ·  {free / 1e9:N1} GB free";
            Next.IsEnabled = pc.Problem == null && free >= needed;
            Status.Text = pc.NeedsRuntime ? "Runtime required" : pc.Problem != null ? "Unsupported" : free < needed ? "Free up space" : "Ready for setup";
            Status.Foreground = (System.Windows.Media.Brush)FindResource(Next.IsEnabled ? "Accent" : "Danger");
        }

        private void Error(string text)
        {
            Alert.Visibility = Visibility.Visible;
            Problem.Text = text;
            Page.ScrollToTop();
        }

        private async void Proceed(object sender, RoutedEventArgs e)
        {
            if (work != null) return;
            if (finished) { if (uninstall) Close(); else Launch(""); return; }
            if (!uninstall && Cuda.IsChecked == true && !ReviewLicenses(true)) return;
            Alert.Visibility = Options.Visibility = Result.Visibility = Visibility.Collapsed;
            ProgressCard.Visibility = Visibility.Visible;
            Page.ScrollToTop();
            Next.IsEnabled = false;
            Back.IsEnabled = !uninstall;
            Step.Text = uninstall ? "Removing PhraseNow" : "Preparing installation";
            Bar.IsIndeterminate = true;
            Hint.Text = uninstall ? "Keeping your preferences and history." : "Your microphone stays off during setup. The test uses a bundled recording.";
            work = new CancellationTokenSource();
            var token = work.Token;
            try
            {
                if (uninstall)
                {
                    await Task.Run(() => deployment.Remove());
                    Headline.Text = "PhraseNow removed";
                    Caption.Text = "Uninstall complete";
                    ResultTitle.Text = "Your data is still on this PC";
                    ResultDetail.Text = "Your preferences and history are in %LOCALAPPDATA%\\WhisperDictation.";
                    Next.Content = "Close";
                    Back.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var model = (SpeechModel)Profile.SelectedItem;
                    bool gpu = Cuda.IsChecked == true, desktop = Desktop.IsChecked == true;
                    string result = await Task.Run(() => deployment.InstallAsync(model,gpu,desktop,(label,percent) =>
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (work == null || token.IsCancellationRequested) return;
                            Step.Text = label + (percent < 0 ? "…" : "  ·  " + percent + "%");
                            Bar.IsIndeterminate = percent < 0;
                            Bar.Value = Math.Max(0,percent);
                            if (label.StartsWith("Creating")) Back.IsEnabled = false;
                        })),token));
                    Headline.Text = "PhraseNow is ready";
                    Caption.Text = "English dictation works offline on this PC.";
                    ResultDetail.Text = result;
                    Next.Content = "Open PhraseNow";
                    Back.Content = "Close";
                }
                finished = true;
                Result.Visibility = Visibility.Visible;
                Next.IsEnabled = true;
            }
            catch (Exception ex)
            {
                if (uninstall) { Result.Visibility = Visibility.Visible; Next.IsEnabled = true; }
                else { Options.Visibility = Visibility.Visible; Refresh(); }
                Error(token.IsCancellationRequested ? "Setup cancelled. You can retry or close this window." :
                    ex is HttpRequestException || ex is TaskCanceledException ?
                    "The download failed. Retry, use the offline installer, or choose Lightweight with NVIDIA acceleration turned off." :
                    ex.Message);
            }
            finally
            {
                work.Dispose();
                work = null;
                Back.IsEnabled = true;
                ProgressCard.Visibility = Visibility.Collapsed;
            }
        }
        private bool ReviewLicenses(bool agreement)
        {
            try
            {
                var dialog = new LicenseDialog(deployment.ReadLicenses(agreement ? "CUDA.txt" : null),agreement) { Owner = this };
                return dialog.ShowDialog() == true;
            }
            catch (Exception ex) { Error(ex.Message); return false; }
        }
        private void ViewLicenses(object sender, RoutedEventArgs e) => ReviewLicenses(false);
        private void OpenRuntimeDownload(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(Computer.RuntimeUrl) { UseShellExecute = true }); }
            catch (Exception ex) { Error(ex.Message); }
        }
        private void Launch(string args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(deployment.Executable,args) { UseShellExecute = false, WorkingDirectory = deployment.Target });
                Close();
            }
            catch (Exception ex) { Error(ex.Message); }
        }
        private void OpenSettings(object sender, RoutedEventArgs e) => Launch("--settings");
        private void Dismiss(object sender, RoutedEventArgs e) => Close();
        private void ClosingWindow(object sender, CancelEventArgs e)
        {
            if (work == null) return;
            e.Cancel = true;
            if (!Back.IsEnabled) return;
            Back.IsEnabled = false;
            Step.Text = "Cancelling setup…";
            work.Cancel();
        }
    }
}
