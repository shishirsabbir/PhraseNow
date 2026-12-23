using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace PhraseNow
{
    public partial class Bar : Window
    {
        private const double CompactWidth = 144, CompactHeight = 26;
        private const double IdleWindowWidth = 66, BarWindowWidth = 146, BarWindowHeight = 32;
        private const double IdleGripWidth = 48, IdleGripHeight = 5.5, HoverGripWidth = 52, HoverGripHeight = 22;
        private static readonly DependencyProperty HoverProgressProperty = DependencyProperty.Register(
            nameof(HoverProgress), typeof(double), typeof(Bar),
            new PropertyMetadata(0d, (sender, e) => ((Bar)sender).UpdateHover((double)e.NewValue)));
        private static readonly DependencyProperty ListeningProgressProperty = DependencyProperty.Register(
            nameof(ListeningProgress), typeof(double), typeof(Bar),
            new PropertyMetadata(1d, (sender, e) => ((Bar)sender).UpdateListening((double)e.NewValue)));
        private readonly App app;
        private IntPtr handle;
        private readonly DispatcherTimer dismiss = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private Forms.Screen display;
        private bool hovering;
        private int hoverAnimationVersion;
        private bool presentingLive;
        private int listeningAnimationVersion;
        private double listeningStartWidth = IdleGripWidth, listeningStartHeight = IdleGripHeight, listeningMicOpacity;
        private double HoverProgress
        {
            get => (double)GetValue(HoverProgressProperty);
            set => SetValue(HoverProgressProperty, value);
        }
        private double ListeningProgress
        {
            get => (double)GetValue(ListeningProgressProperty);
            set => SetValue(ListeningProgressProperty, value);
        }

        internal Bar(App app)
        {
            this.app = app;
            InitializeComponent();
            SourceInitialized += OnSource;
            IsVisibleChanged += (_, __) =>
            {
                if (!IsVisible)
                {
                    SetHover(false, false);
                    CompleteListeningTransition();
                }
            };
            Closed += (_, __) =>
            {
                hoverAnimationVersion++;
                listeningAnimationVersion++;
                BeginAnimation(HoverProgressProperty, null);
                BeginAnimation(ListeningProgressProperty, null);
                dismiss.Stop();
                SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            };
            dismiss.Tick += (_, __) => Refresh();
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            new WindowInteropHelper(this).EnsureHandle();
        }

        private void OnSource(object sender, EventArgs args)
        {
            handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20, noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | noActivate | toolWindow);
            HwndSource.FromHwnd(handle).AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x21) // WM_MOUSEACTIVATE
                {
                    handled = true;
                    return new IntPtr(3); // MA_NOACTIVATE still delivers the button click.
                }
                if (msg == 0x02E0 || msg == 0x001A) Dispatcher.BeginInvoke(new Action(Position));
                return IntPtr.Zero;
            });
        }

        private void DisplayChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => { display = null; Position(); }));
        }

        internal void FollowForeground()
        {
            display = Forms.Screen.FromHandle(GetForegroundWindow());
        }

        private void Position()
        {
            if (handle == IntPtr.Zero) return;
            if (display == null) display = Forms.Screen.FromPoint(Forms.Cursor.Position);
            var bounds = display.WorkingArea;
            double scale = GetDpiForWindow(handle) / 96d;
            int width = (int)Math.Round(Width * scale);
            int height = (int)Math.Round(Height * scale);
            int gap = (int)Math.Round(9 * scale);
            int left = bounds.Left + (bounds.Width - width) / 2;
            if (app.Settings.Alignment == 0) left = bounds.Left + gap;
            if (app.Settings.Alignment == 2) left = bounds.Right - width - gap;
            SetWindowPos(handle, new IntPtr(-1), left, bounds.Bottom - gap - height, width, height, 0x0010);
        }

        internal void Refresh(string message = null)
        {
            dismiss.Stop();
            bool active = app.Recording || app.Processing;
            if (active) message = null;
            bool entering = active && !presentingLive;
            if (entering)
            {
                bool fromIdle = IsVisible && Start.Visibility == Visibility.Visible;
                listeningStartWidth = fromIdle ? Grip.Width : IdleGripWidth;
                listeningStartHeight = fromIdle ? Grip.Height : IdleGripHeight;
                listeningMicOpacity = fromIdle ? HoverMic.Opacity : 0;
                ListeningMicScale.ScaleX = ListeningMicScale.ScaleY = fromIdle ? MicScale.ScaleX : .7;
            }
            if (active || message != null || !app.Settings.ShowBar) SetHover(false, false);
            if (!active && presentingLive) CompleteListeningTransition();
            presentingLive = active;
            if (!active && message == null && !app.Settings.ShowBar)
            {
                Hide();
                return;
            }
            var alignment = app.Settings.Alignment == 0 ? HorizontalAlignment.Left :
                app.Settings.Alignment == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            Start.HorizontalAlignment = Live.HorizontalAlignment = alignment;
            Start.Visibility = !active && message == null ? Visibility.Visible : Visibility.Collapsed;
            Start.ToolTip = $"Dictate  ·  {app.Settings.Shortcut}";
            Live.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            Progress.Visibility = app.Processing ? Visibility.Visible : Visibility.Collapsed;
            Finish.Visibility = Meter.Visibility = app.Processing ? Visibility.Collapsed : Visibility.Visible;
            Finish.ToolTip = app.HandsFree ? $"Finish  ·  {app.Settings.Shortcut}" : "Finish dictation";
            Notice.Visibility = message != null ? Visibility.Visible : Visibility.Collapsed;
            if (!app.Recording) Meter.Rest();
            if (message != null)
            {
                Message.Text = message;
                Message.Measure(new Size(300, 110));
                Width = Math.Ceiling(Message.DesiredSize.Width) + 32;
                Height = Math.Max(30, Math.Ceiling(Message.DesiredSize.Height) + 14);
                dismiss.Start();
            }
            else
            {
                // Reserve the transparent window once so the capsule can grow
                // without moving or resizing its native window every frame.
                Width = BarWindowWidth;
                Height = BarWindowHeight;
            }
            if (entering) BeginListeningTransition(app.Recording);
            else if (active) UpdateListening(ListeningProgress);
            if (!IsVisible) Show();
            Position();
        }

        private void AlignLive(object sender, SizeChangedEventArgs e)
        {
            double height = e.NewSize.Height;
            if (height <= LiveSurface.StrokeThickness) return;
            // Use the measured height so the two controls share the centers of
            // the actual end caps, including at fractional monitor DPI.
            CancelCap.Width = FinishCap.Width = new GridLength(height);
            LiveSurface.RadiusX = LiveSurface.RadiusY = (height - LiveSurface.StrokeThickness) / 2;
            Meter.Width = Math.Min(80, Math.Max(0, e.NewSize.Width - 2 * height - 8));
            Meter.Height = Math.Min(20, Math.Max(0, height - 4));
        }

        private void UpdateListening(double progress)
        {
            double width = listeningStartWidth + (CompactWidth - listeningStartWidth) * progress;
            double height = listeningStartHeight + (CompactHeight - listeningStartHeight) * progress;
            Live.Width = width;
            Live.Height = height;
            // Match the grip's original position for the left and right settings.
            double inset = Math.Max(0, (IdleWindowWidth - listeningStartWidth) / 2) * (1 - progress);
            Live.Margin = Live.HorizontalAlignment == HorizontalAlignment.Left ? new Thickness(inset, 0, 0, 0) :
                Live.HorizontalAlignment == HorizontalAlignment.Right ? new Thickness(0, 0, inset, 0) : new Thickness();

            double fade = Math.Max(0, Math.Min(1, (progress - .45) / .55));
            fade = fade * fade * (3 - 2 * fade);
            double controlsOpacity = Math.Min(fade, Math.Max(0, Math.Min(1, (height - 20) / 4)));
            Cancel.Opacity = Finish.Opacity = Progress.Opacity = controlsOpacity;
            Meter.Opacity = fade;
            Cancel.IsHitTestVisible = Finish.IsHitTestVisible = controlsOpacity >= .5;
            ListeningMic.Opacity = listeningMicOpacity * Math.Max(0, 1 - progress / .45);
        }

        private void BeginListeningTransition(bool animate)
        {
            if (!animate)
            {
                CompleteListeningTransition();
                return;
            }
            int version = ++listeningAnimationVersion;
            ListeningProgress = 0;
            BeginAnimation(ListeningProgressProperty, null);
            UpdateListening(0);
            var transition = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(190)))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            transition.Completed += (_, __) =>
            {
                if (version == listeningAnimationVersion) CompleteListeningTransition();
            };
            BeginAnimation(ListeningProgressProperty, transition, HandoffBehavior.SnapshotAndReplace);
        }

        private void CompleteListeningTransition()
        {
            listeningAnimationVersion++;
            ListeningProgress = 1;
            BeginAnimation(ListeningProgressProperty, null);
            UpdateListening(1);
        }

        private void UpdateHover(double progress)
        {
            Grip.Width = IdleGripWidth + (HoverGripWidth - IdleGripWidth) * progress;
            Grip.Height = IdleGripHeight + (HoverGripHeight - IdleGripHeight) * progress;
            GripSurface.RadiusX = GripSurface.RadiusY = (Grip.Height - GripSurface.StrokeThickness) / 2;
            double iconProgress = Math.Max(0, (progress - .25) / .75);
            HoverMic.Opacity = iconProgress;
            MicScale.ScaleX = MicScale.ScaleY = .7 + .3 * iconProgress;
        }

        private void SetHoverTarget(bool expanded)
        {
            double height = expanded ? HoverGripHeight : 10;
            HoverTarget.Height = height;
            HoverTarget.CornerRadius = new CornerRadius(height / 2);
        }

        private void SetHover(bool open, bool animate)
        {
            if (animate && hovering == open) return;
            hovering = open;
            int version = ++hoverAnimationVersion;
            double from = HoverProgress;
            double target = open ? 1 : 0;
            if (open) SetHoverTarget(true);
            if (!animate || Math.Abs(target - from) < .001)
            {
                HoverProgress = target;
                BeginAnimation(HoverProgressProperty, null);
                if (!open) SetHoverTarget(false);
                return;
            }
            // Resume from the current animated value when the pointer reverses.
            var duration = TimeSpan.FromMilliseconds(150 * Math.Max(.4, Math.Abs(target - from)));
            var transition = new DoubleAnimation(from, target, new Duration(duration))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            transition.Completed += (_, __) =>
            {
                if (version != hoverAnimationVersion) return;
                HoverProgress = target;
                BeginAnimation(HoverProgressProperty, null);
                if (!open) SetHoverTarget(false);
            };
            BeginAnimation(HoverProgressProperty, transition, HandoffBehavior.SnapshotAndReplace);
        }

        private void Hover(object sender, MouseEventArgs e) => SetHover(true, true);
        private void Leave(object sender, MouseEventArgs e) => SetHover(false, Start.IsVisible);
        private void StartClick(object sender, RoutedEventArgs e) => app.StartRecording(true, true);
        private void FinishClick(object sender, RoutedEventArgs e) => app.FinishRecording();
        private void CancelClick(object sender, RoutedEventArgs e) => app.CancelRecording();
        private void OpenMenu(object sender, MouseButtonEventArgs e)
        {
            if (!app.Recording && !app.Processing) app.OpenTrayMenu();
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
