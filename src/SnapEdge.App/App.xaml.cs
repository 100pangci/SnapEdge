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
    private CaptureSession _session = null!;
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
            var storage = new ScreenshotStorage();
            _captureService = new GraphicsCaptureService(_windows);
            _ = _captureService.WarmUpAsync();
            _pipeline = new CapturePipeline(_captureService,
                (request, frame) => storage.SavePngAsync(request.Archive, request.TriggeredAt, frame.BgraPixels, frame.Width, frame.Height),
                ClipboardWriter.CopyAsync, Report);
            _tray = new TrayService(_windows, () => OpenSettings(), () => OpenSettings(true), ExitAsync);
            _session = new CaptureSession(_settings, _windows, _gamepad, _pipeline, Report,
                () => _editor?.IsActive == true, Apply);
            _button = new FloatingButtonWindow(_settings.Resolve(null), _settings, _windows.Observe,
                _session.BeginCapture, PositionChanged, () => OpenSettings(), _session.Refresh);
            _button.Closed += (_, _) => ExitAsync();
            _session.Refresh();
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

    private void Apply(WindowSnapshot snapshot, AppSettings effective, GameProfile? profile)
    {
        _button?.ApplySettings(effective, snapshot.Locked != null, snapshot.Failure == null);
        _tray?.SetStatus(snapshot.Status);
        _editor?.ShowActive(snapshot, profile);
    }

    private void PositionChanged()
    {
        _editor?.RefreshPosition();
        // The drag does not change any capture preference. Keep an already sampled pad chord valid.
        ScheduleSave();
    }

    private void SettingsChanged()
    {
        _session.SettingsChanged();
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
        // Capture the external foreground before bringing a reused editor to the front.
        var snapshot = _windows.Refresh();
        if (_editor == null)
        {
            _editor = new SettingsWindow(_settings, _windows, _gamepad, snapshot, SettingsChanged, _settingsService.Warning);
            _editor.Activated += (_, _) => _session.Refresh();
            _editor.Deactivated += (_, _) => _session.Refresh();
            _editor.Closed += async (_, _) =>
            {
                _editor = null;
                _session.Refresh();
                if (!_exiting)
                    await SaveSettingsAsync();
            };
            _editor.Show();
        }
        if (_editor.WindowState == WindowState.Minimized)
            _editor.WindowState = WindowState.Normal;
        _editor.Activate();
        _session.Refresh();
        if (chooseWindow)
            _editor.ChooseWindow();
    }

    private async void ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        _session.StopInput();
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
