using System;
using System.Windows;
using System.Windows.Media;

namespace PhraseNow
{
    // A single visual for the waveform. Recording drives redraws, idle has no animation clock.
    public sealed class WaveMeter : FrameworkElement
    {
        private static readonly int[] Pattern = { 9, 16, 24, 14, 32, 56, 35, 23, 42, 71, 45, 64, 92, 55, 29, 78, 51, 33, 59, 43, 17, 31, 23, 14, 20, 10 };
        private readonly double[] levels = new double[Pattern.Length];
        private int offset;
        private bool active;
        private double envelope;
        public bool Compact { get; set; }

        public void Push(double level)
        {
            active = true;
            level = Math.Max(0, Math.Min(1, level));
            if (Compact)
            {
                // Emphasize quiet speech, while keeping very low background noise
                // near the baseline. The capture timer supplies one level every 34 ms.
                double target = Math.Min(1, Math.Sqrt(Math.Max(0, (level - .08) / .92)) * 1.2);
                envelope += (target - envelope) * (target > envelope ? .85 : .42);
                if (target == 0 && envelope < .03) envelope = 0;
                level = envelope;
            }
            levels[offset] = level;
            offset = (offset + 1) % levels.Length;
            InvalidateVisual();
        }

        public void Rest()
        {
            active = false;
            envelope = 0;
            offset = 0;
            Array.Clear(levels, 0, levels.Length);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            int count = Compact ? 13 : Pattern.Length;
            double slot = ActualWidth / count;
            double width = Math.Min(ActualHeight, Math.Min(Compact ? 3 : 5, slot * .6));
            for (int i = 0; i < count; ++i)
            {
                double level;
                if (Compact)
                {
                    // Newest speech energy rises at the center, with earlier levels
                    // mirrored toward the edges of the compact waveform.
                    int distance = Math.Abs(i - count / 2);
                    level = active ? levels[(offset + levels.Length - 1 - distance) % levels.Length] * (1 - .065 * distance) : 0;
                }
                else level = active ? levels[(offset + levels.Length - count + i) % levels.Length] : Pattern[i] / 100d;
                double height = Math.Max(width, level * ActualHeight);
                drawing.PushOpacity(Compact ? 1 : .34 + .64 * level);
                drawing.DrawRoundedRectangle(Brushes.White, null,
                    new Rect(slot * (i + .5) - width / 2, (ActualHeight - height) / 2, width, height), width / 2, width / 2);
                drawing.Pop();
            }
        }
    }
}
