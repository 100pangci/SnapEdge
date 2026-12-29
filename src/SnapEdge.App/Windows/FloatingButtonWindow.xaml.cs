using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapEdge.App.Interop;
using SnapEdge.App.Services;
using SnapEdge.Core;

namespace SnapEdge.App.Windows;

public partial class FloatingButtonWindow : Window
{
    private AppSettings _settings;
    private GameProfile? _profile;
    private readonly Func<bool, GameProfile?> _pressScope;
    private readonly Action<GameProfile?, AppSettings> _savePosition;
    private readonly Action _refresh;
    private readonly PressGesture _gesture;
    private readonly DispatcherTimer _longPressTimer;
    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _topmostTimer;
    private readonly DispatcherTimer _displayChangeTimer;
    private nint _hWnd;
    private NativeMethods.NativePoint _pressScreenPoint;
    private NativeMethods.NativeRect _pressWindowRect;
    private int? _touchId;
    private int _nativePointerId;
    private bool _pressed => _gesture.Active;
    private bool _dragging => _gesture.Dragging;
    private bool _revealing;
    private bool _releasingMouseCapture;
    private bool _releasingTouchCapture;
    private bool _isTucked;
    private Stopwatch? _pressWatch;
    private DispatcherTimer? _snapAnimation;
    private Stopwatch? _snapWatch;
    private NativeMethods.NativeRect _snapStartRect;
    private NativeMethods.NativePoint _snapEndPoint;

