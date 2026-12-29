using System.Windows;
using System.Windows.Threading;
using MessageBox = System.Windows.MessageBox;
using SnapEdge.App.Services;
using SnapEdge.App.Windows;
using SnapEdge.Core;

namespace SnapEdge.App;

public partial class App : System.Windows.Application
{
    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private bool _exiting;
    private long _nextId, _version;
    private AppSettings _settings = new();
    private readonly SettingsService _settingsService = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private WindowTracker _windows = null!;
    private GamepadService _gamepad = null!;
    private GraphicsCaptureService? _captureService;
    private CapturePipeline _pipeline = null!;
    private FloatingButtonWindow? _button;
    private SettingsWindow? _editor;
    private TrayService? _tray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instanceMutex = new Mutex(initiallyOwned: true, name: @"Local\SnapEdge.Instance", createdNew: out _ownsMutex);
        if (!_ownsMutex)
        {
            Shutdown();
            return;
        }

        try
        {
            _settings = await _settingsService.LoadAsync();
            _saveTimer.Tick += async (_, _) => await SaveSettingsAsync();
            _windows = new WindowTracker();
            _gamepad = new GamepadService();
            _gamepad.Triggered += OnGamepad;
            var storage = new ScreenshotStorage();
            _captureService = new GraphicsCaptureService(_windows);
            _ = _captureService.WarmUpAsync();
            _pipeline = new CapturePipeline(_captureService,
                (request, frame) => storage.SavePngAsync(request.Archive, request.TriggeredAt, frame.BgraPixels, frame.Width, frame.Height),
                ClipboardWriter.CopyAsync, Report);
            _tray = new TrayService(_windows, () => OpenSettings(), () => OpenSettings(true), ExitAsync);
            var path = _windows.Resolve(true)?.ExecutablePath;
            _button = new FloatingButtonWindow(_settings.Resolve(path), PressScope, SavePosition,
                input => BeginCapture(input, DateTimeOffset.Now), () => OpenSettings(), Refresh);
            _button.Closed += (_, _) => ExitAsync();
            _windows.Changed += Refresh;
            Refresh();
            _button.Show();
            if (_settingsService.Warning is { } warning)
                _tray.Warn("设置", warning);
        }
        catch (Exception exception)
        {
            _exiting = true;
            MessageBox.Show($"SnapEdge 启动失败：{exception.Message}", "SnapEdge", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private void Report(CaptureNotice notice) => Dispatcher.InvokeAsync(() => _tray?.Notify(notice));

    private Candidate BeginCapture(CaptureInput input, DateTimeOffset time, WindowTarget? padTarget = null)
    {
        var id = ++_nextId;
        if (_exiting)
            return new(_ => { });
        try
        {
            var target = padTarget ?? _windows.Resolve(allowFallback: input != CaptureInput.Gamepad);
            if (target == null)
                throw new InvalidOperationException(_windows.Failure ?? "没有可用的前台窗口。");
            return _pipeline.Begin(CaptureRequest.Freeze(id, input, time, target, _version, _settings));
        }
        catch (Exception ex)
        {
            var notice = new CaptureNotice(id, time, CaptureOutcome.CaptureFailed, ex.Message);
            return new(confirmed => { if (confirmed) Report(notice); });
        }
    }

    private string? PadScope(WindowTarget? target) =>
        WindowSelection.GamepadScope(target, _windows.Locked, _settings, _version);

    private void OnGamepad(string scope, PadButton binding, DateTimeOffset at)
    {
        if (_exiting || !_settings.GamepadEnabled || _gamepad.IsRecording || _windows.IsOwnForeground)
            return;
        var target = _windows.Resolve(allowFallback: false);
        if (target is not null && scope == PadScope(target) && binding == _settings.Resolve(target.ExecutablePath).Binding)
            BeginCapture(CaptureInput.Gamepad, at, target).Confirm();
        else
        {
            // Never replay a delayed input against a different window.
            if (target == null && _windows.Locked is { } locked && scope == PadScope(locked))
                Report(new(++_nextId, at, CaptureOutcome.CaptureFailed, _windows.Failure ?? "锁定窗口不可用。"));
            Refresh();
        }
    }

    private void Refresh()
    {
        if (_exiting)
            return;
        var selected = _windows.Resolve(false);
        var target = _windows.Locked ?? selected ?? _windows.Recent;
        var path = target?.ExecutablePath;
        var effective = _settings.Resolve(path);
        var profile = _settings.Find(path);
        _button?.ApplySettings(effective, _windows.Locked != null, _windows.Failure == null);
        _tray?.SetStatus(_windows.Status);
        _editor?.ShowActive(target, profile);
        _gamepad.Configure(_settings.GamepadEnabled, _settings.GamepadSlot, effective.Binding,
            PadScope(selected), _editor?.IsActive == true || _windows.IsOwnForeground);
    }

    private GameProfile? PressScope(bool revealOnly)
    {
        // Down already sampled the target unless this press only revealed the tucked button.
        if (revealOnly) _windows.Resolve(true);
        return _settings.Find((_windows.Locked ?? _windows.Recent)?.ExecutablePath);
    }

    private void SavePosition(GameProfile? profile, AppSettings position)
    {
        _settings.SetPosition(profile, position);
        _editor?.RefreshPosition();
        // The drag does not change any capture preference. Keep an already sampled pad chord valid.
        ScheduleSave();
    }

    private void SettingsChanged()
    {
        _version++;
        Refresh();
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        if (!_exiting)
            _saveTimer.Start();
    }

    private async Task SaveSettingsAsync()
    {
        _saveTimer.Stop();
        try { await _settingsService.SaveAsync(_settings); }
        catch (Exception ex) { _tray?.Warn("设置保存失败", ex.Message); }
    }

    private void OpenSettings(bool chooseWindow = false)
    {
        if (_exiting)
            return;
        if (_editor == null)
        {
            var target = _windows.Resolve(true) ?? _windows.Locked;
            _editor = new SettingsWindow(_settings, _windows, _gamepad, target, SettingsChanged, _settingsService.Warning);
            _editor.Activated += (_, _) => Refresh();
            _editor.Deactivated += (_, _) => Refresh();
            _editor.Closed += async (_, _) =>
            {
                _editor = null;
                Refresh();
                if (!_exiting)
                {
                    await SaveSettingsAsync();
                    Refresh();
                }
            };
            _editor.Show();
        }
        if (_editor.WindowState == WindowState.Minimized)
            _editor.WindowState = WindowState.Normal;
        _editor.Activate();
        Refresh();
        if (chooseWindow)
            _editor.ChooseWindow();
    }

    private async void ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        _saveTimer.Stop();
        if (_button is { IsVisible: true })
        {
            _button.StopInput();
            _button.Hide();
        }
        _editor?.Close();
        var drain = Task.WhenAll(_gamepad.ShutdownAsync(), _pipeline.StopAsync());
        while (!drain.IsCompleted)
        {
            if (await Task.WhenAny(drain, Task.Delay(TimeSpan.FromSeconds(8))) == drain || drain.IsCompleted)
                break;
            if (MessageBox.Show($"仍有 {_pipeline.Pending} 个截图任务待完成。是否继续等待？\n选择“否”会放弃未完成的图片并退出。",
                    "SnapEdge 正在退出", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.No)
                break;
        }
        if (drain.IsFaulted)
            _tray?.Warn("退出时出现错误", drain.Exception!.GetBaseException().Message);
        await SaveSettingsAsync();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _captureService?.Dispose();
        _windows?.Dispose();
        _tray?.Dispose();
        _tray = null;
        if (_ownsMutex)
            _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
