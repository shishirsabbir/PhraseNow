using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PhraseNow
{
    static class SetupChecks
    {
        // Dispatcher.PushFrame delivers Application.Startup, even in a headless layout check.
        // Suppress the production startup path so no second wizard or setup mutex is created.
        private sealed class PreviewApp : SetupApp
        {
            protected override void OnStartup(StartupEventArgs e) { }
        }

        static void Assert(bool condition, string test)
        {
            if (!condition) throw new Exception("Failed " + test);
            Console.WriteLine("OK  " + test);
        }

        static void PackageLicenses(string path, bool offline)
        {
            using (var archive = ZipFile.OpenRead(path))
            {
                var names = archive.Entries.Select(e => e.FullName).ToArray();
                Assert(new[] { "Licenses/PhraseNow.txt", "Licenses/Components.txt", "Licenses/Whisper.txt",
                    "Licenses/cpp-httplib.txt", "Licenses/nlohmann-json.txt", "Licenses/CUDA.txt" }.All(names.Contains),
                    "application and component licenses in package");
                Assert(!archive.Entries.Any(e => new[]{ "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcomp140.dll" }
                    .Contains(e.Name,StringComparer.OrdinalIgnoreCase)),"Microsoft runtime obtained separately");
                Assert(offline ? Payload.CudaEngineFiles.All(name => names.Contains(Payload.CudaPrefix+name)) :
                    !names.Any(name => name.StartsWith(Payload.CudaPrefix)),"CUDA package contents");
            }
        }

        static void Link(string path, string executable)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = executable;
            link.WorkingDirectory = Path.GetDirectoryName(executable);
            link.Save();
        }

        static void CheckRebrand(Deployment plan, string scratch, string startupKey)
        {
            string oldExe = Path.Combine(plan.Target,"Whisper.exe");
            string oldMaintenance = Path.Combine(plan.Target,"WhisperMaintenance.exe");
            string marker = Path.Combine(plan.Target,".whisper-install");
            File.Move(plan.Executable,oldExe);
            File.Move(Path.Combine(plan.Target,Product.Maintenance),oldMaintenance);
            File.WriteAllLines(marker,File.ReadAllLines(marker).Select(line => line == Product.Executable ? "Whisper.exe" :
                line == Product.Maintenance ? "WhisperMaintenance.exe" : line));
            string menu = Path.Combine(scratch,"PhraseNow Dictation.lnk"), desktop = Path.Combine(scratch,"PhraseNow.lnk");
            string oldMenu = Path.Combine(scratch,"Whisper Dictation.lnk"), oldDesktop = Path.Combine(scratch,"Whisper.lnk");
            File.Delete(menu);
            File.Delete(desktop);
            Link(oldMenu,oldExe);
            Link(oldDesktop,oldExe);
            using (var run = Registry.CurrentUser.CreateSubKey(startupKey))
                run.SetValue(Product.InstallationId,"\"" + oldExe + "\" --tray");
            string unrelated = Path.Combine(scratch,"unrelated.exe");
            File.WriteAllText(unrelated,"user file");
            Link(desktop,unrelated);
            try
            {
                plan.InstallAsync(SpeechModel.Base,false,true,(_,__)=>{},CancellationToken.None).GetAwaiter().GetResult();
                throw new Exception("Overwrote an unrelated shortcut.");
            }
            catch (IOException)
            {
                using (var run = Registry.CurrentUser.OpenSubKey(startupKey))
                    Assert(File.Exists(oldExe) && File.Exists(oldMaintenance) && File.Exists(oldMenu) && File.Exists(oldDesktop) &&
                        File.Exists(desktop) && !File.Exists(plan.Executable) &&
                        (string)run.GetValue(Product.InstallationId) == "\"" + oldExe + "\" --tray",
                        "failed rename restores previous installation and preserves shortcut");
            }
            File.Delete(desktop);
            File.Delete(unrelated);
            plan.InstallAsync(SpeechModel.Base,false,true,(_,__)=>{},CancellationToken.None).GetAwaiter().GetResult();
            using (var run = Registry.CurrentUser.OpenSubKey(startupKey))
                Assert(File.Exists(plan.Executable) && !File.Exists(oldExe) && !File.Exists(oldMaintenance) &&
                    !File.Exists(oldMenu) && !File.Exists(oldDesktop) && File.Exists(menu) && plan.DesktopLink &&
                    (string)run.GetValue(Product.InstallationId) == "\"" + plan.Executable + "\" --tray",
                    "legacy executable, shortcuts and startup migrate to PhraseNow");
        }
        static void Layout(Deployment plan, string name)
        {
            var window = new Wizard(plan,false);
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try { window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            var sw = Stopwatch.StartNew();
            while (window.ProgressCard.Visibility == Visibility.Visible && sw.ElapsedMilliseconds < 20000)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(25);
            }
            Assert(window.Next.IsEnabled,"setup ready " + window.Problem.Text);
            var root = (FrameworkElement)window.Content;
            foreach(int width in new[] {640,445})
            {
                int height = width == 640 ? 664 : 455;
                root.Measure(new Size(width,height));
                root.Arrange(new Rect(0,0,width,height));
                root.UpdateLayout();
                var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                bitmap.Render(root);
                var image = new PngBitmapEncoder();
                image.Frames.Add(BitmapFrame.Create(bitmap));
                using(var file = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name + width + ".png"))) image.Save(file);
                Assert(window.Next.ActualWidth > 100 && window.Profile.ActualWidth >= 300, "controls at " + width);
            }
            window.Cuda.IsChecked = false;
            window.Profile.SelectedItem = SpeechModel.Base;
            Assert(window.Details.Text.Contains("without a download") || plan.Offline, "CPU no-download option");
            Assert(window.Profile.Items.Count == 3 && window.Profile.Items.Cast<SpeechModel>().SequenceEqual(SpeechModel.Options),
                "setup offers the three English models");
        }

        [STAThread] static int Main(string[] args)
        {
            var root = Path.GetFullPath(args[0]);
            string scratch = Path.Combine(root,".local","setup","test-" + Guid.NewGuid().ToString("N"));
            string testKey = @"Software\PhraseNowSetup.Tests." + Path.GetFileName(scratch);
            string startupKey = testKey + ".Run";
            string standardPath = Path.Combine(root,"dist",Product.Setup);
            string offlinePath = Path.Combine(root,"dist",Product.OfflineSetup);
            var simple = new Deployment(standardPath,scratch);
            var full = new Deployment(offlinePath,scratch);
            string Install(Deployment plan, SpeechModel m, bool gpu, bool desktop) =>
                plan.InstallAsync(m,gpu,desktop,(_,__)=>{},CancellationToken.None).GetAwaiter().GetResult();
            try
            {
                Directory.CreateDirectory(scratch);
                var app = new PreviewApp();
                app.InitializeComponent();
                var pc = Computer.Inspect();
                Console.WriteLine(pc.Platform + " " + pc.Processor + " " + pc.Graphics);
                simple.Inspect();
                full.Inspect();
                Assert(!simple.Offline && full.Offline && simple.Download(SpeechModel.Base,false) == 0,"package choices");
                PackageLicenses(standardPath,false);
                PackageLicenses(offlinePath,true);
                Assert(simple.ReadLicenses().Contains("Copyright (c) 2026 PhraseNow contributors") &&
                    full.ReadLicenses("CUDA.txt").Contains("1.1.2. Distribution Requirements"),"verified licenses available before installation");
                Assert(new Computer { Nvidia = true, VideoMemory = 2048 }.Recommend(true) == SpeechModel.Small &&
                    new Computer { Threads = 4, Memory = 4096 }.Recommend(false) == SpeechModel.Base,
                    "new installs favor responsive English models");
                try { Payload.Under(scratch,@"..\outside"); throw new Exception("Path validation failed."); }
                catch (InvalidDataException) { Assert(true,"reject paths outside installation directory"); }
                if (args.Contains("--web"))
                {
                    var result = Install(simple,SpeechModel.Small,pc.Nvidia,false);
                    Console.WriteLine(result);
                    Assert(result.Contains(pc.Nvidia ? "CUDA" : "CPU"),"standard package download and recognition");
                    simple.Remove();
                    return 0;
                }
                Layout(simple,"Standard");
                Layout(full,"Offline");
                var consent = new LicenseDialog(full.ReadLicenses("CUDA.txt"),true);
                var content = (FrameworkElement)consent.Content;
                content.Measure(new Size(620,460));
                content.Arrange(new Rect(0,0,620,460));
                content.UpdateLayout();
                Assert(consent.Terms.ActualHeight > 200 && consent.Accept.ActualWidth >= 116 &&
                    consent.Decline.Visibility == Visibility.Visible && consent.Terms.Text.Contains("Attachment A"),
                    "CUDA agreement is legible and allows returning to setup");
                var cpu = Install(simple,SpeechModel.Base,false,true);
                Console.WriteLine(cpu);
                Assert(cpu.Contains("CPU") && simple.Existing && simple.DesktopLink,"CPU and sandbox shortcuts");
                using (var reg = Registry.CurrentUser.OpenSubKey(testKey))
                    Assert((reg?.GetValue("UninstallString") as string)?.Contains("PhraseNowMaintenance.exe") == true,"Windows uninstall registration");
                string installed = Path.Combine(simple.Target,".local");
                Assert(SpeechModel.Resolve(installed) == SpeechModel.Base && !Directory.Exists(Path.Combine(installed,"cuda")),"CPU-only installation");
                var data = Path.Combine(scratch,"WhisperDictation","settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(data));
                File.WriteAllText(data,"sentinel");
                CheckRebrand(simple,scratch,startupKey);
                using (var reg = Registry.CurrentUser.OpenSubKey(testKey))
                    Assert((string)reg.GetValue("DisplayName") == Product.Name && File.ReadAllText(data) == "sentinel",
                        "rename preserves preferences and updates Windows registration");
                // Simulate a model downloaded by version 1.3 after its installation manifest was written.
                string retiredModel = Path.Combine(installed,"models","ggml-bn-en-cs-q5_0.bin");
                File.WriteAllText(retiredModel,"retired model");
                File.WriteAllText(retiredModel+".part","interrupted download");
                string retiredCache = Path.Combine(scratch,"WhisperDictation","SetupCache","Banglish");
                Directory.CreateDirectory(retiredCache);
                File.WriteAllText(Path.Combine(retiredCache,"model.safetensors"),"downloaded weights");
                File.WriteAllText(Path.Combine(retiredCache,"vocab.json.part"),"interrupted vocabulary");
                string unrelated = Path.Combine(retiredCache,"unrelated.txt");
                File.WriteAllText(unrelated,"keep");
                using (var cancel = new CancellationTokenSource())
                {
                    try
                    {
                        full.InstallAsync(SpeechModel.Turbo,true,false,(_,__)=>cancel.Cancel(),cancel.Token).GetAwaiter().GetResult();
                        throw new Exception("Cancellation failed.");
                    }
                    catch (OperationCanceledException) { Assert(File.Exists(simple.Executable) && File.Exists(retiredModel),"cancellation preserves previous version"); }
                }
                File.WriteAllText(simple.Executable,"damaged test executable");
                Console.WriteLine(Install(simple,SpeechModel.Base,false,false));
                Assert(new FileInfo(simple.Executable).Length > 100000 && !simple.DesktopLink,"repair damaged install and update desktop preference");
                Assert(!File.Exists(retiredModel) && !File.Exists(retiredModel+".part") &&
                    !Directory.EnumerateDirectories(Path.GetDirectoryName(simple.Target),"*.previous-*").Any(),
                    "update removes the retired model without leaving an old installation");
                Assert(Directory.GetFiles(retiredCache).SequenceEqual(new[] { unrelated }) &&
                    File.ReadAllText(unrelated) == "keep", "update clears obsolete downloads and preserves unrelated files");
                var resultFull = Install(full,SpeechModel.Turbo,pc.Nvidia,true);
                Console.WriteLine(resultFull);
                Assert(resultFull.Contains(pc.Nvidia ? "CUDA" : "CPU") && SpeechModel.Options.All(m=>m.Available(installed)),"all English models and selected backend");
                Assert(Directory.GetFiles(Path.Combine(installed,"models"),"ggml-*.bin").Length == 4 &&
                    !File.Exists(retiredModel), "offline installation contains English speech models and VAD");
                SpeechModel.Small.SaveInstalledChoice(installed);
                Assert(SpeechModel.Resolve(installed,SpeechModel.Turbo.Id) == SpeechModel.Small,"offline profile switch");
                var reused = Install(simple,SpeechModel.Turbo,pc.Nvidia,true);
                Assert(reused.Contains(pc.Nvidia ? "CUDA" : "CPU"),"standard installer reuses verified speech engines and models");
                string unknown = Path.Combine(simple.Target,"user-file.txt");
                File.WriteAllText(unknown,"extra");
                try { full.Remove(); throw new Exception("Removed an unknown file."); }
                catch(IOException) { Assert(File.Exists(unknown),"unknown files protected"); }
                File.Delete(unknown);
                using (File.Open(full.Executable, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { full.Remove(); throw new Exception("Removed a locked installation."); }
                    catch (IOException) { Assert(full.Existing && full.DesktopLink, "locked installation stays registered"); }
                }
                File.SetAttributes(full.Executable, File.GetAttributes(full.Executable) | FileAttributes.ReadOnly);
                full.Remove();
                Assert(!Directory.EnumerateDirectories(Path.GetDirectoryName(full.Target), "*.remove-*").Any(),
                    "no read-only program files left behind");
                using(var reg = Registry.CurrentUser.OpenSubKey(testKey))
                    Assert(!full.Existing && reg == null && !full.DesktopLink && !Directory.Exists(full.Target),"uninstall and shortcut cleanup");
                using (var run = Registry.CurrentUser.OpenSubKey(startupKey))
                    Assert(run?.GetValue(Product.InstallationId) == null,"uninstall removes matching startup entry");
                Assert(File.ReadAllText(data) == "sentinel","user preferences untouched through repair and uninstall");
                return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
            finally
            {
                Registry.CurrentUser.DeleteSubKey(testKey,false);
                Registry.CurrentUser.DeleteSubKey(startupKey,false);
                if (Directory.Exists(scratch) && scratch.StartsWith(Path.Combine(root,".local","setup","test-"),StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(scratch,true);
            }
        }
    }
}
