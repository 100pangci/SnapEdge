using System.Collections.Concurrent;
using SnapEdge.App.Services;
using SnapEdge.Core;

namespace SnapEdge.App.Tests;

public sealed class CaptureSessionTests
{
    private static readonly WindowTarget A = new(91, 1, 10, @"C:\A\game.exe", "Game A", 1, 1);
    private static readonly WindowTarget B = new(92, 2, 20, @"C:\B\game.exe", "Game B", 2, 2);
    private const PadButton ChordA = PadButton.LeftShoulder | PadButton.X;
    private const PadButton ChordB = PadButton.Back | PadButton.Y;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActiveRefreshBetweenTicksRestoresFirstGameImmediately(bool configureB) => Sta.Run(() =>
    {
        using var s = new Scenario();
        if (!configureB)
            s.Settings.Profiles.Remove(s.ProfileB);
        s.Tick();
        s.AssertGameA();
        s.Foreground = B;
        s.Session.Refresh(); // button up before the next timer tick
        var state = s.Applied.Last();
        Assert.Equal(B, state.View.Target);
        Assert.Equal(configureB ? .7 : .5, state.Effective.HorizontalPositionFraction);
        Assert.Equal(configureB ? ChordB : PadChord.Recommended, s.Pad.Options.Binding);
        Assert.Equal(configureB, s.Pad.Options.ScopeKey != null);
        s.Send(0);
        var delayed = s.Sample(ChordB);
        Assert.Equal(configureB ? 2 : 0, delayed.Result.TriggerMask);

        s.Foreground = A;
        s.Tick();
        s.AssertGameA();
        s.Deliver(delayed);
        s.Send(0);
        var armed = s.Pad.Options;
        s.Tick();
        Assert.Same(armed, s.Pad.Options);
        Assert.Equal(3, s.Applied.Count);
        Assert.Equal(4, s.Observations);
        s.Foreground = A with { Title = "chapter two" };
        s.Tick();
        Assert.Same(armed, s.Pad.Options);
        Assert.Contains("chapter two", s.Applied.Last().View.Status);
        s.Send(ChordA);
        s.AssertOneCapture(s.Foreground);
    });

