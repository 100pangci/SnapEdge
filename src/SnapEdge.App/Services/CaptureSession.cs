using SnapEdge.Core;

namespace SnapEdge.App.Services;

/// <summary>Routes UI and controller input on the dispatcher, before work enters the capture pipeline.</summary>
internal sealed class CaptureSession
{
    private readonly AppSettings _settings;
    private readonly WindowTracker _windows;
    private readonly GamepadService _gamepad;
    private readonly CapturePipeline _pipeline;
    private readonly Action<CaptureNotice> _report;
    private readonly Func<bool> _editing;
    private readonly Action<WindowSnapshot, AppSettings, GameProfile?> _apply;
    private long _nextId, _version;
    private bool _stopping;

    public CaptureSession(AppSettings settings, WindowTracker windows, GamepadService gamepad,
        CapturePipeline pipeline, Action<CaptureNotice> report, Func<bool> editing,
        Action<WindowSnapshot, AppSettings, GameProfile?> apply)
    {
        _settings = settings;
        _windows = windows;
        _gamepad = gamepad;
        _pipeline = pipeline;
        _report = report;
        _editing = editing;
        _apply = apply;
        windows.Changed += Apply;
        gamepad.Triggered += OnGamepad;
    }

    public void StopInput()
    {
        _stopping = true;
        _windows.Changed -= Apply;
        _gamepad.Triggered -= OnGamepad;
    }

    public void SettingsChanged()
    {
        _version++;
        Refresh();
    }

    public void Refresh()
    {
        if (!_stopping)
            _windows.Refresh(force: true);
    }

    private void Apply(WindowSnapshot snapshot)
    {
        var path = snapshot.DisplayTarget?.ExecutablePath;
        var effective = _settings.Resolve(path);
        _apply(snapshot, effective, _settings.Find(path));
        _gamepad.Configure(_settings.GamepadEnabled, _settings.GamepadSlot, effective.Binding,
            PadScope(snapshot), _editing() || snapshot.IsOwnForeground);
    }

    private string? PadScope(WindowSnapshot snapshot)
    {
        // A failed lock retains its chord for feedback. A recent window alone never qualifies.
        var key = WindowSelection.GamepadScope(snapshot.Locked ?? snapshot.Foreground,
            snapshot.Locked, _settings, _version);
        return snapshot.LockState == WindowAvailability.Available ? key : $"{key}/{snapshot.LockState}";
    }

    private void OnGamepad(string scope, PadButton binding, DateTimeOffset at)
    {
        if (_stopping || !_settings.GamepadEnabled || _gamepad.IsRecording || _editing())
            return;

        var snapshot = _windows.Refresh();
        if (snapshot.IsOwnForeground || binding != _settings.Resolve(snapshot.DisplayTarget?.ExecutablePath).Binding)
            return;

        // If a valid lock just disappeared between poll and dispatch, report that press too.
        // Never turn an input sampled during an outage into a capture after recovery.
        if (scope == PadScope(snapshot) ||
            (snapshot.Locked is { } locked && snapshot.Target == null &&
             scope == WindowSelection.GamepadScope(locked, locked, _settings, _version)))
            BeginCapture(CaptureInput.Gamepad, at, snapshot).Confirm();
    }

    public Candidate BeginCapture(CaptureInput input, DateTimeOffset time, WindowSnapshot snapshot)
    {
        if (_stopping)
            return new(_ => { });
        var id = ++_nextId;
        try
        {
            var target = snapshot.Target ?? throw new InvalidOperationException(snapshot.Failure ?? "没有可用的前台窗口。");
            return _pipeline.Begin(CaptureRequest.Freeze(id, input, time, target, _version, _settings));
        }
        catch (Exception ex)
        {
            var notice = new CaptureNotice(id, time, CaptureOutcome.CaptureFailed, ex.Message);
            return new(confirmed => { if (confirmed) _report(notice); });
        }
    }
}
