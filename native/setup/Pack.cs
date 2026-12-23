using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace PhraseNow
{
    internal static class Pack
    {
        static void Main(string[] args)
        {
            var source = Path.GetFullPath(args[0]);
            string stub = Path.Combine(source,".local","setup",Product.Setup);
            var output = Path.Combine(source, "dist");
            Directory.CreateDirectory(output);
            var items = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            void Add(string target, string file) => items.Add(target, Path.Combine(source, file));
            Add(Product.Executable,Product.Executable);
            Add(Product.Maintenance,stub);
            Add(Payload.Sample,"native/setup/sample.wav");
            Add(Payload.VoiceActivity,Payload.VoiceActivity);
            Add("Licenses/PhraseNow.txt","LICENSE");
            foreach (string file in Directory.GetFiles(Path.Combine(source,"native/setup/notices")))
                Add("Licenses/"+Path.GetFileName(file),file);
            foreach (string kind in new[]{"cpu","cuda"})
            {
                string prefix=".local/"+kind+"/";
                bool gpu = kind == "cuda";
                string marker = Path.Combine(source,prefix,".release");
                if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != (gpu ? Payload.CudaHash : Payload.CpuHash))
                    throw new InvalidDataException("Download the pinned " + kind + " engine with setup_local.py first.");
                foreach (string name in gpu ? Payload.CudaEngineFiles : Payload.CpuEngineFiles)
                    Add(prefix+name,prefix+name);
            }
            string home = Path.Combine(source,".local");
            foreach (var model in SpeechModel.Options)
                Add(Payload.ModelPrefix+model.FileName,model.Location(home));
            var hashes = new Dictionary<string,string>();
            foreach (var file in items)
                using (var reader=File.OpenRead(file.Value)) hashes.Add(file.Key,Assets.Digest(reader));
            foreach (var model in SpeechModel.Options)
                if (hashes[Payload.ModelPrefix+model.FileName] != model.Hash) throw new InvalidDataException(model.Name);
            if (hashes[Payload.VoiceActivity] != Assets.VadHash ||
                hashes[Payload.Sample] != "59dfb9a4acb36fe2a2affc14bacbee2920ff435cb13cc314a08c13f66ba7860e")
                throw new InvalidDataException("Audio asset mismatch.");
            var checksums = new List<string>();
            foreach(bool offline in new []{false,true})
            {
                string name = offline ? Product.OfflineSetup : Product.Setup;
                string path=Path.Combine(output,name);
                string draft=path+".building";
                File.Copy(stub,draft,true);
                using (var stream=new FileStream(draft,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    stream.Position=stream.Length;
                    using (var archive=new ZipArchive(stream,ZipArchiveMode.Create))
                    {
                        foreach (var item in items)
                        {
                            if (!offline && item.Key.StartsWith(Payload.CudaPrefix)) continue;
                            if (!offline && SpeechModel.Options.Any(m => m != SpeechModel.Base && item.Key == Payload.ModelPrefix + m.FileName)) continue;
                            archive.CreateEntryFromFile(item.Value, item.Key, CompressionLevel.Fastest);
                        }
                        using (var writer=new StreamWriter(archive.CreateEntry(Payload.Index).Open()))
                            foreach(var file in hashes)writer.WriteLine(file.Value+"  "+file.Key);
                    }
                }
                using (var zip = ZipFile.OpenRead(draft))
                    if (Payload.Manifest(zip).Count != hashes.Count) throw new InvalidDataException("Package validation failed.");
                if (File.Exists(path))File.Replace(draft,path,null);
                else File.Move(draft,path);
                using (var file = File.OpenRead(path)) checksums.Add(Assets.Digest(file) + "  " + name);
                Console.WriteLine($"{name}  {new FileInfo(path).Length/1e6:N1} MB");
            }
            File.WriteAllLines(Path.Combine(output,"SHA256SUMS.txt"),checksums);
        }
    }
}
