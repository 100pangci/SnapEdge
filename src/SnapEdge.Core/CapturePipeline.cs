namespace SnapEdge.Core;

public enum CaptureInput { Mouse, Touch, Gamepad }
public enum CaptureOutcome { Saved, Busy, CaptureFailed, SaveFailed, CopyFailed }

public sealed record CaptureRequest(long Id, CaptureInput Input, DateTimeOffset TriggeredAt,
    WindowTarget Target, long SettingsVersion, ArchivePlan Archive, bool CropClient,
    BlackBorderOptions? BlackBorders, bool Copy, bool Feedback)
{
    public static CaptureRequest Freeze(long id, CaptureInput input, DateTimeOffset at,
        WindowTarget target, long version, AppSettings settings)
    {
        var effective = settings.Resolve(target.ExecutablePath);
        return new(id, input, at, target, version, settings.ArchiveFor(target.ExecutablePath),
            effective.CropClientArea, effective.AutoCropBlackBorders ? effective.ToBlackBorderOptions() : null,
            effective.CopyToClipboard, effective.ShowCaptureFeedback);
    }
}

public sealed record CapturedFrame(int Width, int Height, byte[] BgraPixels, CropRectangle? ClientCrop = null)
{
    public CapturedFrame Crop(CropRectangle area) => area == CropRectangle.Full(Width, Height) ? this :
        new(area.Width, area.Height, PixelBufferCropper.Crop(BgraPixels, Width, Height, area));
}

public interface IWindowCaptureSource
{
    // Reserve the actual item size before creating the frame pool or allocating pixels.
    Task<CapturedFrame> CaptureAsync(WindowTarget target, bool cropClient, Action<int, int> reserve,
        CancellationToken cancellationToken);
}

public sealed record CaptureNotice(long Id, DateTimeOffset At, CaptureOutcome Outcome, string Message);

/// <summary>Only the first decision counts, even if WPF subsequently reports lost capture.</summary>
public sealed class Candidate(Action<bool> decide, Task? frameSettled = null, Task? completion = null)
{
    public Task FrameSettled { get; } = frameSettled ?? Task.CompletedTask;
    public Task Completion { get; } = completion ?? Task.CompletedTask;
    private Action<bool>? _decide = decide;
    public void Confirm() => Interlocked.Exchange(ref _decide, null)?.Invoke(true);
    public void Cancel() => Interlocked.Exchange(ref _decide, null)?.Invoke(false);
}