    public FloatingButtonWindow(AppSettings settings, Func<bool, GameProfile?> pressScope, Action<GameProfile?, AppSettings> savePosition,
        Func<CaptureInput, Candidate> capture, Action openSettings, Action refresh)
    {
        InitializeComponent();
        _settings = settings;
        _pressScope = pressScope;
        _savePosition = savePosition;
        _refresh = refresh;
        _gesture = new(capture, openSettings);
        _longPressTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(PressGesture.LongPressMs),
        };
        _longPressTimer.Tick += OnLongPressTimerTick;
        _autoHideTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1600),
        };
        _autoHideTimer.Tick += OnAutoHideTimerTick;
        _topmostTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(750),
        };
        _topmostTimer.Tick += (_, _) => EnsureTopmost();
        _displayChangeTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _displayChangeTimer.Tick += OnDisplayChangeTimerTick;
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) =>
        {
            // The HWND can still have the old profile's dimensions in ApplyAppearance.
            if (IsLoaded)
            {
                _displayChangeTimer.Stop();
                _displayChangeTimer.Start();
            }
        };
        Loaded += (_, _) =>
        {
            ApplyStoredPosition();
            EnsureTopmost();
            _topmostTimer.Start();
            RevealAndRestartAutoHide();
        };
        Unloaded += (_, _) => StopTimers();
        Closed += (_, _) => StopTimers();
        Activated += (_, _) => EnsureTopmost();
        Deactivated += (_, _) => EnsureTopmost();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                EnsureTopmost();
        };
        MouseEnter += (_, _) => RevealAndRestartAutoHide();
        LostMouseCapture += OnMouseLostCapture;
        LostTouchCapture += OnTouchLostCapture;
        ApplyAppearance();
    }

    public void ApplySettings(AppSettings settings, bool locked, bool available)
    {
        LockDot.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        LockDot.Fill = available ? System.Windows.Media.Brushes.Turquoise : System.Windows.Media.Brushes.Orange;
        if (_pressed)
            return; // Re-resolve after the old position is committed.
        if (_settings.MonitorDeviceName == settings.MonitorDeviceName && _settings.SnapSide == settings.SnapSide &&
            _settings.HorizontalPositionFraction == settings.HorizontalPositionFraction &&
            _settings.VerticalPositionFraction == settings.VerticalPositionFraction &&
            _settings.ButtonOpacity == settings.ButtonOpacity && _settings.ButtonSize == settings.ButtonSize &&
            _settings.AutoPeek == settings.AutoPeek && _settings.AutoSnap == settings.AutoSnap)
            return;
        _settings = settings;
        ApplyAppearance();
        if (_hWnd != 0 && IsLoaded)
        {
            ApplyStoredPosition();
            RevealAndRestartAutoHide();
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hWnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(_hWnd, NativeMethods.GwlExStyle).ToInt64();
        style |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow | NativeMethods.WsExTopmost;
        NativeMethods.SetWindowLongPtr(_hWnd, NativeMethods.GwlExStyle, new nint(style));
        NativeMethods.SetWindowPos(_hWnd, NativeMethods.HwndTopmost, 0, 0, 0, 0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate
            | NativeMethods.SwpNoOwnerZOrder | NativeMethods.SwpFrameChanged);
        HwndSource.FromHwnd(_hWnd)?.AddHook(WindowProc);
    }

    private void EnsureTopmost()
    {
        if (_hWnd == 0 || !IsLoaded || !IsVisible || !NativeMethods.IsWindow(_hWnd))
            return;

        var style = NativeMethods.GetWindowLongPtr(_hWnd, NativeMethods.GwlExStyle).ToInt64();
        if ((style & NativeMethods.WsExTopmost) == 0)
            NativeMethods.SetWindowLongPtr(_hWnd, NativeMethods.GwlExStyle, new nint(style | NativeMethods.WsExTopmost));

        NativeMethods.SetWindowPos(_hWnd, NativeMethods.HwndTopmost, 0, 0, 0, 0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder);

        if (!_pressed && !_dragging && IsFullyOffScreen())
            RepositionForDisplayChange();
    }

    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // WPF may surface an aborted WM_POINTERUP as an ordinary TouchUp.
        // The native pointer ID is distinct from the WPF TouchDevice ID.
        const int wmPointerUpdate = 0x0245, wmPointerDown = 0x0246, wmPointerUp = 0x0247, wmPointerCaptureChanged = 0x024C;
        var flags = (long)wParam;
        var pointerId = (int)(flags & 0xffff);
        if (message == wmPointerDown && !_pressed)
            _nativePointerId = pointerId;
        if (_touchId != null && _nativePointerId == pointerId && !_releasingTouchCapture &&
            (message == wmPointerCaptureChanged ||
             (message is wmPointerUp or wmPointerUpdate && (flags & 0x80000000L) != 0)))
            CancelPress();
        if (message == 0x001F && _pressed) // WM_CANCELMODE
            CancelPress();
        if (message == NativeMethods.WmMouseActivate)
        {
            handled = true;
            return NativeMethods.MaNoActivate;
        }
        if (message == NativeMethods.WmDisplayChange || message == NativeMethods.WmDpiChanged)
        {
            // WPF and the monitor layout settle after these messages; reflow shortly afterwards.
            _displayChangeTimer.Stop();
            _displayChangeTimer.Start();
        }
        return 0;
    }

    private void OnDisplayChangeTimerTick(object? sender, EventArgs e)
    {
        _displayChangeTimer.Stop();
        if (!RepositionForDisplayChange())
            _displayChangeTimer.Start();
    }

    private bool RepositionForDisplayChange()
    {
        if (_hWnd == 0 || !IsLoaded || !NativeMethods.IsWindow(_hWnd))
            return true;
        if (_pressed || _dragging)
            return false;
        if (!NativeMethods.GetWindowRect(_hWnd, out var current))
            return true;

        StopSnapAnimation();
        var monitor = MonitorService.FindByDeviceName(_settings.MonitorDeviceName)
            ?? MonitorService.GetPrimaryOrFirst();
        if (monitor is null)
            return true;

        var (x, y) = GetStoredPosition(current, monitor);
        NativeMethods.SetWindowPos(_hWnd, NativeMethods.HwndTopmost, x, y, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);

        if (_isTucked)
            MoveToDockedPosition(tuck: true, animate: false);
        else if (_settings.AutoPeek && _settings.AutoSnap && IsLoaded && !_pressed)
            _autoHideTimer.Start();
        return true;
    }

    private bool IsFullyOffScreen()
    {
        if (!NativeMethods.GetWindowRect(_hWnd, out var rect))
            return false;
        foreach (var monitor in MonitorService.Enumerate())
        {
            if (rect.Left < monitor.Bounds.Right && rect.Right > monitor.Bounds.Left
                && rect.Top < monitor.Bounds.Bottom && rect.Bottom > monitor.Bounds.Top)
                return false;
        }
        return true;
    }

    public void StopInput()
    {
        IsHitTestVisible = false;
        StopTimers();
    }

    private void StopTimers()
    {
        if (_pressed)
            CancelPress();
        _longPressTimer.Stop();
        _autoHideTimer.Stop();
        _topmostTimer.Stop();
        _displayChangeTimer.Stop();
        StopSnapAnimation();
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_pressed || e.StylusDevice is not null || e.ChangedButton != MouseButton.Left || !CaptureMouse())
            return;
        BeginPress(GetCursorPoint(), null);
    }

    private void OnMouseLeftUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_gesture.Owns(null) || e.StylusDevice is not null)
            return;
        var point = GetCursorPoint();
        _releasingMouseCapture = true;
        try { ReleaseMouseCapture(); }
        finally { _releasingMouseCapture = false; }
        CompletePress(point);
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.StylusDevice is not null)
            return;
        if (!_pressed)
            RevealAndRestartAutoHide();
        else if (_gesture.Owns(null))
            UpdatePress(GetCursorPoint());
    }

    private void OnMouseRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.StylusDevice is not null || _pressed)
            return;
        RevealAndRestartAutoHide();
        _gesture.RightClick();
    }

    private void OnTouchDown(object sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (!_pressed && e.TouchDevice.Capture(this, CaptureMode.Element))
            BeginPress(ToScreenPoint(e.GetTouchPoint(this).Position), e.TouchDevice.Id);
    }

    private void OnTouchMove(object sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (_gesture.Owns(e.TouchDevice.Id))
            UpdatePress(ToScreenPoint(e.GetTouchPoint(this).Position));
    }

    private void OnTouchUp(object sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (!_gesture.Owns(e.TouchDevice.Id))
            return;
        var point = ToScreenPoint(e.GetTouchPoint(this).Position);
        _releasingTouchCapture = true;
        try { e.TouchDevice.Capture(null); }
        finally { _releasingTouchCapture = false; }
        CompletePress(point);
    }

    private void BeginPress(NativeMethods.NativePoint screenPoint, int? touchId)
    {
        var revealOnly = _isTucked || (touchId.HasValue && _revealing);
        if (_isTucked || _revealing)
            MoveToDockedPosition(tuck: false, animate: false);
        StopSnapAnimation();
        SetOpacity(_settings.ButtonOpacity);
        _autoHideTimer.Stop();
        _touchId = touchId;
        _pressScreenPoint = screenPoint;
        _pressWatch = Stopwatch.StartNew();
        NativeMethods.GetWindowRect(_hWnd, out _pressWindowRect);
        _gesture.Down(touchId, revealOnly);
        _profile = _pressScope(revealOnly);
        if (touchId.HasValue)
        {
            _longPressTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, PressGesture.LongPressMs - _pressWatch.ElapsedMilliseconds));
            _longPressTimer.Start();
        }
    }

    private void UpdatePress(NativeMethods.NativePoint screenPoint)
    {
        var dx = screenPoint.X - _pressScreenPoint.X;
        var dy = screenPoint.Y - _pressScreenPoint.Y;
        var scale = Math.Max(1, NativeMethods.GetDpiForWindow(_hWnd) / 96.0);
        if (!_gesture.Move(_touchId, dx / scale, dy / scale))
            return;
        _longPressTimer.Stop();
        NativeMethods.SetWindowPos(_hWnd, 0, _pressWindowRect.Left + dx, _pressWindowRect.Top + dy,
            0, 0, NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    private void CompletePress(NativeMethods.NativePoint screenPoint)
    {
        if (!_pressed)
            return;
        var elapsed = _pressWatch!.ElapsedMilliseconds;
        _longPressTimer.Stop();
        UpdatePress(screenPoint);
        if (_dragging)
        {
            if (_settings.AutoSnap)
                SnapToNearestEdge(screenPoint);
            else
                PersistCurrentPosition();
        }
        _gesture.Up(_touchId, elapsed);
        EndPress();
    }

    private void OnMouseLostCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_releasingMouseCapture && _gesture.Owns(null))
            CancelPress();
    }

    private void OnTouchLostCapture(object? sender, TouchEventArgs e)
    {
        if (!_releasingTouchCapture && _gesture.Owns(e.TouchDevice.Id))
            CancelPress();
    }

    private void CancelPress()
    {
        _longPressTimer.Stop();
        var restore = _dragging;
        _gesture.Lost(_touchId);
        if (restore && IsLoaded)
            ApplyStoredPosition();
        EndPress();
    }

    private void EndPress()
    {
        _touchId = null;
        _pressWatch = null;
        _refresh();
        RevealAndRestartAutoHide();
    }

    private void OnLongPressTimerTick(object? sender, EventArgs e)
    {
        if (_pressWatch is { ElapsedMilliseconds: < PressGesture.LongPressMs })
        {
            _longPressTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, PressGesture.LongPressMs - _pressWatch.ElapsedMilliseconds));
            return;
        }
        _longPressTimer.Stop();
        _gesture.Tick(_pressWatch?.ElapsedMilliseconds ?? 0);
    }

    private void SnapToNearestEdge(NativeMethods.NativePoint pointer)
    {
        var monitor = MonitorService.FindNearest(pointer) ?? MonitorService.GetPrimaryOrFirst();
        if (monitor is null || !NativeMethods.GetWindowRect(_hWnd, out var current))
        {
            PersistCurrentPosition();
            return;
        }
        var work = monitor.WorkArea;
        var leftDistance = Math.Abs(current.Left - work.Left);
        var rightDistance = Math.Abs(work.Right - current.Right);
        var side = leftDistance <= rightDistance ? "Left" : "Right";
        _isTucked = false;
        var x = side == "Left" ? work.Left : work.Right - current.Width;
        var y = Math.Clamp(current.Top, work.Top, Math.Max(work.Top, work.Bottom - current.Height));
        _settings.MonitorDeviceName = monitor.DeviceName;
        _settings.SnapSide = side;
        _settings.HorizontalPositionFraction = side == "Left" ? 0 : 1;
        _settings.VerticalPositionFraction = ToFraction(y, work.Top, work.Bottom - current.Height);
        AnimateSnap(current, x, y);
        _savePosition(_profile, _settings);
    }

    private void PersistCurrentPosition()
    {
        _isTucked = false;
        if (!NativeMethods.GetWindowRect(_hWnd, out var current))
            return;
        var center = new NativeMethods.NativePoint(current.Left + current.Width / 2, current.Top + current.Height / 2);
        var monitor = MonitorService.FindNearest(center);
        if (monitor is null)
            return;
        _settings.MonitorDeviceName = monitor.DeviceName;
        _settings.HorizontalPositionFraction = ToFraction(current.Left, monitor.WorkArea.Left, monitor.WorkArea.Right - current.Width);
        _settings.VerticalPositionFraction = ToFraction(current.Top, monitor.WorkArea.Top, monitor.WorkArea.Bottom - current.Height);
        _savePosition(_profile, _settings);
    }

    private void ApplyStoredPosition()
    {
        if (_hWnd == 0 || !NativeMethods.GetWindowRect(_hWnd, out var current))
            return;
        _autoHideTimer.Stop();
        StopSnapAnimation();
        _isTucked = false;
        var monitor = MonitorService.FindByDeviceName(_settings.MonitorDeviceName) ?? MonitorService.GetPrimaryOrFirst();
        if (monitor is null)
            return;
        var (x, y) = GetStoredPosition(current, monitor);
        NativeMethods.SetWindowPos(_hWnd, 0, x, y, 0, 0, NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
    }

    private (int X, int Y) GetStoredPosition(NativeMethods.NativeRect current, MonitorDetails monitor)
    {
        var work = monitor.WorkArea;
        var x = _settings.AutoSnap
            ? string.Equals(_settings.SnapSide, "Left", StringComparison.OrdinalIgnoreCase) ? work.Left : work.Right - current.Width
            : work.Left + (int)((work.Width - current.Width) * _settings.HorizontalPositionFraction);
        var y = work.Top + (int)((work.Height - current.Height) * _settings.VerticalPositionFraction);
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - current.Width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - current.Height));
        return (x, y);
    }

    private void AnimateSnap(NativeMethods.NativeRect current, int targetX, int targetY)
    {
        StopSnapAnimation();
        _snapStartRect = current;
        _snapEndPoint = new NativeMethods.NativePoint(targetX, targetY);
        _snapWatch = Stopwatch.StartNew();
        _snapAnimation = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _snapAnimation.Tick += OnSnapAnimationTick;
        _snapAnimation.Start();
    }

    private void OnSnapAnimationTick(object? sender, EventArgs e)
    {
        if (_snapWatch is null || _hWnd == 0)
        {
            StopSnapAnimation();
            return;
        }
        var t = Math.Clamp(_snapWatch.Elapsed.TotalMilliseconds / 140, 0, 1);
        var eased = 1 - Math.Pow(1 - t, 3);
        var x = _snapStartRect.Left + (int)((_snapEndPoint.X - _snapStartRect.Left) * eased);
        var y = _snapStartRect.Top + (int)((_snapEndPoint.Y - _snapStartRect.Top) * eased);
        NativeMethods.SetWindowPos(_hWnd, 0, x, y, 0, 0, NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        if (t >= 1)
            StopSnapAnimation();
    }

    private void StopSnapAnimation()
    {
        if (_snapAnimation is not null)
        {
            _snapAnimation.Stop();
            _snapAnimation.Tick -= OnSnapAnimationTick;
            _snapAnimation = null;
        }
        _snapWatch = null;
        _revealing = false;
    }

    private void ApplyAppearance()
    {
        _settings.Normalize();
        Width = _settings.ButtonSize;
        Height = _settings.ButtonSize;
        SetOpacity(_settings.ButtonOpacity);
        if (!_settings.AutoPeek || !_settings.AutoSnap || !IsLoaded || _pressed)
            _autoHideTimer.Stop();
        else
            _autoHideTimer.Start();
    }

    private void RevealAndRestartAutoHide()
    {
        SetOpacity(_settings.ButtonOpacity);
        _autoHideTimer.Stop();
        if (_isTucked)
            MoveToDockedPosition(tuck: false, animate: true);
        if (_settings.AutoPeek && _settings.AutoSnap && IsLoaded && !_pressed)
            _autoHideTimer.Start();
    }

    private void OnAutoHideTimerTick(object? sender, EventArgs e)
    {
        _autoHideTimer.Stop();
        if (!_settings.AutoPeek || !_settings.AutoSnap || !IsLoaded || _pressed)
            return;
        if (IsMouseOver)
        {
            _autoHideTimer.Start();
            return;
        }
        MoveToDockedPosition(tuck: true, animate: true);
    }

    private void MoveToDockedPosition(bool tuck, bool animate)
    {
        if (_hWnd == 0 || !IsLoaded || !NativeMethods.GetWindowRect(_hWnd, out var current))
            return;

        var center = new NativeMethods.NativePoint(current.Left + current.Width / 2, current.Top + current.Height / 2);
        var monitor = MonitorService.FindByDeviceName(_settings.MonitorDeviceName) ?? MonitorService.FindNearest(center);
        if (monitor is null)
        {
            _isTucked = false;
            return;
        }

        var leftSide = string.Equals(_settings.SnapSide, "Left", StringComparison.OrdinalIgnoreCase);
        var workArea = monitor.WorkArea;
        var targetX = leftSide ? workArea.Left : workArea.Right - current.Width;
        var targetY = Math.Clamp(current.Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - current.Height));
        if (tuck)
        {
            if ((leftSide && workArea.Left > monitor.Bounds.Left)
                || (!leftSide && workArea.Right < monitor.Bounds.Right))
            {
                _isTucked = false;
                return;
            }
            var hiddenWidth = (current.Width + 1) / 2;
            targetX = leftSide
                ? monitor.Bounds.Left - hiddenWidth
                : monitor.Bounds.Right - (current.Width - hiddenWidth);
            if (!CanTuckOutsideMonitor(monitor, leftSide, targetX, targetY, current.Width, current.Height))
            {
                _isTucked = false;
                return;
            }
        }

        _isTucked = tuck;
        if (current.Left == targetX && current.Top == targetY)
            return;
        if (animate)
        {
            AnimateSnap(current, targetX, targetY);
            _revealing = !tuck;
            return;
        }

        StopSnapAnimation();
        NativeMethods.SetWindowPos(_hWnd, 0, targetX, targetY, 0, 0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    private bool CanTuckOutsideMonitor(MonitorDetails monitor, bool leftSide, int targetX, int targetY, int width, int height)
    {
        var hiddenLeft = leftSide ? targetX : monitor.Bounds.Right;
        var hiddenRight = leftSide ? monitor.Bounds.Left : targetX + width;
        foreach (var other in MonitorService.Enumerate())
        {
            if (other.Handle == monitor.Handle)
                continue;
            if (hiddenLeft < other.Bounds.Right && hiddenRight > other.Bounds.Left
                && targetY < other.Bounds.Bottom && targetY + height > other.Bounds.Top)
                return false;
        }
        return hiddenRight > hiddenLeft;
    }

    private void SetOpacity(double opacity)
    {
        Opacity = Math.Clamp(opacity, 0.25, 1.0);
    }

    private NativeMethods.NativePoint GetCursorPoint()
    {
        NativeMethods.GetCursorPos(out var point);
        return point;
    }

    private NativeMethods.NativePoint ToScreenPoint(System.Windows.Point point)
    {
        var screen = PointToScreen(point);
        return new NativeMethods.NativePoint((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
    }

    private static double ToFraction(int value, int minimum, int maximum) =>
        maximum <= minimum ? 0 : Math.Clamp((value - minimum) / (double)(maximum - minimum), 0, 1);
}
