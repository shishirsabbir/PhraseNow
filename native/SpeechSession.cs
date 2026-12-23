using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PhraseNow
{
    // A single capture thread offers an append-only 16 kHz, 16-bit mono WAV.
    // Only completed chunks are copied. Inference never runs on the capture thread.
    internal sealed class SpeechSession : IDisposable
    {
        private const int Header = 44, Frame = 640; // 20 ms
        private const int Minimum = 220, Maximum = 600, Overlap = 40;
        private readonly Func<byte[], CancellationToken, Task<string>> decode;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private Task<string> tail = Task.FromResult("");
        private int cursor, start, quiet, lastPause, peak = 600;
        private bool joinOverlap;
        public int Chunks { get; private set; }

        public SpeechSession(Func<byte[], CancellationToken, Task<string>> transcribe) { decode = transcribe; }
        public void Cancel() => cancellation.Cancel();
        public void Dispose() => cancellation.Dispose();
        public async Task DrainAsync()
        {
            try { await tail.ConfigureAwait(false); }
            catch (Exception) when (cancellation.IsCancellationRequested) { }
        }

        public void Offer(MemoryStream stream)
        {
            if (cancellation.IsCancellationRequested) return;
            var bytes = stream.GetBuffer();
            int available = ((int)stream.Length - Header) / Frame;
            while (cursor < available)
            {
                int framePeak = 0;
                int offset = Header + cursor * Frame;
                for (int i = offset; i < offset + Frame; i += 2)
                    framePeak = Math.Max(framePeak, Math.Abs((int)(short)(bytes[i] | bytes[i+1] << 8)));
                cursor++;
                peak = Math.Max(framePeak, peak * 99 / 100);
                quiet = framePeak < Math.Max(130, peak / 12) ? quiet + 1 : 0;
                if (quiet >= 5) lastPause = cursor - Math.Min(6, quiet / 2);

                if (cursor - start >= Minimum && quiet >= 16)
                    Split(bytes, cursor - 6, false);
                else if (cursor - start >= Maximum)
                {
                    // For continuous speech, carry the boundary into the next segment.
                    if (lastPause >= cursor - 125) Split(bytes, lastPause, false);
                    else Split(bytes, cursor, true);
                }
            }
        }

        private void Split(byte[] bytes, int end, bool overlap)
        {
            Schedule(bytes, start * Frame, (end - start) * Frame);
            start = overlap ? end - Overlap : end;
            joinOverlap = overlap;
            quiet = lastPause = 0;
        }

        private void Schedule(byte[] data, int from, int count)
        {
            if (cancellation.IsCancellationRequested || count <= 0) return;
            byte[] wave;
            using (var copy = new MemoryStream(Header + count))
            {
                copy.Position = Header;
                copy.Write(data, Header + from, count);
                Microphone.WriteHeader(copy);
                wave = copy.ToArray();
            }
            Task<string> prior = tail;
            bool overlap = joinOverlap;
            var token = cancellation.Token;
            Chunks++;
            tail = Task.Run(async () =>
            {
                string text = await prior.ConfigureAwait(false);
                if (token.IsCancellationRequested) return "";
                string next = await decode(wave, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return "";
                return Join(text, next, overlap);
            });
        }

        public Task<string> FinishAsync(byte[] complete)
        {
            int remaining = complete.Length - Header - start * Frame;
            // The peak threshold locates pauses. Only the recognizer can decide if
            // quieter audio after a loud transient contains speech.
            int firstNewByte = Header + (start + (joinOverlap ? Overlap : 0)) * Frame;
            if (Chunks > 0)
            {
                while (firstNewByte < complete.Length && complete[firstNewByte] == 0) firstNewByte++;
                if (firstNewByte >= complete.Length) return tail;
            }
            Schedule(complete, start * Frame, remaining);
            return tail;
        }

        internal static string Join(string left, string right, bool overlap)
        {
            left = left.Trim();
            right = right.Trim();
            if (left.Length == 0) return right;
            if (right.Length == 0) return left;
            if (overlap)
            {
                // Keep accented names and combining marks together at segment boundaries.
                const string word = @"[\p{L}\p{M}\p{N}\u200c\u200d']+";
                var a = Regex.Matches(left, word);
                var b = Regex.Matches(right, word);
                for (int n = Math.Min(10, Math.Min(a.Count, b.Count)); n > 0; --n)
                {
                    int j = 0;
                    while (j < n && string.Equals(a[a.Count - n + j].Value, b[j].Value, StringComparison.OrdinalIgnoreCase)) ++j;
                    if (j != n) continue;
                    // Retain the second pass's punctuation at a forced boundary.
                    int cut = a[a.Count - n].Index;
                    int prefix = b[0].Index;
                    if (prefix > 0 && cut >= prefix &&
                        string.CompareOrdinal(left, cut - prefix, right, 0, prefix) == 0)
                        cut -= prefix;
                    return left.Substring(0, cut) + right;
                }
            }
            return left + " " + right;
        }
    }
}