/// <summary>
/// A fixed number of live requests, including undecided gestures, GPU work and the writer.
/// No backlog of handles. Only confirmed pixels may wait for the single writer.
/// </summary>
public sealed class CapturePipeline(
    IWindowCaptureSource source,
    Func<CaptureRequest, CapturedFrame, Task<string>> save,
    Func<CapturedFrame, Task> copy,
    Action<CaptureNotice> report,
    int capacity = 10, int captureLimit = 3, long byteLimit = 384L << 20)
{
    private sealed class BusyException : Exception;
    private sealed class Job
    {
        public readonly TaskCompletionSource FrameSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Stop = new();
        public readonly TaskCompletionSource<bool> Decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long Bytes;
        public int Width, Height;

        public void Decide(bool confirmed)
        {
            lock (Stop)
            {
                if (Decision.TrySetResult(confirmed) && !confirmed)
                    Stop.Cancel();
            }
        }
    }

    private readonly Lock _gate = new();
    private readonly HashSet<Job> _jobs = [];
    private readonly SemaphoreSlim _writer = new(1);
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _stopping;
    private int _capturing;
    private long _bytes;
    private long _latestCopy;

    public int Pending { get { lock (_gate) return _jobs.Count; } }
    public long ReservedBytes { get { lock (_gate) return _bytes; } }

    public Candidate Begin(CaptureRequest request)
    {
        lock (_gate)
        {
            if (_stopping || _jobs.Count >= capacity || _capturing >= captureLimit)
                return new(confirmed => { if (confirmed) Notify(request, CaptureOutcome.Busy, "截图繁忙，请稍后再试。"); });

            var job = new Job();
            _jobs.Add(job);
            _capturing++;
            // Even creation of the WinRT item and D3D device must stay off the input thread.
            var completion = Task.Run(() => RunAsync(request, job));
            return new(job.Decide, job.FrameSettled.Task, completion);
        }
    }

    private void Reserve(Job job, int width, int height)
    {
        if (width <= 0 || height <= 0 || job.Bytes != 0)
            throw new InvalidOperationException("无法确定截图尺寸。");
        // Source + two worst-case crops + bitmap. During capture this also covers pool/staging.
        long bytes = checked((long)width * height * 4 * 4);
        lock (_gate)
        {
            job.Stop.Token.ThrowIfCancellationRequested();
            if (bytes > byteLimit - _bytes)
                throw new BusyException();
            _bytes += bytes;
            job.Bytes = bytes;
            job.Width = width;
            job.Height = height;
        }
    }

    private async Task RunAsync(CaptureRequest request, Job job)
    {
        try
        {
            CapturedFrame frame;
            try
            {
                try
                {
                    frame = await source.CaptureAsync(request.Target, request.CropClient,
                        (w, h) => Reserve(job, w, h), job.Stop.Token);
                    if (job.Bytes == 0 || frame.Width != job.Width || frame.Height != job.Height ||
                        frame.BgraPixels.Length != checked(frame.Width * frame.Height * 4))
                        throw new InvalidOperationException("画面尺寸发生变化，请重试。");
                }
                finally
                {
                    lock (_gate) _capturing--;
                    job.FrameSettled.SetResult();
                }

                if (!await job.Decision.Task)
                    return;
                await _writer.WaitAsync();
            }
            catch (Exception ex)
            {
                if (await job.Decision.Task)
                {
                    if (ex is BusyException)
                        Notify(request, CaptureOutcome.Busy, "画面过大或截图繁忙，请稍后再试。");
                    else
                        Notify(request, CaptureOutcome.CaptureFailed, ex.Message);
                }
                return;
            }

            try { await ProcessAsync(request, frame); }
            finally { _writer.Release(); }
        }
        finally
        {
            lock (job.Stop) job.Stop.Dispose();
            lock (_gate)
            {
                _bytes -= job.Bytes;
                _jobs.Remove(job);
                if (_stopping && _jobs.Count == 0)
                    _drained.TrySetResult();
            }
        }
    }

    private async Task ProcessAsync(CaptureRequest request, CapturedFrame frame)
    {
        try
        {
            if (request.CropClient)
                frame = frame.Crop(frame.ClientCrop ?? throw new InvalidOperationException("无法确认客户区位置。"));
            if (request.BlackBorders is { } options)
                frame = frame.Crop(BlackBorderDetector.Detect(frame.BgraPixels, frame.Width, frame.Height, options));
        }
        catch (Exception ex)
        {
            Notify(request, CaptureOutcome.CaptureFailed, ex.Message);
            return;
        }

        string path;
        try { path = await save(request, frame); }
        catch (Exception ex)
        {
            Notify(request, CaptureOutcome.SaveFailed, ex.Message);
            return;
        }

        // Jobs become writable in readiness order. A late frame cannot roll back a newer copy.
        if (request.Copy && request.Id > _latestCopy)
        {
            _latestCopy = request.Id;
            try { await copy(frame); }
            catch (Exception)
            {
                Notify(request, CaptureOutcome.CopyFailed, Path.GetFileName(path));
                return;
            }
        }
        if (request.Feedback)
            Notify(request, CaptureOutcome.Saved, Path.GetFileName(path));
    }

    private void Notify(CaptureRequest request, CaptureOutcome outcome, string message) =>
        report(new(request.Id, request.TriggeredAt, outcome, message));

    public Task StopAsync()
    {
        Job[] pending;
        lock (_gate)
        {
            _stopping = true;
            pending = [.. _jobs];
            if (pending.Length == 0)
                _drained.TrySetResult();
        }
        foreach (var job in pending)
            job.Decide(false); // Confirmed decisions cannot be changed.
        return _drained.Task;
    }
}
