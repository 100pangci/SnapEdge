using System.Windows.Interop;
using System.Windows.Threading;
using SnapEdge.App.Interop;
using SnapEdge.App.Services;
using SnapEdge.App.Windows;
using SnapEdge.Core;
using Point = SnapEdge.App.Interop.NativeMethods.NativePoint;
using Rect = SnapEdge.App.Interop.NativeMethods.NativeRect;

namespace SnapEdge.App.Tests;

public sealed class FloatingButtonTests
{
    private static readonly WindowTarget A = new(1, 101, 1, @"C:\A\game.exe", "A");
    private static readonly WindowTarget B = new(2, 102, 2, @"C:\B\game.exe", "B");
    private static readonly WindowTarget C = new(3, 103, 3, @"C:\C\game.exe", "C");

    [Fact]
    public void FirstTickRestoresButtonAndLockIndicatorUsesSameWindow() => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.GameB.ButtonOpacity = .6;
        var initial = s.Bounds;
        s.Foreground = B;
        s.Button.CompletePress(s.Down());
        Assert.NotEqual(initial.Left, s.Bounds.Left);
        Assert.Equal(.6, s.Button.Opacity);

        s.Foreground = A;
        s.Tracker.Refresh();
        Assert.Equal(initial, s.Bounds);
        Assert.Equal(s.Settings.ButtonOpacity, s.Button.Opacity);
        Assert.Equal(System.Windows.Visibility.Collapsed, s.Button.LockDot.Visibility);
        Assert.True(s.Tracker.TryLock(A));
        s.Foreground = B;
        s.StateA = WindowAvailability.Temporary;
        s.Tracker.Refresh();
        Assert.Equal(initial, s.Bounds);
        Assert.Equal(System.Windows.Visibility.Visible, s.Button.LockDot.Visibility);
        Assert.Same(System.Windows.Media.Brushes.Orange, s.Button.LockDot.Fill);
        s.StateA = WindowAvailability.Available;
        s.Tracker.Refresh();
        Assert.Same(System.Windows.Media.Brushes.Turquoise, s.Button.LockDot.Fill);
        s.AssertOutput(1, B);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DragBeforeNextSampleUsesPressedGame(bool snap) => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.GameA.AutoSnap = !snap;
        s.GameB.AutoSnap = snap;
        s.GameB.ButtonSize = 88;
        s.Refresh();
        var before = s.Bounds;
        s.Foreground = B; // No 150 ms tick before down.
        var samples = s.Samples;
        s.Down();
        Assert.Equal(samples + 1, s.Samples);
        Assert.Equal(before, s.Bounds);
        Assert.Equal(B, Assert.Single(s.Captures));
        var point = s.At(0.4);
        s.Button.UpdatePress(point);
        Assert.InRange(Math.Abs(s.Bounds.Left + s.Bounds.Width / 2 - point.X), 0, 1);
        Assert.Equal(88, s.Button.Width);
        s.Button.CompletePress(point);
        s.Advance(140);

