using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;

namespace PhraseNow
{
    public partial class SetupApp : Application
    {
        private Mutex single;
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                string path = Assembly.GetExecutingAssembly().Location;
                bool uninstall = e.Args.Contains("--uninstall");
                var deployment = new Deployment(path);
                // Run maintenance outside the directory being removed. Both paths require confirmation.
                if (uninstall && string.Equals(Path.GetDirectoryName(path),deployment.Target,StringComparison.OrdinalIgnoreCase))
                {
                    string temp = Path.Combine(Path.GetTempPath(),"PhraseNow-remove-" + Guid.NewGuid().ToString("N") + ".exe");
                    File.Copy(path,temp);
                    Process.Start(new ProcessStartInfo(temp,"--uninstall") { WorkingDirectory = Path.GetTempPath(), UseShellExecute = false });
                    Shutdown();
                    return;
                }
                single = new Mutex(false,Product.SetupMutex,out bool first);
                if (!first) throw new InvalidOperationException("PhraseNow Setup is already open.");
                MainWindow = new Wizard(deployment,uninstall);
                MainWindow.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message,"PhraseNow Setup",MessageBoxButton.OK,MessageBoxImage.Warning);
                Shutdown(1);
            }
        }
        protected override void OnExit(ExitEventArgs e) { single?.Dispose(); base.OnExit(e); }
    }
}
