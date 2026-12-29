using System.Collections.Concurrent;
using SnapEdge.Core;
using Xunit;

namespace SnapEdge.Core.Tests;

public sealed class CapturePipelineTests
{
    private static readonly DateTimeOffset BeforeMidnight = new(2026, 12, 29, 23, 59, 59, 987, TimeSpan.FromHours(8));
    private static readonly WindowTarget GameA = new(1, 101, 1, @"C:\A\game.exe", "Scene A");
    private static readonly WindowTarget GameB = new(2, 102, 2, @"C:\B\game.exe", "Scene B");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static CaptureRequest Request(long id, CaptureInput input = CaptureInput.Touch) =>
        CaptureRequest.Freeze(id, input, BeforeMidnight, GameA, 1, new AppSettings
        {
            AutoCropBlackBorders = false,
            CopyToClipboard = true,
            SaveDirectory = @"D:\Test",
        });

    private sealed class Source(Func<WindowTarget, CancellationToken, Task<CapturedFrame>> get,
        int width = 4, int height = 3) : IWindowCaptureSource
    {
        public int Calls;
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, bool cropClient, Action<int, int> reserve, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            reserve(width, height);
            return get(target, token);
        }
    }

    private static CapturedFrame Frame(byte value) =>
        new(4, 3, Enumerable.Repeat(value, 48).ToArray(), new CropRectangle(1, 1, 2, 1));

    [Theory]
    [InlineData(true, "tap")]
    [InlineData(false, "tap")]
    [InlineData(true, "drag")]
    [InlineData(false, "drag")]
    [InlineData(true, "hold")]
    [InlineData(false, "hold")]
    [InlineData(false, "lost")]
    [InlineData(true, "lost")]
    public async Task OnePressOneOriginalFrame(bool early, string action)
    {
        var log = new ConcurrentQueue<string>();
        var started = Signal();
        var deliver = Signal();
        var current = GameA;
        var source = new Source(async (target, _) =>
        {
            log.Enqueue("start " + target.Title);
            started.SetResult();
            await deliver.Task; // deliberately ignore cancellation to exercise late deliveries
            log.Enqueue("pixels A");
            return Frame(1);
        });
        var queue = new CapturePipeline(source, (request, frame) =>
        {
            log.Enqueue($"write {request.Target.Title} #{frame.BgraPixels[0]}");
            return Task.FromResult("file");
        }, frame => { log.Enqueue("copy"); return Task.CompletedTask; }, n => log.Enqueue(n.Outcome.ToString()));
        Candidate? job = null;
        int opened = 0;
        var gesture = new PressGesture(input => job = queue.Begin(Request(1, input) with { Target = current }), () => opened++);
        log.Enqueue("down");
        Assert.True(gesture.Down(3));
        Assert.False(gesture.Down(null));
        Assert.False(gesture.Down(4));
        gesture.Up(4, 1);
        gesture.Lost(null);
        await started.Task.WaitAsync(Limit);
        if (early)
        {
            deliver.SetResult();
            await job!.FrameSettled.WaitAsync(Limit);
            Assert.Equal(["down", "start Scene A", "pixels A"], log);
        }
        current = GameB;
        if (action == "drag")
        {
            Assert.False(gesture.Move(3, 7.9, 0));
            Assert.True(gesture.Move(3, 8, 0));
            Assert.True(gesture.Move(3, 0, 0));
        }
        if (action == "hold")
        {
            gesture.Tick(499);
            Assert.Equal(0, opened);
            if (early) gesture.Tick(500);
        }
        if (action == "lost") gesture.Lost(3);
        log.Enqueue("up");
        gesture.Up(3, action == "hold" ? 500 : 120);
        gesture.Up(3, 510);
        gesture.Tick(530);
        gesture.Lost(3);
        if (!early) deliver.SetResult();
        await queue.StopAsync().WaitAsync(Limit);
        Assert.Equal(1, source.Calls);
        Assert.Equal(action == "hold" ? 1 : 0, opened);
        List<string> expected = ["down", "start Scene A"];
        expected.AddRange(early ? ["pixels A", "up"] : ["up", "pixels A"]);
        if (action == "tap") expected.AddRange(["write Scene A #1", "copy", "Saved"]);
        Assert.Equal(expected, log);
        Assert.Equal(0, queue.ReservedBytes);
    }

    [Fact]
    public void RightClickRevealAndMouseHoldHaveDistinctActions()
    {
        int opened = 0, confirmed = 0, begins = 0;
        var gesture = new PressGesture(_ =>
        {
            begins++;
            return new Candidate(ok => { if (ok) confirmed++; });
        }, () => opened++);
        gesture.RightClick();
        gesture.Down(1, revealOnly: true);
        gesture.Up(1, 100);
        Assert.Equal(0, begins);
        gesture.Down(null);
        gesture.Tick(2000);
        gesture.Up(null, 2500);
        Assert.Equal((1, 1, 1), (opened, confirmed, begins));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TimeoutIsReportedOnlyWhenConfirmed(bool confirm)
    {
        var notices = new ConcurrentQueue<CaptureNotice>();
        var queue = new CapturePipeline(new Source((_, _) => throw new TimeoutException()),
            (_, _) => throw new Exception(), _ => throw new Exception(), notices.Enqueue);
        var job = queue.Begin(Request(1));
        await job.FrameSettled.WaitAsync(Limit);
        Assert.Empty(notices);
        if (confirm) job.Confirm(); else job.Cancel();
        job.Cancel();
        job.Confirm();
        await queue.StopAsync().WaitAsync(Limit);
        if (confirm) Assert.Equal(CaptureOutcome.CaptureFailed, Assert.Single(notices).Outcome);
        else Assert.Empty(notices);
        Assert.Equal(0, queue.ReservedBytes);
    }

    [Fact]
    public async Task SlowFirstWriteDoesNotDelayNewFramesAndDrainsFrozenRequests()
    {
        var firstWriting = Signal();
        var release = Signal();
        var ids = new ConcurrentQueue<(long, byte, int, string, long)>();
        var notices = new ConcurrentQueue<CaptureNotice>();
        var copied = new List<byte>();
        byte sequence = 0;
        var source = new Source((_, _) => Task.FromResult(Frame(++sequence)));
        var queue = new CapturePipeline(source, async (request, frame) =>
        {
            if (request.Id == 1)
            {
                firstWriting.SetResult();
                await release.Task;
            }
            var path = request.Archive.Preview(request.TriggeredAt);
            ids.Enqueue((request.Id, frame.BgraPixels[0], frame.Width, path, request.SettingsVersion));
            return path;
        }, frame => { copied.Add(frame.BgraPixels[0]); return Task.CompletedTask; }, notices.Enqueue, capacity: 3);
        var settings = new AppSettings { CopyToClipboard = true, SaveDirectory = @"D:\Old", AutoCropBlackBorders = false };
        settings.AddProfile(GameA.ExecutablePath!, true).DisplayName = "千恋＊万花";
        var frozen = CaptureRequest.Freeze(1, CaptureInput.Touch, BeforeMidnight, GameA, 12, settings);
        queue.Begin(frozen).Confirm();
        await firstWriting.Task.WaitAsync(Limit);
        var second = queue.Begin(frozen with { Id = 2 });
        second.Confirm();
        await second.FrameSettled.WaitAsync(Limit);
        settings.CropClientArea = false;
        settings.SaveDirectory = @"D:\New";
        settings.Profiles.Clear();
        var third = queue.Begin(CaptureRequest.Freeze(3, CaptureInput.Gamepad, BeforeMidnight.AddSeconds(1), GameB, 13, settings));
        third.Confirm();
        await third.FrameSettled.WaitAsync(Limit);
        Assert.Equal(3, source.Calls);
        Assert.Empty(ids);
        queue.Begin(Request(4)).Cancel();
        queue.Begin(Request(5)).Confirm();
        Assert.Equal(CaptureOutcome.Busy, Assert.Single(notices).Outcome);
        var drain = queue.StopAsync();
        Assert.False(drain.IsCompleted);
        release.SetResult();
        await drain.WaitAsync(Limit);
        Assert.True(queue.StopAsync().IsCompleted);
        Assert.Equal(0, queue.Pending);
        Assert.Equal(0, queue.ReservedBytes);
        var old = @"D:\Old\千恋＊万花\2026-12-29\SnapEdge_20261229_235959_987.png";
        Assert.Equal([(1L, (byte)1, 2, old, 12L), (2L, (byte)2, 2, old, 12L),
            (3L, (byte)3, 4, @"D:\New\SnapEdge_20261230_000000_987.png", 13L)], ids.OrderBy(x => x.Item1));
        Assert.Equal(3, copied.Last());
        Assert.Equal(3, notices.Count(n => n.Outcome == CaptureOutcome.Saved));
    }

    [Fact]
    public async Task LaterGamepadSurvivesTouchDragAndOldFramesCannotRewindClipboard()
    {
        var releaseOld = Signal();
        var notices = new ConcurrentQueue<CaptureNotice>();
        var copies = new List<byte>();
        var source = new Source(async (target, _) =>
        {
            if (target == GameA) await releaseOld.Task;
            return Frame((byte)target.Handle);
        });
        var queue = new CapturePipeline(source, (_, _) => Task.FromResult("ok"),
            frame => { copies.Add(frame.BgraPixels[0]); return Task.CompletedTask; }, notices.Enqueue);
        var gesture = new PressGesture(_ => queue.Begin(Request(1)), () => throw new Exception());
        gesture.Down(1);
        var pad = queue.Begin(Request(2, CaptureInput.Gamepad) with { Target = GameB });
        pad.Confirm();
        await pad.Completion.WaitAsync(Limit);
        gesture.Move(1, 10, 0);
        gesture.Up(1, 400);
        Assert.Equal(2, Assert.Single(notices).Id);

        var old = queue.Begin(Request(3));
        old.Confirm();
        var recent = queue.Begin(Request(4) with { Target = GameB });
        recent.Confirm();
        await recent.Completion.WaitAsync(Limit);
        releaseOld.SetResult();
        await queue.StopAsync().WaitAsync(Limit);
        Assert.Equal([2L, 4L, 3L], notices.Select(n => n.Id));
        Assert.Equal(new byte[] { 2, 2 }, copies);
    }

    [Fact]
    public async Task FailuresAreIsolatedAndFeedbackIsPerRequest()
    {
        var notices = new ConcurrentQueue<CaptureNotice>();
        var source = new Source((_, _) => Task.FromResult(Frame(1)));
        int copied = 0;
        var queue = new CapturePipeline(source,
            (r, _) => r.Id == 1 ? throw new IOException("full") : Task.FromResult("saved.png"),
            _ => ++copied == 1 ? throw new InvalidOperationException() : Task.CompletedTask, notices.Enqueue);
        for (int i = 1; i <= 4; i++)
        {
            var job = queue.Begin(Request(i) with { Feedback = i == 4 });
            job.Confirm();
            await job.Completion.WaitAsync(Limit);
        }
        await queue.StopAsync().WaitAsync(Limit);
        Assert.Equal([CaptureOutcome.SaveFailed, CaptureOutcome.CopyFailed, CaptureOutcome.Saved], notices.Select(n => n.Outcome));
        Assert.Equal(3, copied);
    }

    [Theory]
    [InlineData(1920, 1080, 10)]
    [InlineData(3840, 2160, 3)]
    public async Task PixelPressureIsBoundedAndRecovers(int width, int height, int accepted)
    {
        var release = Signal();
        var notices = new ConcurrentQueue<CaptureNotice>();
        var source = new Source((_, _) =>
        {
            var pixels = new byte[checked(width * height * 4)];
            pixels.AsSpan().Fill(55);
            return Task.FromResult(new CapturedFrame(width, height, pixels, new(1, 1, width - 2, height - 2)));
        }, width, height);
        var queue = new CapturePipeline(source, async (_, _) => { await release.Task; return "ok"; },
            _ => Task.CompletedTask, notices.Enqueue);
        var jobs = new List<Candidate>();
        for (int i = 1; i <= accepted + 1; i++)
        {
            var job = queue.Begin(Request(i));
            jobs.Add(job);
            job.Confirm();
            await job.FrameSettled.WaitAsync(Limit);
        }
        await jobs.Last().Completion.WaitAsync(Limit);
        Assert.Equal(accepted, queue.Pending);
        Assert.Equal(accepted * (long)width * height * 16, queue.ReservedBytes);
        Assert.Equal(CaptureOutcome.Busy, Assert.Single(notices).Outcome);
        release.SetResult();
        await Task.WhenAll(jobs.Select(x => x.Completion)).WaitAsync(Limit);
        queue.Begin(Request(100)).Confirm();
        await queue.StopAsync().WaitAsync(Limit);
        Assert.Equal(accepted + 1, notices.Count(x => x.Outcome == CaptureOutcome.Saved));
        Assert.Equal(0, queue.ReservedBytes);
    }

    [Theory]
    [InlineData("dimensions")]
    [InlineData("missing client")]
    [InlineData("bad client")]
    [InlineData("overflow")]
    public async Task UnsafeFrameCannotReachDiskOrClipboard(string fault)
    {
        var source = new Source((_, _) => Task.FromResult(fault switch
        {
            "dimensions" => Frame(1) with { Width = 3 },
            "missing client" => Frame(1) with { ClientCrop = null },
            _ => Frame(1) with { ClientCrop = new CropRectangle(2, 1, 3, 2) },
        }), fault == "overflow" ? int.MaxValue : 4, fault == "overflow" ? int.MaxValue : 3);
        var notices = new ConcurrentQueue<CaptureNotice>();
        var queue = new CapturePipeline(source, (_, _) => throw new Exception(), _ => throw new Exception(), notices.Enqueue);
        var job = queue.Begin(Request(1));
        job.Confirm();
        await queue.StopAsync().WaitAsync(Limit);
        Assert.Equal(CaptureOutcome.CaptureFailed, Assert.Single(notices).Outcome);
        Assert.Equal(0, queue.ReservedBytes);
    }

    [Fact]
    public async Task ConfirmedPixelsSurviveWindowDestructionAndRelock()
    {
        var alive = true;
        var selection = new WindowSelection(t => t == GameA && !alive ? WindowAvailability.Invalid : WindowAvailability.Available);
        selection.Sample(GameB);
        Assert.True(selection.TryLock(GameA));
        var frozen = Request(7) with { Target = selection.Resolve(true)! };
        var writing = Signal();
        var release = Signal();
        var notices = new ConcurrentQueue<CaptureNotice>();
        var queue = new CapturePipeline(new Source((target, _) => Task.FromResult(Frame((byte)target.Handle))),
            async (request, frame) =>
            {
                writing.SetResult();
                await release.Task;
                return $"{request.Target.Title}-{frame.BgraPixels[0]}";
            }, _ => Task.CompletedTask, notices.Enqueue);
        queue.Begin(frozen).Confirm();
        await writing.Task.WaitAsync(Limit);
        alive = false;
        selection.Sample(GameB);
        Assert.Null(selection.Resolve(true));
        Assert.True(selection.TryLock(GameB));
        release.SetResult();
        await queue.StopAsync().WaitAsync(Limit);
        Assert.Equal("Scene A-1", Assert.Single(notices).Message);
    }

    [Fact]
    public async Task StopCancelsUnconfirmedButJoinsLateFaultAndLimitsActiveGpuSessions()
    {
        var started = Signal();
        var canceled = Signal();
        var finish = Signal();
        var source = new Source(async (_, token) =>
        {
            using var registration = token.Register(() => canceled.TrySetResult());
            started.SetResult();
            await finish.Task;
            throw new IOException();
        });
        var notices = new ConcurrentQueue<CaptureNotice>();
        var queue = new CapturePipeline(source, (_, _) => throw new Exception(), _ => throw new Exception(),
            notices.Enqueue, captureLimit: 1);
        queue.Begin(Request(1));
        await started.Task.WaitAsync(Limit);
        queue.Begin(Request(2)).Confirm();
        var drain = queue.StopAsync();
        await canceled.Task.WaitAsync(Limit);
        Assert.False(drain.IsCompleted);
        finish.SetResult();
        await drain.WaitAsync(Limit);
        Assert.Equal(1, source.Calls);
        Assert.Equal(CaptureOutcome.Busy, Assert.Single(notices).Outcome);
        Assert.Equal(0, queue.ReservedBytes);
    }
}