    [Fact]
    public void ObserveDoesNotPublishOrConsumeNextChange() => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.Tick();
        s.Foreground = B;
        var down = s.Windows.Observe();
        var candidate = s.Session.BeginCapture(CaptureInput.Mouse, DateTimeOffset.UnixEpoch, down);
        Assert.Single(s.Applied);
        s.AssertGameA();
        s.Tick();
        Assert.Equal(B, s.Applied.Last().View.Target);
        Assert.Equal(ChordB, s.Pad.Options.Binding);
        s.ProfileB.CopyToClipboard = false;
        s.Foreground = A;
        s.Session.SettingsChanged();
        candidate.Confirm();
        s.AssertOneCapture(B);
    });

    [Theory]
    [InlineData(WindowAvailability.Temporary, "恢复")]
    [InlineData(WindowAvailability.Invalid, "重新选择")]
    public void UnavailableLockReportsOncePerChordWithoutCapturing(WindowAvailability unavailable, string reason) =>
        Sta.Run(() =>
        {
            using var s = new Scenario();
            Assert.True(s.Windows.TryLock(A));
            s.Foreground = B;
            s.StateA = unavailable;
            s.Tick();
            var view = s.Applied.Last().View;
            Assert.Equal(A, view.Locked);
            Assert.Null(view.Target);
            Assert.Contains(reason, view.Failure);
            Assert.Equal(ChordA, s.Pad.Options.Binding);
            s.Send(0);
            s.Send(ChordB);
            s.Send(ChordA, slot: 1);
            Assert.Empty(s.Notices);
            s.Send(ChordA);
            s.Tick();
            s.Send(ChordA);
            s.Send(PadButton.X);
            s.Send(ChordA);
            Assert.Single(s.Notices);
            s.Send(0);
            s.Send(ChordA);
            Assert.Equal(2, s.Notices.Count);
            Assert.All(s.Notices, n =>
            {
                Assert.Equal(CaptureOutcome.CaptureFailed, n.Outcome);
                Assert.Contains(reason, n.Message);
            });
            s.AssertNoCapture();
        });

    [Theory]
    [InlineData(WindowAvailability.Temporary)]
    [InlineData(WindowAvailability.Invalid)]
    public void LockLostAtDeliveryRequiresReleaseAndDestroyedLockNeedsReselection(WindowAvailability state) =>
        Sta.Run(() =>
        {
            using var s = new Scenario();
            Assert.True(s.Windows.TryLock(A));
            s.Foreground = B;
            s.Send(0);
            var sampled = s.Sample(ChordA);
            s.StateA = state;
            s.Deliver(sampled);
            Assert.Equal(CaptureOutcome.CaptureFailed, Assert.Single(s.Notices).Outcome);
            s.Send(0);
            var late = s.Sample(ChordA);
            s.StateA = WindowAvailability.Available;
            var live = A;
            if (state == WindowAvailability.Invalid)
            {
                live = A with { Generation = 7 };
                s.Foreground = live;
                Assert.Null(s.Windows.Refresh().Target);
                Assert.True(s.Windows.TryLock(live));
            }
            s.Foreground = B;
            s.Tick();
            s.Deliver(late);
            s.Send(ChordA);
            Assert.Empty(s.Frames);
            s.Send(0);
            s.Send(ChordA);
            s.AssertOneCapture(live);
            Assert.Single(s.Notices, n => n.Outcome == CaptureOutcome.CaptureFailed);
        });

    [Fact]
    public void ChangingLockBindingOrForegroundDropsQueuedChords() => Sta.Run(() =>
    {
        using var s = new Scenario();
        s.Tick();
        s.Send(0);
        var delayed = s.Sample(ChordA);
        s.Foreground = B;
        s.Deliver(delayed); // foreground changed, no intervening timer
        Assert.Equal(B, s.Applied.Last().View.Target);
        s.Send(0);
        delayed = s.Sample(ChordB);
        s.ProfileB.Binding = ChordA;
        s.Session.SettingsChanged();
        s.Deliver(delayed);
        Assert.True(s.Windows.TryLock(A));
        s.StateA = WindowAvailability.Invalid;
        s.Tick();
        s.Send(0);
        delayed = s.Sample(ChordA);
        Assert.True(s.Windows.TryLock(B));
        s.Deliver(delayed);
        s.Send(0);
        delayed = s.Sample(ChordA);
        s.Windows.Unlock();
        s.Deliver(delayed);
        s.Foreground = null;
        s.Tick();
        Assert.Equal(B, s.Applied.Last().View.Target);
        Assert.Null(s.Pad.Options.ScopeKey);
        s.Send(0);
        s.Send(ChordA);
        s.AssertNoCapture();
        Assert.Empty(s.Notices);
    });

    [Fact]
    public void PausedDisabledAndReconnectedPadsCannotReplayFailure() => Sta.Run(() =>
    {
        using var s = new Scenario();
        Assert.True(s.Windows.TryLock(A));
        s.Foreground = B;
        s.StateA = WindowAvailability.Temporary;
        s.Tick();
        s.Send(0);
        var sampled = s.Sample(ChordA);
        s.Own = true;
        s.Foreground = null;
        s.Deliver(sampled);
        s.Send(0);
        s.Send(ChordA);
        s.Own = false;
        s.Editing = true;
        s.Session.Refresh();
        s.Send(0);
        s.Send(ChordA);
        s.Editing = false;
        s.Session.Refresh();
        s.Pad.SetRecording(true);
        s.Send(0);
        s.Send(ChordA);
        s.Pad.SetRecording(false);
        s.ProfileA.Binding = PadButton.None;
        s.Session.SettingsChanged();
        s.Send(0);
        s.Send(ChordA);
        s.ProfileA.Binding = ChordA;
        s.Session.SettingsChanged();
        s.Send(0);
        sampled = s.Sample(ChordA);
        s.Settings.GamepadEnabled = false;
        s.Session.SettingsChanged();
        s.Deliver(sampled);
        s.Send(0);
        s.Send(ChordA);
        s.Settings.GamepadEnabled = true;
        s.Session.SettingsChanged();
        s.Send(0);
        s.Connected = false;
        s.Send(0);
        s.Connected = true;
        s.Clock.Advance(PadPoller.ProbeMilliseconds);
        s.Send(ChordA);
        Assert.Empty(s.Notices);
        s.Send(0);
        s.Send(ChordA);
        s.AssertNoCapture();
        Assert.Equal(CaptureOutcome.CaptureFailed, Assert.Single(s.Notices).Outcome);
    });

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int ms) => _now = _now.AddMilliseconds(ms);
    }

    private sealed class Scenario : IPadStateSource, IWindowCaptureSource, IDisposable
    {
        public readonly AppSettings Settings = new()
        {
            HorizontalPositionFraction = .5, GamepadEnabled = true, GamepadSlot = 2,
            CopyToClipboard = true, AutoCropBlackBorders = false, CropClientArea = false,
            SaveDirectory = Path.Combine(Path.GetTempPath(), $"SnapEdge-{Guid.NewGuid():N}"),
        };
        public readonly GameProfile ProfileA, ProfileB;
        public readonly WindowTracker Windows;
        public readonly GamepadService Pad = new(null);
        public readonly ManualTime Clock = new();
        public readonly CaptureSession Session;
        public readonly List<(WindowSnapshot View, AppSettings Effective, GameProfile? Profile)> Applied = [];
        public readonly ConcurrentQueue<CaptureNotice> Notices = new();
        public readonly ConcurrentQueue<WindowTarget> Frames = new();
        private readonly ConcurrentQueue<CaptureRequest> _writes = new();
        private readonly PadPoller _poller;
        private readonly CapturePipeline _pipeline;
        private PadButton _buttons;
        private int _copies, _slot;
        public int Observations;
        public WindowTarget? Foreground = A;
        public WindowAvailability StateA;
        public bool Own, Editing, Connected = true;

        public Scenario()
        {
            ProfileA = Settings.AddProfile(A.ExecutablePath!);
            ProfileA.HorizontalPositionFraction = .2;
            ProfileA.Binding = ChordA;
            ProfileB = Settings.AddProfile(B.ExecutablePath!);
            ProfileB.HorizontalPositionFraction = .7;
            ProfileB.Binding = ChordB;
            Windows = new(() => { Observations++; return (Foreground, Own); },
                target => A.SameInstance(target) ? StateA : WindowAvailability.Available);
            _poller = new(this, Clock);
            _pipeline = new(this, (request, _) => { _writes.Enqueue(request); return Task.FromResult("test.png"); },
                _ => { _copies++; return Task.CompletedTask; }, Notices.Enqueue);
            Session = new(Settings, Windows, Pad, _pipeline, Notices.Enqueue, () => Editing,
                (snapshot, effective, profile) => Applied.Add((snapshot, effective, profile)));
        }

        public void Tick()
        {
            Clock.Advance(150);
            Windows.Refresh();
        }

        public PadSample? Read(int slot) => Connected ? new((ushort)(slot == _slot ? _buttons : 0)) : null;

        public (PadOptions Options, PadPollResult Result) Sample(PadButton buttons, int slot = 2)
        {
            _slot = slot;
            _buttons = buttons;
            Clock.Advance(PadPoller.SampleMilliseconds);
            return (Pad.Options, _poller.Poll(Pad.Options));
        }

        public void Deliver((PadOptions Options, PadPollResult Result) sample) => Pad.Deliver(sample.Options, sample.Result);
        public void Send(PadButton buttons, int slot = 2) => Deliver(Sample(buttons, slot));

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, bool cropClient, Action<int, int> reserve,
            CancellationToken cancellationToken)
        {
            Frames.Enqueue(target);
            reserve(1, 1);
            return Task.FromResult(new CapturedFrame(1, 1, [1, 2, 3, 255]));
        }

        public void AssertGameA()
        {
            var (view, effective, profile) = Applied.Last();
            Assert.Equal(A, view.Target);
            Assert.Same(ProfileA, profile);
            Assert.Null(view.Failure);
            Assert.Contains(A.Label, view.Status);
            Assert.Equal(.2, effective.HorizontalPositionFraction);
            Assert.Equal(ChordA, Pad.Options.Binding);
            Assert.NotNull(Pad.Options.ScopeKey);
        }

        public void AssertOneCapture(WindowTarget target)
        {
            Drain();
            Assert.Equal(target, Assert.Single(Frames));
            Assert.Equal(target, Assert.Single(_writes).Target);
            Assert.Equal(1, _copies);
        }

        public void AssertNoCapture()
        {
            Drain();
            Assert.Empty(Frames);
            Assert.Empty(_writes);
            Assert.Equal(0, _copies);
            Assert.False(Directory.Exists(Settings.SaveDirectory));
        }

        private void Drain() => _pipeline.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

        public void Dispose()
        {
            Session.StopInput();
            Pad.ShutdownAsync().GetAwaiter().GetResult();
            Drain();
            Windows.Dispose();
        }
    }
}
