using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace PhraseNow
{
    public sealed class Phrase
    {
        public string Spoken { get; set; }
        public string Written { get; set; }
    }

    internal static class LocalRecovery
    {
        // Move only confirmed malformed data. Access and sharing errors must still surface.
        internal static string Preserve(string path, params string[] companions)
        {
            string folder = Path.Combine(Path.GetDirectoryName(path), "Recovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var moved = new List<string>();
            try
            {
                foreach (string file in new[] { path }.Concat(companions.Where(File.Exists)))
                {
                    File.Move(file, Path.Combine(folder, Path.GetFileName(file)));
                    moved.Add(file);
                }
            }
            catch
            {
                foreach (string file in moved) File.Move(Path.Combine(folder, Path.GetFileName(file)), file);
                throw;
            }
            return folder;
        }
    }

    public sealed class Preferences
    {
        public string Shortcut { get; set; } = "Alt + W";
        public string DeviceId { get; set; } = "";
        public string ModelId { get; set; } = "";
        public bool FastPaste { get; set; } = true;
        public bool Dark { get; set; }
        public bool ShowBar { get; set; } = true;
        public int Alignment { get; set; } = 1;
        public bool SaveHistory { get; set; } = true;
        public bool SaveAudio { get; set; }
        public int RetentionDays { get; set; }
        public List<Phrase> Dictionary { get; set; } = new List<Phrase>();
        public List<Phrase> Snippets { get; set; } = new List<Phrase>();

        internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Product.InstallationId);
        internal static readonly int[] RetentionChoices = { 0, 30, 90 };
        private const string AddressPattern = @"(?<address>(?:https?://|www\.|[\w.+-]+@|(?:[a-z0-9-]+\.)+[a-z]{2,}\b)[^\s\u0964]*)";
        internal string RecoveredTo { get; private set; }

        internal static Preferences Load(string directory = null)
        {
            directory = directory ?? Folder;
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "settings.json");
            if (!File.Exists(path)) return new Preferences();
            string json = File.ReadAllText(path);
            Preferences result;
            try
            {
                result = new JavaScriptSerializer().Deserialize<Preferences>(json);
                if (result == null || result.Dictionary == null || result.Snippets == null)
                    throw new InvalidDataException("The local preferences file is incomplete.");
                result.Dictionary = ValidPhrases(result.Dictionary);
                result.Snippets = ValidPhrases(result.Snippets);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is FormatException || ex is OverflowException || ex is InvalidCastException || ex is InvalidDataException ||
                ex.InnerException is FormatException || ex.InnerException is OverflowException)
            {
                result = new Preferences { SaveHistory = false, SaveAudio = false, RecoveredTo = LocalRecovery.Preserve(path) };
                result.Save(directory);
            }
            if (result.Alignment < 0 || result.Alignment > 2) result.Alignment = 1;
            if (!RetentionChoices.Contains(result.RetentionDays)) result.RetentionDays = 0;
            if (!result.SaveHistory) result.SaveAudio = false;
            return result;
        }

        private static List<Phrase> ValidPhrases(List<Phrase> phrases) => phrases
            .Where(p => !string.IsNullOrWhiteSpace(p?.Spoken) && !string.IsNullOrWhiteSpace(p.Written))
            .GroupBy(p => p.Spoken.Normalize(), StringComparer.OrdinalIgnoreCase).Select(group => group.Last()).ToList();

        internal void Save(string directory = null)
        {
            string path = Path.Combine(directory ?? Folder, "settings.json");
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        // Expand a snippet only when it is the whole utterance. Never expand text recursively.
        internal string Format(string transcript)
        {
            if (Snippets.Count > 0)
            {
                var trigger = transcript.TrimEnd('.', '!', '?', '\u0964').Trim().Normalize();
                var snippet = Snippets.FirstOrDefault(p => p.Spoken.Normalize().Equals(trigger, StringComparison.OrdinalIgnoreCase));
                if (snippet != null) return snippet.Written;
            }
            if (Dictionary.Count == 0) return transcript;
            var replacements = Dictionary.ToDictionary(p => p.Spoken, p => p.Written, StringComparer.OrdinalIgnoreCase);
            var alternatives = replacements.Keys.OrderByDescending(s => s.Length).Select(Regex.Escape);
            return Regex.Replace(transcript, AddressPattern + @"|(?<!\w)(?:" + string.Join("|", alternatives) + @")(?!\w)",
                match => !match.Groups["address"].Success && replacements.TryGetValue(match.Value, out string replacement) ? replacement : match.Value,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }
    }

    public sealed class Dictation
    {
        public long Id { get; set; }
        public DateTime Time { get; set; }
        public string Text { get; set; }
        public string Source { get; set; }
        public int Milliseconds { get; set; }
        public bool HasAudio { get; set; }
        public string Caption => $"{Source}   ·   {Time:t}   ·   {TimeSpan.FromMilliseconds(Milliseconds):m\\:ss}";
        public string DateGroup => Time.Date == DateTime.Today ? "Today" :
            Time.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : Time.ToString("MMMM d, yyyy");
    }

    // Windows ships SQLite. Keep audio optional and write it in the same transaction as its transcript.
    internal sealed class HistoryStore : IDisposable
    {
        private IntPtr db;
        internal string RecoveredTo { get; }
        public HistoryStore(string directory)
        {
            string path = Path.Combine(directory, "history.sqlite");
            try { Open(path); }
            catch (InvalidDataException)
            {
                RecoveredTo = LocalRecovery.Preserve(path, path + "-wal", path + "-shm", path + "-journal");
                Open(path);
            }
        }

        private void Open(string path)
        {
            try
            {
                Check(sqlite3_open16(path, out db));
                Run("PRAGMA secure_delete=ON");
                Run(@"CREATE TABLE IF NOT EXISTS dictation (
                      id INTEGER PRIMARY KEY AUTOINCREMENT, utc INTEGER NOT NULL, source TEXT NOT NULL,
                      duration INTEGER NOT NULL, words INTEGER NOT NULL, transcript TEXT NOT NULL, audio BLOB)");
            }
            catch { Dispose(); throw; }
        }

        public void Add(Dictation item, byte[] audio)
        {
            Run("INSERT INTO dictation(utc,source,duration,words,transcript,audio) VALUES(?,?,?,?,?,?)", null,
                item.Time.ToUniversalTime().Ticks, item.Source, item.Milliseconds, Regex.Matches(item.Text, @"\S+").Count, item.Text, audio);
            item.Id = sqlite3_last_insert_rowid(db);
        }

        public void Delete(long id) => Run("DELETE FROM dictation WHERE id = ?", null, id);
        public void Clear() => Run("DELETE FROM dictation");
        public bool Prune(int days)
        {
            if (days <= 0) return false;
            Run("DELETE FROM dictation WHERE utc < ?", null, DateTime.UtcNow.AddDays(-days).Ticks);
            return sqlite3_changes(db) > 0;
        }

        public List<Dictation> Find(string query, DateTime since, int limit)
        {
            var items = new List<Dictation>();
            if (limit == 0) return items;
            string term = query.Trim().Normalize();
            // SQLite's built-in lower() handles ASCII only. Compare canonical forms
            // without changing the original transcript or limiting rows before filtering.
            Run(@"SELECT id,utc,source,duration,transcript,audio IS NOT NULL FROM dictation
                  WHERE utc >= ? ORDER BY id DESC", row =>
            {
                string source = Marshal.PtrToStringUni(sqlite3_column_text16(row, 2));
                string text = Marshal.PtrToStringUni(sqlite3_column_text16(row, 4));
                if (term.Length > 0 && text.Normalize().IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0 &&
                    source.Normalize().IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) return true;
                items.Add(new Dictation
                {
                    Id = sqlite3_column_int64(row, 0),
                    Time = new DateTime(sqlite3_column_int64(row, 1), DateTimeKind.Utc).ToLocalTime(),
                    Source = source,
                    Milliseconds = (int)sqlite3_column_int64(row, 3),
                    Text = text,
                    HasAudio = sqlite3_column_int64(row, 5) != 0
                });
                return limit < 0 || items.Count < limit;
            }, since.ToUniversalTime().Ticks);
            return items;
        }

        public (long Count, long Words, long Wpm) Totals()
        {
            long count = 0, words = 0, duration = 0;
            Run("SELECT count(*),sum(words),sum(duration) FROM dictation", row =>
            {
                count = sqlite3_column_int64(row, 0);
                words = sqlite3_column_int64(row, 1);
                duration = sqlite3_column_int64(row, 2);
                return true;
            });
            return (count, words, duration == 0 ? 0 : (long)Math.Round(60000d * words / duration));
        }

        public byte[] Recording(long id)
        {
            byte[] bytes = null;
            Run("SELECT audio FROM dictation WHERE id=? AND audio IS NOT NULL", row =>
            {
                bytes = new byte[sqlite3_column_bytes(row, 0)];
                Marshal.Copy(sqlite3_column_blob(row, 0), bytes, 0, bytes.Length);
                return true;
            }, id);
            return bytes;
        }

        private void Run(string sql, Func<IntPtr,bool> read = null, params object[] arguments)
        {
            Check(sqlite3_prepare16_v2(db, sql, -1, out IntPtr statement, IntPtr.Zero));
            try
            {
                for (int i = 0; i < arguments.Length; ++i)
                {
                    object value = arguments[i];
                    if (value == null) continue; // Initially all parameters are SQL NULL.
                    if (value is string text) Check(sqlite3_bind_text16(statement, i + 1, text, -1, new IntPtr(-1)));
                    else if (value is byte[] data) Check(sqlite3_bind_blob(statement, i + 1, data, data.Length, new IntPtr(-1)));
                    else Check(sqlite3_bind_int64(statement, i + 1, Convert.ToInt64(value)));
                }
                int result;
                while ((result = sqlite3_step(statement)) == 100)
                    if (read != null && !read(statement)) return;
                if (result != 101) Check(result);
            }
            finally { sqlite3_finalize(statement); }
        }

        private void Check(int status)
        {
            // SQLITE_CORRUPT and SQLITE_NOTADB, including extended result codes.
            if ((status & 255) == 11 || (status & 255) == 26)
                throw new InvalidDataException("The local history database is damaged.");
            if (status != 0)
                throw new IOException(db == IntPtr.Zero ? "Unable to open history." : Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
        }

        public void Dispose()
        {
            if (db != IntPtr.Zero) sqlite3_close(db);
            db = IntPtr.Zero;
        }

        private const string Sqlite = "winsqlite3.dll";
        [DllImport(Sqlite, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int sqlite3_open16(string path, out IntPtr db);
        [DllImport(Sqlite)] private static extern int sqlite3_close(IntPtr db);
        [DllImport(Sqlite)] private static extern int sqlite3_changes(IntPtr db);
        [DllImport(Sqlite)] private static extern long sqlite3_last_insert_rowid(IntPtr db);
        [DllImport(Sqlite, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int length, out IntPtr statement, IntPtr tail);
        [DllImport(Sqlite)] private static extern int sqlite3_step(IntPtr statement);
        [DllImport(Sqlite)] private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport(Sqlite)] private static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(Sqlite, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int sqlite3_bind_text16(IntPtr statement, int index, string value, int length, IntPtr destructor);
        [DllImport(Sqlite)] private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
        [DllImport(Sqlite)] private static extern int sqlite3_bind_blob(IntPtr statement, int index, byte[] value, int length, IntPtr destructor);
        [DllImport(Sqlite)] private static extern IntPtr sqlite3_column_text16(IntPtr statement, int index);
        [DllImport(Sqlite)] private static extern long sqlite3_column_int64(IntPtr statement, int index);
        [DllImport(Sqlite)] private static extern int sqlite3_column_bytes(IntPtr statement, int index);
        [DllImport(Sqlite)] private static extern IntPtr sqlite3_column_blob(IntPtr statement, int index);
    }
}
