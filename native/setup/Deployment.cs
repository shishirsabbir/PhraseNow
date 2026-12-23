using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PhraseNow
{
    internal sealed class Deployment
    {
        const string Marker = ".whisper-install";
        const string Identity = "WhisperDictation/1";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Entry = Product.InstallationId;
        readonly string package, cache, menu, desktop, legacyMenu, legacyDesktop, key, startupKey;
        readonly bool test;
        public string Target { get; }
        public string Executable => Path.Combine(Target, Product.Executable);
        private string LegacyExecutable => Path.Combine(Target, "Whisper.exe");
        public bool Existing => File.Exists(Path.Combine(Target, Marker));
        public bool DesktopLink => PointsTo(desktop,Executable) || PointsTo(legacyDesktop,LegacyExecutable);
        public bool Offline { get; private set; }
        public long Free => new DriveInfo(Path.GetPathRoot(Target)).AvailableFreeSpace;
        public string Version => typeof(Deployment).Assembly.GetName().Version.ToString(3);

        // The installer never accepts custom installation paths from its command line.
        public Deployment(string installer, string testRoot = null)
        {
            package = installer;
            test = testRoot != null;
            var local = testRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Target = Path.Combine(local, "Programs", Entry);
            cache = Path.Combine(local, Entry, "SetupCache");
            string menuFolder = testRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string desktopFolder = testRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            menu = Path.Combine(menuFolder, "PhraseNow Dictation.lnk");
            desktop = Path.Combine(desktopFolder, "PhraseNow.lnk");
            legacyMenu = Path.Combine(menuFolder, "Whisper Dictation.lnk");
            legacyDesktop = Path.Combine(desktopFolder, "Whisper.lnk");
            key = test ? @"Software\PhraseNowSetup.Tests." + Path.GetFileName(testRoot) :
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Entry;
            startupKey = test ? key + ".Run" : RunKey;
        }

        public void Inspect()
        {
            using (var archive = ZipFile.OpenRead(package))
            {
                var manifest = Payload.Manifest(archive);
                foreach (var model in SpeechModel.Options)
                    if (manifest[Payload.ModelPrefix + model.FileName] != model.Hash)
                        throw new InvalidDataException("Setup is incomplete. Please use a fresh copy.");
                Offline = archive.GetEntry(Payload.ModelPrefix + SpeechModel.Turbo.FileName) != null;
            }
        }

        public long Download(SpeechModel model, bool gpu) => Offline ? 0 :
            (model == SpeechModel.Base ? 0 : model.Bytes) + (gpu ? Payload.CudaBytes : 0);

        internal string ReadLicenses(string file = null)
        {
            using (var archive = ZipFile.OpenRead(package))
            {
                var hashes = Payload.Manifest(archive);
                var entries = archive.Entries.Where(e => e.FullName.StartsWith("Licenses/",StringComparison.Ordinal) &&
                    e.Name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase) && (file == null || e.Name == file))
                    .OrderBy(e => e.Name == "Components.txt" ? 0 : 1).ThenBy(e => e.Name).ToArray();
                if (entries.Length == 0) throw new InvalidDataException("The installer license files are missing.");
                var texts = new List<string>();
                foreach (var entry in entries)
                {
                    using (var stream = entry.Open())
                        if (!hashes.TryGetValue(entry.FullName,out string hash) || Assets.Digest(stream) != hash)
                            throw new InvalidDataException("A license file is damaged. Use a fresh copy of Setup.");
                    using (var reader = new StreamReader(entry.Open()))
                        texts.Add(reader.ReadToEnd().Trim());
                }
                return string.Join("\n\n" + new string('=',60) + "\n\n",texts);
            }
        }

        public long Space(SpeechModel model, bool gpu)
        {
            long models = SpeechModel.Options.Where(m => Offline || m == model || m == SpeechModel.Base ||
                m.Available(Path.Combine(Target, ".local"))).Sum(m => m.Bytes);
            return 80000000L + models + (gpu ? 1300000000L : 0) + Download(model,gpu);
        }

        private static void EnsureClosed()
        {
            if (Mutex.TryOpenExisting(Product.DesktopMutex, out var mutex))
            {
                mutex.Dispose();
                throw new InvalidOperationException("A copy of PhraseNow or its previous version is running. Quit it from the tray, then try again.");
            }
        }

        private static void CheckOrdinary(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A link was found in the installation folder. Setup left it untouched.");
        }
        private static IEnumerable<string> Files(string directory)
        {
            CheckOrdinary(directory);
            foreach (string file in Directory.GetFiles(directory)) { CheckOrdinary(file); yield return file; }
            foreach (string child in Directory.GetDirectories(directory))
                foreach (string file in Files(child)) yield return file;
        }
        private static void CheckOwned(string path)
        {
            string marker = Path.Combine(path,Marker);
            if (!File.Exists(marker)) throw new IOException("This folder already contains other files. Setup left it untouched.\n" + path);
            CheckOrdinary(path);
            CheckOrdinary(marker);
            string[] lines = File.ReadAllLines(marker);
            if (lines.Length < 2 || lines[0] != Identity) throw new IOException("Unknown installation folder. Setup left it untouched.");
            var known = new HashSet<string>(lines.Skip(1),StringComparer.OrdinalIgnoreCase) { Marker, @".local\profile.txt.tmp" };
            foreach (var m in SpeechModel.Options)
            {
                known.Add(@".local\models\" + m.FileName);
                known.Add(@".local\models\" + m.FileName + ".part");
            }
            // Version 1.3 could download this retired model after creating the manifest.
            known.Add(@".local\models\ggml-bn-en-cs-q5_0.bin");
            known.Add(@".local\models\ggml-bn-en-cs-q5_0.bin.part");
            foreach (var file in Files(path))
                if (!known.Contains(file.Substring(path.Length+1)))
                    throw new IOException("Move this extra file out of the program folder before continuing.\n" + file);
        }

        private static void DeleteOwned(string directory)
        {
            CheckOwned(directory);
            foreach (string file in Files(directory))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(directory,true);
        }

        private static void CleanBackup(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                DeleteOwned(directory);
            }
            catch (IOException) { /* Leave a locked backup intact. */ }
            catch (UnauthorizedAccessException) { }
        }

        private void CleanRetiredCache()
        {
            string directory = Path.Combine(cache,"Banglish");
            if (!Directory.Exists(directory)) return;
            try
            {
                CheckOrdinary(Path.GetDirectoryName(cache));
                CheckOrdinary(cache);
                CheckOrdinary(directory);
                foreach (string name in new[] { "model.safetensors", "model.safetensors.part", "vocab.json", "vocab.json.part" })
                {
                    string file = Path.Combine(directory,name);
                    if (!File.Exists(file)) continue;
                    CheckOrdinary(file);
                    File.Delete(file);
                }
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
            }
            catch (IOException) { /* An old incomplete download may still be locked. */ }
            catch (UnauthorizedAccessException) { }
        }

        private static dynamic OpenShortcut(string path)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            return shell.CreateShortcut(path);
        }

        private static bool PointsTo(string path, string executable)
        {
            if (!File.Exists(path)) return false;
            try { return string.Equals((string)OpenShortcut(path).TargetPath,executable,StringComparison.OrdinalIgnoreCase); }
            catch (COMException) { return false; }
        }

        private void Shortcut(string path, bool create, string executable)
        {
            if (create) Directory.CreateDirectory(Path.GetDirectoryName(path));
            else if (!File.Exists(path)) return;
            dynamic link = OpenShortcut(path);
            if (File.Exists(path) && !string.Equals((string)link.TargetPath,executable,StringComparison.OrdinalIgnoreCase))
            {
                if (create) throw new IOException("Another shortcut already uses this name. Rename it and retry.\n" + path);
                return;
            }
            if (!create) { File.Delete(path); return; }
            link.TargetPath = executable;
            link.Arguments = "";
            link.WorkingDirectory = Target;
            link.IconLocation = executable + ",0";
            link.Description = executable == LegacyExecutable ? "Offline Whisper dictation" : "Offline PhraseNow dictation";
            link.Save();
        }

        private static string StartupCommand(string executable) => "\"" + executable + "\" --tray";

        private bool OwnStartup(string value) => string.Equals(value,StartupCommand(Executable),StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value,StartupCommand(LegacyExecutable),StringComparison.OrdinalIgnoreCase);

        private void Register(bool createDesktop)
        {
            // A failed upgrade can restore a previous installation. Recreate
            // only the shortcuts and startup entry that belong to that version.
            bool legacy = !File.Exists(Executable) && File.Exists(LegacyExecutable);
            string executable = legacy ? LegacyExecutable : Executable;
            string displayName = legacy ? "Whisper Dictation" : Product.Name;
            Shortcut(legacy ? legacyMenu : menu,true,executable);
            Shortcut(legacy ? legacyDesktop : desktop,createDesktop,executable);
            string version = FileVersionInfo.GetVersionInfo(executable).FileVersion;
            using (var reg = Registry.CurrentUser.CreateSubKey(key))
            {
                reg.SetValue("DisplayName",displayName);
                reg.SetValue("DisplayVersion",System.Version.TryParse(version,out var parsed) && parsed.Build >= 0 ? parsed.ToString(3) : Version);
                reg.SetValue("Publisher",legacy ? displayName : Product.Publisher);
                reg.SetValue("DisplayIcon",executable);
                reg.SetValue("InstallLocation",Target);
                reg.SetValue("UninstallString","\"" + Path.Combine(Target,legacy ? "WhisperMaintenance.exe" : Product.Maintenance) + "\" --uninstall");
                reg.SetValue("EstimatedSize",(int)(Files(Target).Sum(f => new FileInfo(f).Length) / 1024));
                reg.SetValue("NoModify",1);
                reg.SetValue("NoRepair",1);
            }
            string other = legacy ? Executable : LegacyExecutable;
            Shortcut(legacy ? menu : legacyMenu,false,other);
            Shortcut(legacy ? desktop : legacyDesktop,false,other);
            using (var run = Registry.CurrentUser.OpenSubKey(startupKey,true))
                if (OwnStartup(run?.GetValue(Entry) as string)) run.SetValue(Entry,StartupCommand(executable));
        }

        private void Unregister()
        {
            Shortcut(menu,false,Executable);
            Shortcut(desktop,false,Executable);
            Shortcut(legacyMenu,false,LegacyExecutable);
            Shortcut(legacyDesktop,false,LegacyExecutable);
            Registry.CurrentUser.DeleteSubKey(key,false);
            using (var run = Registry.CurrentUser.OpenSubKey(startupKey,true))
                if (OwnStartup(run?.GetValue(Entry) as string)) run.DeleteValue(Entry,false);
        }

        public void Remove()
        {
            if (!test) EnsureClosed();
            CheckOwned(Target);
            // Detect locks before removing shortcuts or the uninstall registration.
            foreach (string file in Files(Target))
                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            var old = Target + ".remove-" + Guid.NewGuid().ToString("N");
            Directory.Move(Target,old);
            try { Unregister(); }
            catch { Directory.Move(old,Target); throw; }
            try { DeleteOwned(old); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new IOException("PhraseNow could not remove all program files from\n" + old + "\n" + ex.Message, ex);
            }
            CleanRetiredCache();
        }

        public async Task<string> InstallAsync(SpeechModel selected, bool gpu, bool createDesktop,
            Action<string,int> report, CancellationToken token)
        {
            if (!test) EnsureClosed();
            if (!Computer.RuntimeAvailable()) throw new InvalidOperationException(Computer.RuntimeHelp);
            if (Directory.Exists(Target)) CheckOwned(Target);
            if (Free < Space(selected,gpu)) throw new IOException("There is not enough free space on the Windows drive.");
            var previous = Target + ".previous-" + Guid.NewGuid().ToString("N");
            var stage = Target + ".install-" + Guid.NewGuid().ToString("N");
            var home = Path.Combine(stage, ".local");
            var downloads = new List<string>();
            Directory.CreateDirectory(stage);
            try
            {
                async Task<string> Fetch(string name,string url,string hash,long size,string label)
                {
                    string file = Path.Combine(cache,name);
                    int last = -1;
                    report(label,0);
                    await Assets.FetchAsync(url,file,hash,size,(done,total) =>
                    {
                        int percent = (int)(done * 100 / total);
                        if (percent != last) report(label,last = percent);
                    },token).ConfigureAwait(false);
                    downloads.Add(file);
                    return file;
                }
                Dictionary<string,string> hashes;
                using (var archive = ZipFile.OpenRead(package))
                {
                    hashes = Payload.Manifest(archive);
                    var entries = archive.Entries.Where(e => e.FullName != Payload.Index &&
                        (gpu || !e.FullName.StartsWith(Payload.CudaPrefix,StringComparison.OrdinalIgnoreCase))).ToList();
                    long sum = entries.Sum(e => e.Length), done = 0;
                    int last = -1;
                    foreach (var entry in entries)
                    {
                        if (!hashes.ContainsKey(entry.FullName)) throw new InvalidDataException("Unexpected installation file.");
                        Payload.Extract(entry,Payload.Under(stage,entry.FullName),token,n =>
                        {
                            int percent = (int)((done += n) * 100 / sum);
                            if (last != percent) report("Unpacking PhraseNow",last = percent);
                        });
                    }
                }
                foreach (var model in SpeechModel.Options)
                {
                    token.ThrowIfCancellationRequested();
                    if (model.Available(home)) continue;
                    string source = model.Location(Path.Combine(Target,".local"));
                    if (!Assets.Verified(source,model.Hash))
                    {
                        if (Offline) throw new InvalidDataException("Incomplete offline package. Use a fresh copy of Setup.");
                        if (model != selected) continue;
                        source = await Fetch(model.FileName,model.Url,model.Hash,model.Bytes,"Downloading " + model.Name);
                    }
                    File.Copy(source,model.Location(home));
                }

                if (gpu && !Offline)
                {
                    var required = Payload.CudaEngineFiles.Select(name => Payload.CudaPrefix+name).ToArray();
                    Directory.CreateDirectory(Path.Combine(home,"cuda"));
                    report("Checking existing NVIDIA files",-1);
                    if (required.All(p => Assets.Verified(Payload.Under(Target,p),hashes[p])))
                        foreach (string file in required) File.Copy(Payload.Under(Target,file),Payload.Under(stage,file));
                    else
                    {
                        var zip = await Fetch("cuda-b5907.zip",Payload.CudaUrl,Payload.CudaHash,Payload.CudaBytes,"Downloading NVIDIA support");
                        report("Unpacking NVIDIA support",-1);
                        using (var archive = ZipFile.OpenRead(zip))
                            foreach (string file in required)
                            {
                                var match = archive.Entries.Single(e => string.Equals(e.Name,Path.GetFileName(file),StringComparison.OrdinalIgnoreCase));
                                Payload.Extract(match,Payload.Under(stage,file),token,null);
                            }
                    }
                }

                int index = 0;
                foreach (var item in hashes)
                {
                    token.ThrowIfCancellationRequested();
                    report("Verifying installation files",100 * index++ / hashes.Count);
                    if (!gpu && item.Key.StartsWith(Payload.CudaPrefix)) continue;
                    string file = Payload.Under(stage,item.Key);
                    if (!Offline && !File.Exists(file) && SpeechModel.Options.Any(m => m != selected && m != SpeechModel.Base &&
                        item.Key == Payload.ModelPrefix + m.FileName)) continue;
                    if (!Assets.Verified(file,item.Value)) throw new InvalidDataException("File verification failed. Please retry with a fresh copy of Setup.\n" + item.Key);
                }
                File.WriteAllText(Path.Combine(home,"profile.txt"),selected.Id);
                report("Testing 11 seconds of recorded English",-1);
                string result;
                using (var engine = new LocalEngine(home))
                using (token.Register(engine.Dispose))
                {
                    await engine.StartAsync(!gpu,token).ConfigureAwait(false);
                    var audio = File.ReadAllBytes(Payload.Under(stage,Payload.Sample));
                    var timer = Stopwatch.StartNew();
                    var text = await engine.TranscribeAsync(audio,token).ConfigureAwait(false);
                    timer.Stop();
                    if (text.IndexOf("country",StringComparison.OrdinalIgnoreCase) == -1)
                        throw new InvalidOperationException("The speech test failed. Try the Lightweight model on CPU.");
                    result = $"{selected.Name} on {engine.Backend} transcribed an 11-second sample in {timer.Elapsed.TotalSeconds:0.00} seconds.";
                    if (gpu && engine.Backend != "CUDA")
                    {
                        result += " NVIDIA acceleration was unavailable. PhraseNow will use the CPU.";
                        File.WriteAllText(Path.Combine(home,"cpu-only"),"1");
                    }
                }
                var manifest = new[] { Identity }.Concat(Files(stage).Select(f => f.Substring(stage.Length+1))).ToArray();
                File.WriteAllLines(Path.Combine(stage,Marker),manifest);
                token.ThrowIfCancellationRequested();
                report("Creating shortcuts and finishing setup",100);
                if (!test) EnsureClosed();
                bool upgrade = Directory.Exists(Target), oldDesktop = DesktopLink;
                if (upgrade) { CheckOwned(Target); Directory.Move(Target,previous); }
                try
                {
                    Directory.Move(stage,Target);
                    try { Register(createDesktop); }
                    catch
                    {
                        Directory.Move(Target,stage);
                        if (!upgrade) Unregister();
                        throw;
                    }
                }
                catch
                {
                    if (upgrade)
                    {
                        Directory.Move(previous,Target);
                        Register(oldDesktop);
                    }
                    throw;
                }
                CleanBackup(previous);
                CleanRetiredCache();
                foreach (var path in downloads)
                    try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return result;
            }
            finally
            {
                if (Directory.Exists(stage))
                {
                    // A unique directory created by this run, never a pre-existing user directory.
                    try { Files(stage).Count(); Directory.Delete(stage,true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
