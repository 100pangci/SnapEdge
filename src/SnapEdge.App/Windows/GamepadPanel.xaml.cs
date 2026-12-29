using System.Windows;
using SnapEdge.App.Services;
using SnapEdge.Core;

namespace SnapEdge.App.Windows;

public partial class GamepadPanel : System.Windows.Controls.UserControl
{
    private AppSettings _settings = null!;
    private GameProfile? _profile;
    private GamepadService? _service;
    private Action _changed = null!;
    private bool _loading;

    public GamepadPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Subscribe(IsVisible);
        Unloaded += (_, _) => Subscribe(false);
    }

    public void Bind(AppSettings settings, GameProfile? profile, GamepadService service, Action changed)
    {
        Subscribe(false);
        _settings = settings;
        _profile = profile;
        _service = service;
        _changed = changed;
        _loading = true;
        EnabledBox.IsChecked = settings.GamepadEnabled;
        SlotBox.SelectedIndex = settings.GamepadSlot;
        AllowAnyBox.IsChecked = settings.AllowAnyForeground;
        _loading = false;
        Subscribe(IsVisible);
    }

    private void Subscribe(bool visible)
    {
        if (_service == null)
            return;
        _service.StatusChanged -= Refresh;
        if (visible)
        {
            _service.StatusChanged += Refresh;
            Refresh();
        }
        else
            _service.SetRecording(false);
    }

    private void Refresh()
    {
        if (_service == null)
            return;
        var recording = _service.IsRecording;
        var state = _service.Status;
        var slots = Enumerable.Range(1, 4).Where(slot => (state.ConnectedMask & (1 << (slot - 1))) != 0).ToArray();
        DeviceStatus.Text = _service.Unavailable ? "系统 XInput 不可用，手柄功能已停用。" :
            !_settings.GamepadEnabled ? "轮询已关闭" :
            state.ConnectedMask == 0 ? "未检测到手柄，请确认已切换到 XInput 模式。" :
            _settings.GamepadSlot != 0 && !slots.Contains(_settings.GamepadSlot)
                ? $"手柄 {_settings.GamepadSlot} 未连接 · 已连接 {string.Join("、", slots)}" :
            $"已连接手柄 {string.Join("、", slots)}";
        if (state.ReadError)
            DeviceStatus.Text += " 读取异常，正在重试。";

        SlotBox.IsEnabled = !recording;
        AllowAnyBox.IsEnabled = !recording;
        BindingTitle.Text = _profile == null ? "全局组合键" :
            _profile.Binding == null ? "游戏组合键 · 继承全局" :
            _profile.Binding == PadButton.None ? "游戏组合键 · 已禁用" : "游戏组合键 · 独立";
        BindingValue.Text = PadChord.Format(_profile?.Binding ?? _settings.Binding);
        RecordButton.IsEnabled = _settings.GamepadEnabled && !_service.Unavailable;
        ClearButton.Content = _profile == null ? "清除" : "此游戏禁用";
        InheritButton.Visibility = _profile == null ? Visibility.Collapsed : Visibility.Visible;
        BindingActions.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        RecordingPanel.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (!recording)
            return;

        AcceptButton.IsEnabled = PadChord.IsValid(state.Candidate);
        if (state.RecordingSlot == 0)
        {
            RecordingStatus.Text = "请先松开所有按键，然后按下组合键。";
            return;
        }
        var down = state.Pressed == PadButton.None ? "已松开" : $"按住 {PadChord.Format(state.Pressed)}";
        var hint = AcceptButton.IsEnabled ? "可使用" : "请按 2 或 3 个键，方向不能相反";
        RecordingStatus.Text = $"手柄 {state.RecordingSlot} · {down}\n录入 {PadChord.Format(state.Candidate)} · {hint}";
    }

    private void OnDeviceChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _service == null || SlotBox.SelectedIndex < 0)
            return;
        _settings.GamepadEnabled = EnabledBox.IsChecked == true;
        _settings.GamepadSlot = SlotBox.SelectedIndex;
        _settings.AllowAnyForeground = AllowAnyBox.IsChecked == true;
        _changed();
        Refresh();
    }

    private void OnStartRecording(object sender, RoutedEventArgs e) => _service?.SetRecording(true);
    private void OnCancel(object sender, RoutedEventArgs e) => _service?.SetRecording(false);
    private void OnClear(object sender, RoutedEventArgs e) => SetBinding(PadButton.None);
    private void OnRecommended(object sender, RoutedEventArgs e) => SetBinding(PadChord.Recommended);
    private void OnInherit(object sender, RoutedEventArgs e) => SetBinding(null);

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (_service is { IsRecording: true } && PadChord.IsValid(_service.Status.Candidate))
            SetBinding(_service.Status.Candidate);
    }

    private void SetBinding(PadButton? value)
    {
        _service?.SetRecording(false);
        if (_profile == null)
            _settings.Binding = value ?? PadChord.Recommended;
        else
            _profile.Binding = value;
        _changed();
        Refresh();
    }
}