        if (snap)
        {
            Assert.Equal("Left", s.GameB.SnapSide);
            Assert.Equal(0, s.GameB.HorizontalPositionFraction);
            Assert.Equal(s.Work.Left, s.Bounds.Left);
        }
        else
        {
            Assert.InRange(s.GameB.HorizontalPositionFraction!.Value, 0.30, 0.45);
            Assert.InRange(Math.Abs(s.Bounds.Left + s.Bounds.Width / 2 - point.X), 0, 1);
        }
        Assert.Equal(1, s.PositionChanges);
        Assert.Null(s.GameA.HorizontalPositionFraction);
        Assert.Equal(0.8, s.Settings.HorizontalPositionFraction);
        s.AssertOutput(0);
        s.AssertRestartPosition();
    });

    [Theory]
    [InlineData("switch")]
    [InlineData("cancel")]
    [InlineData("delete")]
    [InlineData("rebind")]
    [InlineData("lock")]
    public void DragKeepsOriginalOwnerOrDiscardsObsoletePosition(string action) => Sta.Run(() =>
    {
        using var s = new Scenario();
        if (action == "lock")
            Assert.True(s.Tracker.TryLock(B));
        else
            s.Foreground = B;
        s.Down();
        Assert.Equal(B, Assert.Single(s.Captures));
        var point = s.At(0.4);
        s.Button.UpdatePress(point);
        if (action == "switch")
            s.Foreground = C;
        if (action == "delete")
        {
            Assert.True(s.Settings.Profiles.Remove(s.GameB));
            s.Settings.AddProfile(B.ExecutablePath!);
        }
        if (action == "rebind")
            Assert.True(s.Settings.Rebind(s.GameB, @"C:\D\game.exe"));
        var during = s.Bounds;
        s.Refresh();
        Assert.Equal(during, s.Bounds);
        if (action == "cancel")
            s.Button.CancelPress();
        else
            s.Button.CompletePress(point);
        s.Advance(140);
        Assert.Equal(0.8, s.Settings.HorizontalPositionFraction);
        Assert.Null(s.GameA.HorizontalPositionFraction);
        Assert.Equal(0.2, s.GameC.HorizontalPositionFraction);
        if (action is "switch" or "lock")
        {
            Assert.Equal(1, s.PositionChanges);
            Assert.InRange(s.GameB.HorizontalPositionFraction!.Value, 0.30, 0.45);
        }
        else
        {
            Assert.Equal(0, s.PositionChanges);
            Assert.Null(s.GameB.HorizontalPositionFraction);
            Assert.Null(s.Settings.Find(B.ExecutablePath)?.HorizontalPositionFraction);
        }
        if (action == "switch")
            Assert.Equal(s.Work.Left + (int)Math.Round(0.2 * (s.Work.Width - s.Bounds.Width)), s.Bounds.Left);
        s.AssertOutput(0);
        s.AssertRestartPosition();
    });

    [Theory]
    [InlineData("tap", true, false)]
    [InlineData("tap", false, true)]
    [InlineData("cancel", true, true)]
    [InlineData("cancel", false, false)]
    [InlineData("drag", true, false)]
    [InlineData("drag", false, true)]
    [InlineData("switch", true, false)]
    public void InterruptedSnapUsesLatestEndpoint(string action, bool left, bool peek) => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.GameA.AutoPeek = peek;
        s.Refresh();
        s.Down();
        s.Button.CompletePress(s.At(left ? 0.35 : 0.65));
        s.Advance(60);
        var middle = s.Bounds;
        Assert.True(middle.Left > s.Work.Left && middle.Right < s.Work.Right);
        var point = s.Down();
        s.Advance(140); // Old endpoint must not move a stationary press.
        Assert.Equal(middle, s.Bounds);
        if (action == "switch")
        {
            s.Foreground = C;
            s.Refresh();
        }
        if (action == "drag")
        {
            left = !left;
            point = s.At(left ? 0.35 : 0.65);
        }
        if (action == "cancel")
            s.Button.CancelPress();
        else
            s.Button.CompletePress(point);
        s.Advance(140);
        Assert.Equal(left ? "Left" : "Right", s.GameA.SnapSide);
        if (action == "switch")
            Assert.Equal(s.Work.Left + (int)Math.Round(0.2 * (s.Work.Width - s.Bounds.Width)), s.Bounds.Left);
        else
            Assert.Equal(left ? s.Work.Left : s.Work.Right - s.Bounds.Width, s.Bounds.Left);
        Assert.Equal(action == "drag" ? 2 : 1, s.PositionChanges);
        s.AssertOutput(action is "tap" or "switch" ? 1 : 0);
        s.AssertRestartPosition();
    });

    [Theory]
    [InlineData(96)]
    [InlineData(192)]
    public void InterruptedSnapRecalculatesForChangedPixelSize(int dpi) => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.Down();
        s.Button.CompletePress(s.At(0.65));
        s.Advance(60);
        var point = s.Down();
        // Simulate the physical size change delivered by WPF on a DPI transition.
        int size = (int)s.Button.Width * dpi / 96;
        Assert.True(NativeMethods.SetWindowPos(new WindowInteropHelper(s.Button).Handle, 0, 0, 0, size, size,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder));
        Assert.Equal(size, s.Bounds.Width);
        s.Button.CompletePress(point);
        s.Advance(140);
        Assert.Equal(s.Work.Right, s.Bounds.Right);
        s.AssertOutput(1);
    });

    [Fact]
    public void NewGameDragTakesOverInterruptedSnap() => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.Down();
        s.Button.CompletePress(s.At(0.35));
        s.Advance(60);
        var middle = s.Bounds;
        s.Foreground = B;
        s.Down();
        Assert.Equal(middle, s.Bounds);
        s.Button.CompletePress(s.At(0.4));
        var free = s.Bounds;
        s.Advance(140);
        Assert.Equal(free, s.Bounds);
        Assert.Equal([A, B], s.Captures);
        Assert.Equal("Left", s.GameA.SnapSide);
        Assert.InRange(s.GameB.HorizontalPositionFraction!.Value, 0.30, 0.45);
        s.AssertOutput(0);
        s.AssertRestartPosition();
    });

    [Fact]
    public void TuckedTouchCanDragForNewGameWithoutStartingCapture() => Sta.Run(() =>
    {
        using var s = new Scenario();
        var monitors = MonitorService.Enumerate();
        var outer = monitors.MaxBy(m => m.Bounds.Right)!;
        var left = outer.WorkArea.Right < outer.Bounds.Right;
        if (left)
            outer = monitors.MinBy(m => m.Bounds.Left)!;
        s.GameA.SnapSide = left ? "Left" : "Right";
        s.GameA.MonitorDeviceName = outer.DeviceName;
        s.GameA.AutoPeek = true;
        s.Refresh();
        s.Button.MoveToDockedPosition(tuck: true, animate: true);
        s.Advance(140);
        Assert.True(left ? s.Bounds.Left < outer.Bounds.Left : s.Bounds.Right > outer.Bounds.Right);
        var reveal = s.Down(touch: 1);
        s.Button.CompletePress(reveal);
        Assert.Equal(left ? outer.WorkArea.Left : outer.WorkArea.Right - s.Bounds.Width, s.Bounds.Left);
        Assert.Empty(s.Captures);
        Assert.Equal(0, s.PositionChanges);
        s.Button.MoveToDockedPosition(tuck: true, animate: true);
        s.Advance(140);
        s.Button.MoveToDockedPosition(tuck: false, animate: true);
        s.Advance(60);
        s.Foreground = B;
        s.Down(touch: 2);
        s.Button.CompletePress(s.At(0.4));
        Assert.Empty(s.Captures);
        Assert.InRange(s.GameB.HorizontalPositionFraction!.Value, 0.30, 0.45);
        Assert.Null(s.GameA.HorizontalPositionFraction);
        s.AssertOutput(0);
    });

    [Fact]
    public void TouchHoldOpensOnceAndMouseHoldStillCaptures() => Sta.Run(() =>
    {
        using var s = new Scenario();
        var touch = s.Down(touch: 1);
        s.Advance(499);
        s.Button.OnLongPressTimerTick(null, EventArgs.Empty);
        Assert.Equal(0, s.Opened);
        s.Advance(1);
        s.Button.OnLongPressTimerTick(null, EventArgs.Empty);
        s.Button.CompletePress(touch);
        var mouse = s.Down();
        s.Advance(700);
        s.Button.CompletePress(mouse);
        Assert.Equal(1, s.Opened);
        s.AssertOutput(1);
        Assert.Equal(CaptureInput.Mouse, Assert.Single(s.Files).Input);
    });

    private sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(Milliseconds);
    }

    private sealed class Scenario : IWindowCaptureSource, IDisposable
    {
        private readonly Clock _clock = new();
        private readonly CapturePipeline _pipeline;
        private readonly GamepadService _gamepad = new(null);
        private readonly CaptureSession _session;
        private int _copies;
        public readonly List<WindowTarget> Captures = [];
        public readonly List<CaptureRequest> Files = [];
        public readonly AppSettings Settings = new()
        {
            HorizontalPositionFraction = 0.8, CopyToClipboard = true, AutoPeek = false,
            AutoSnap = false, CropClientArea = false, AutoCropBlackBorders = false,
        };
        public readonly GameProfile GameA, GameB, GameC;
        public readonly WindowTracker Tracker;
        public readonly FloatingButtonWindow Button;
        public readonly Rect Work = MonitorService.GetPrimaryOrFirst()!.WorkArea;
        public WindowTarget Foreground = A;
        public WindowAvailability StateA;
        public int PositionChanges, Samples, Opened;
        public Rect Bounds => ReadBounds(Button);

        public Scenario()
        {
            GameA = Settings.AddProfile(A.ExecutablePath!);
            GameA.AutoSnap = true;
            GameB = Settings.AddProfile(B.ExecutablePath!);
            GameC = Settings.AddProfile(C.ExecutablePath!);
            GameC.HorizontalPositionFraction = 0.2;
            Tracker = new(() => { Samples++; return (Foreground, false); },
                target => A.SameInstance(target) ? StateA : WindowAvailability.Available);
            _pipeline = new(this, (request, _) => { Files.Add(request); return Task.FromResult("test.png"); },
                _ => { _copies++; return Task.CompletedTask; }, _ => { });
            _session = new(Settings, Tracker, _gamepad, _pipeline, _ => { }, () => false, Apply);
            Button = Show(Settings);
            Refresh();
        }

        private void Apply(WindowSnapshot window, AppSettings effective, GameProfile? profile) =>
            Button.ApplySettings(effective, window.Locked != null, window.Failure == null);

        public void Refresh() => _session.Refresh();

        private FloatingButtonWindow Show(AppSettings settings)
        {
            var window = new FloatingButtonWindow(settings.Resolve(Tracker.Observe().DisplayTarget?.ExecutablePath),
                settings, Tracker.Observe, Begin, () => PositionChanges++, () => Opened++, Refresh, _clock);
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.IsLoaded);
            return window;
        }

        private Candidate Begin(CaptureInput input, DateTimeOffset at, WindowSnapshot window)
        {
            var candidate = _session.BeginCapture(input, at, window);
            candidate.FrameSettled.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            return candidate;
        }

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, bool cropClient, Action<int, int> reserve,
            CancellationToken cancellationToken)
        {
            Captures.Add(target);
            reserve(1, 1);
            return Task.FromResult(new CapturedFrame(1, 1, [1, 2, 3, 255]));
        }

        public Point Down(int? touch = null)
        {
            var rect = Bounds;
            var point = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            Button.BeginPress(point, touch);
            return point;
        }

        public Point At(double fraction) => new(Work.Left + (int)(Work.Width * fraction), Work.Top + Work.Height / 3);

        public void Advance(int milliseconds)
        {
            _clock.Milliseconds += milliseconds;
            Button.AdvanceAnimation();
        }

        private static Rect ReadBounds(FloatingButtonWindow window)
        {
            Assert.True(NativeMethods.GetWindowRect(new WindowInteropHelper(window).Handle, out var rect));
            return rect;
        }

        public void AssertOutput(int count, WindowTarget? expected = null)
        {
            _pipeline.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.Equal(count, Files.Count);
            Assert.Equal(count, _copies);
            Assert.All(Files, file => Assert.Equal(expected ?? A, file.Target));
        }

        public void AssertRestartPosition()
        {
            var before = Bounds;
            Button.StopInput();
            var path = Path.Combine(Path.GetTempPath(), $"SnapEdge-{Guid.NewGuid():N}.json");
            try
            {
                var disk = new SettingsService(path);
                disk.SaveAsync(Settings).GetAwaiter().GetResult();
                var settings = disk.LoadAsync().GetAwaiter().GetResult();
                var restarted = Show(settings);
                try { Assert.Equal(before, ReadBounds(restarted)); }
                finally { restarted.Close(); }
            }
            finally { File.Delete(path); }
        }

        public void Dispose()
        {
            _session.StopInput();
            Button.Close();
            Tracker.Dispose();
            _gamepad.ShutdownAsync().GetAwaiter().GetResult();
            _pipeline.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
    }
}
