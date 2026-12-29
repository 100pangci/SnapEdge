using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using SnapEdge.App.Services;
using SnapEdge.Core;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using MessageBox = System.Windows.MessageBox;
using Point = System.Windows.Point;

namespace SnapEdge.App.Windows;

public partial class SettingsWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private const int HtMaxButton = 9;
    private readonly AppSettings _settings;
    private readonly WindowTracker _windows;
    private readonly GamepadService _gamepad;
    private readonly Action _changed;
    private WindowTarget? _candidate;
    private readonly string? _warning;
    private GameProfile? _editing;
    private bool _loading = true;

    public SettingsWindow(AppSettings settings, WindowTracker windows, GamepadService gamepad, WindowSnapshot snapshot,
        Action changed, string? warning)
    {
        _settings = settings;
        _windows = windows;
        _gamepad = gamepad;
        _changed = changed;
        _warning = warning;
        InitializeComponent();
        // Register before WindowChrome so this hook can expose HTMAXBUTTON for Snap Layouts.
        SourceInitialized += OnSourceInitialized;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46,
            ResizeBorderThickness = new Thickness(6),
            CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });
        StateChanged += OnWindowStateChanged;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        GameList.Loaded += (_, _) => Populate(GameList);
        var profile = settings.Find(snapshot.DisplayTarget?.ExecutablePath);
        ShowActive(snapshot, profile);
        Edit(profile);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(OnWindowMessage);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmNcHitTest || !MaximizeRestoreButton.IsVisible ||
            MaximizeRestoreButton.ActualWidth <= 0 || MaximizeRestoreButton.ActualHeight <= 0)
            return IntPtr.Zero;

        var packedCoordinates = lParam.ToInt64();
        var screenPoint = new Point(
            unchecked((short)(packedCoordinates & 0xFFFF)),
            unchecked((short)((packedCoordinates >> 16) & 0xFFFF)));
        var windowPoint = PointFromScreen(screenPoint);
        var buttonOrigin = MaximizeRestoreButton.TranslatePoint(new Point(), this);
        var buttonBounds = new Rect(buttonOrigin, MaximizeRestoreButton.RenderSize);
        if (!buttonBounds.Contains(windowPoint))
            return IntPtr.Zero;

        handled = true;
        return new IntPtr(HtMaxButton);
    }

    private void OnSystemMenuClick(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        SystemCommands.ShowSystemMenu(this, button.PointToScreen(new Point(0, button.ActualHeight)));
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        MaximizeGlyph.Data = Geometry.Parse(WindowState == WindowState.Maximized
            ? "M 6,2 H 13 V 9 M 3,5 H 10 V 12 H 3 Z"
            : "M 3,3 H 13 V 13 H 3 Z");
    }

    public void ShowActive(WindowSnapshot snapshot, GameProfile? profile)
    {
        var target = snapshot.DisplayTarget;
        Target.Text = $"{snapshot.Status}\n{target?.ExecutablePath ?? "未匹配 · 没有可读取的程序路径"}";
        var match = profile == null && target != null ? "全局默认值（未匹配）" : ProfileName(profile);
        ActiveLabel.Text = $"生效中 · {match}    /    {snapshot.Status}";
        ActiveLabel.ToolTip = Target.Text;

        // An unavailable lock still owns the profile, but cannot be used to create one.
        var previous = _candidate;
        _candidate = snapshot.Target;
        var path = AppSettings.NormalizeExecutable(_candidate?.ExecutablePath);
        CreateCurrent.IsEnabled = path != null;
        CandidateLabel.Text = _candidate != null
            ? $"当前游戏 · {_candidate.Label}\n{path ?? "程序路径不可读，请选择其他窗口或浏览 EXE。"}"
            : snapshot.Locked == null ? snapshot.Status : $"{Target.Text}\n{snapshot.Failure}";
        if (!_loading && _editing == null && previous?.ExecutablePath != _candidate?.ExecutablePath)
            Preview();
    }

    private static string ProfileName(GameProfile? profile) => profile == null ? "全局默认值" :
        string.IsNullOrWhiteSpace(profile.DisplayName) ? Path.GetFileNameWithoutExtension(profile.ExecutablePath) : profile.DisplayName;

    private void Edit(GameProfile? profile, bool discardTemplate = false)
    {
        if (!discardTemplate)
            CommitTemplate();
        _loading = true;
        _editing = profile;
        Scope.Items.Clear();
        Scope.Items.Add(ProfileName(null));
        foreach (var game in _settings.Profiles)
            Scope.Items.Add($"{ProfileName(game)}   ·   {game.ExecutablePath}");
        Scope.SelectedIndex = profile == null ? 0 : _settings.Profiles.IndexOf(profile) + 1;
        ProfileDetails.Visibility = profile == null ? Visibility.Collapsed : Visibility.Visible;
        DisplayNameBox.Text = profile?.DisplayName ?? "";
        BoundPath.Text = profile?.ExecutablePath ?? "";
        var s = _settings.Resolve(profile?.ExecutablePath);
        SaveDirectoryTextBox.Text = s.SaveDirectory;
        LayoutBox.SelectedIndex = (int)s.Layout;
        TemplateBox.Text = s.FileNameTemplate;
        CropClientAreaCheckBox.IsChecked = s.CropClientArea;
        AutoCropBlackCheckBox.IsChecked = s.AutoCropBlackBorders;
        BrightnessSlider.Value = s.BlackBrightnessThreshold;
        ToleranceSlider.Value = s.BlackColorTolerance;
        CopyToClipboardCheckBox.IsChecked = s.CopyToClipboard;
        CaptureFeedbackCheckBox.IsChecked = s.ShowCaptureFeedback;
        AutoSnapCheckBox.IsChecked = s.AutoSnap;
        AutoPeekCheckBox.IsChecked = s.AutoPeek;
        OpacitySlider.Value = s.ButtonOpacity;
        ButtonSizeSlider.Value = s.ButtonSize;
        LaunchAtStartupCheckBox.IsEnabled = _warning == null;
        LaunchAtStartupCheckBox.IsChecked = s.LaunchAtStartup;
        Pad.Bind(_settings, profile, _gamepad, Changed);
        _loading = false;
        UpdateLabels();
        HintLabel.Text = _warning ?? (profile == null ? "更改自动保存  ·  轻触截图，长按或右键打开设置" :
            "只覆盖改动的项目，其余继承全局。可按组恢复继承。");
    }

    private void OnScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && Scope.SelectedIndex >= 0)
            Edit(Scope.SelectedIndex == 0 ? null : _settings.Profiles[Scope.SelectedIndex - 1]);
    }

    private void Changed()
    {
        UpdateLabels();
        _changed();
    }

    private void UpdateLabels()
    {
        RefreshPosition();
        BrightnessValue.Text = $"{BrightnessSlider.Value:0}";
        ToleranceValue.Text = $"{ToleranceSlider.Value:0}";
        OpacityValue.Text = $"{OpacitySlider.Value:P0}";
        ButtonSizeValue.Text = $"{ButtonSizeSlider.Value:0} DIP";
        var p = _editing;
        AppearanceInfo.Text = Overrides((p?.AutoSnap, "吸附"), (p?.AutoPeek, "半隐藏"),
            (p?.ButtonSize, "大小"), (p?.ButtonOpacity, "透明度"));
        OutputInfo.Text = Overrides((p?.SaveDirectory, "根目录"), (p?.Layout, "归档"), (p?.FileNameTemplate, "模板"),
            (p?.CopyToClipboard, "剪贴板"), (p?.ShowCaptureFeedback, "提示"));
        CropInfo.Text = Overrides((p?.CropClientArea, "客户区"), (p?.AutoCropBlackBorders, "黑边"),
            (p?.BlackBrightnessThreshold, "亮度"), (p?.BlackColorTolerance, "容差"));
        Preview();
    }

    private string Overrides(params (object? Value, string Name)[] fields)
    {
        if (_editing == null) return "";
        var names = fields.Where(x => x.Value != null).Select(x => x.Name).ToArray();
        return names.Length == 0 ? "全部继承全局" : "已覆盖 · " + string.Join("、", names);
    }

    public void RefreshPosition()
    {
        var s = _settings.Resolve(_editing?.ExecutablePath);
        var side = s.AutoSnap ? (s.SnapSide == "Left" ? "左侧" : "右侧") : $"横向 {s.HorizontalPositionFraction:P0}";
        var source = _editing == null ? "全局" : _editing.VerticalPositionFraction == null ? "继承全局" : "此游戏";
        PositionLabel.Text = $"{source} · {s.MonitorDeviceName ?? "主显示器"} · {side} · 纵向 {s.VerticalPositionFraction:P0}\n拖动悬浮球可调整当前生效配置的位置。";
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = ((System.Windows.Controls.CheckBox)sender).IsChecked == true;
        if (_editing == null)
        {
            if (sender == CropClientAreaCheckBox) _settings.CropClientArea = value;
            if (sender == AutoCropBlackCheckBox) _settings.AutoCropBlackBorders = value;
            if (sender == CopyToClipboardCheckBox) _settings.CopyToClipboard = value;
            if (sender == CaptureFeedbackCheckBox) _settings.ShowCaptureFeedback = value;
            if (sender == AutoSnapCheckBox) _settings.AutoSnap = value;
            if (sender == AutoPeekCheckBox) _settings.AutoPeek = value;
        }
        else
        {
            if (sender == CropClientAreaCheckBox) _editing.CropClientArea = value;
            if (sender == AutoCropBlackCheckBox) _editing.AutoCropBlackBorders = value;
            if (sender == CopyToClipboardCheckBox) _editing.CopyToClipboard = value;
            if (sender == CaptureFeedbackCheckBox) _editing.ShowCaptureFeedback = value;
            if (sender == AutoSnapCheckBox) _editing.AutoSnap = value;
            if (sender == AutoPeekCheckBox) _editing.AutoPeek = value;
        }
        Changed();
    }

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        byte value = (byte)Math.Round(e.NewValue);
        if (sender == BrightnessSlider)
        {
            if (_editing == null) _settings.BlackBrightnessThreshold = value;
            else _editing.BlackBrightnessThreshold = value;
        }
        else
        {
            if (_editing == null) _settings.BlackColorTolerance = value;
            else _editing.BlackColorTolerance = value;
        }
        Changed();
    }

    private void OnAppearanceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        if (sender == OpacitySlider)
        {
            if (_editing == null) _settings.ButtonOpacity = e.NewValue;
            else _editing.ButtonOpacity = e.NewValue;
        }
        else
        {
            if (_editing == null) _settings.ButtonSize = e.NewValue;
            else _editing.ButtonSize = e.NewValue;
        }
        Changed();
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        var enabled = LaunchAtStartupCheckBox.IsChecked == true;
        try
        {
            StartupRegistration.SetEnabled(enabled);
            _settings.LaunchAtStartup = enabled;
            Changed();
        }
        catch (Exception ex)
        {
            LaunchAtStartupCheckBox.IsChecked = !enabled;
            HintLabel.Text = "无法更新开机启动设置。" + ex.Message;
        }
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        if (_editing == null) return;
        var group = Enum.Parse<ProfileGroup>((string)((Button)sender).Tag);
        _editing.Reset(group);
        Edit(_editing, discardTemplate: group is ProfileGroup.Output or ProfileGroup.All);
        Changed();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_editing == null || MessageBox.Show(this, $"删除「{ProfileName(_editing)}」的配置？已保存的图片和目录会保留。",
            "SnapEdge", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _settings.Profiles.Remove(_editing);
        Edit(null, discardTemplate: true);
        Changed();
    }

    private void OnRename(object sender, TextChangedEventArgs e)
    {
        if (_loading || _editing == null) return;
        _editing.DisplayName = DisplayNameBox.Text;
        _loading = true;
        var index = _settings.Profiles.IndexOf(_editing) + 1;
        Scope.Items[index] = $"{ProfileName(_editing)}   ·   {_editing.ExecutablePath}";
        Scope.SelectedIndex = index;
        _loading = false;
        Changed();
    }

    private void Populate(ComboBox list)
    {
        var previous = list.SelectedItem as WindowTarget ?? _candidate;
        var items = _windows.ListWindows();
        list.ItemsSource = items;
        list.SelectedItem = items.FirstOrDefault(x => previous?.SameInstance(x) == true) ?? items.FirstOrDefault();
    }

    private void OnRefreshGames(object sender, RoutedEventArgs e) => Populate(GameList);

    private void OnCreate(object sender, RoutedEventArgs e)
    {
        var shown = _candidate;
        var current = _windows.Refresh().Target;
        if (shown == null || current == null || !shown.SameInstance(current) ||
            !StringComparer.OrdinalIgnoreCase.Equals(AppSettings.NormalizeExecutable(shown.ExecutablePath),
                AppSettings.NormalizeExecutable(current.ExecutablePath)))
        {
            HintLabel.Text = "当前游戏已变化，请核对窗口和路径后再创建。";
            return;
        }
        Create(current.ExecutablePath);
    }

    private void OnCreateSelected(object sender, RoutedEventArgs e) => Create((GameList.SelectedItem as WindowTarget)?.ExecutablePath);

    private void Create(string? path)
    {
        if (AppSettings.NormalizeExecutable(path) == null)
        {
            HintLabel.Text = "程序路径不可读，请选择其他窗口或浏览 EXE。";
            return;
        }
        if (_settings.Find(path) is { } existing)
        {
            Edit(existing);
            HintLabel.Text = "此程序已有配置，已切换到原配置。";
            return;
        }
        Edit(_settings.AddProfile(path!, GameDate.IsChecked == true));
        Changed();
        HintLabel.Text = "配置已创建，可在下方修改显示名。";
    }

    private string? BrowseExe()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择游戏程序", Filter = "可执行文件 (*.exe)|*.exe" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OnBrowseGame(object sender, RoutedEventArgs e)
    {
        if (BrowseExe() is { } path) Create(path);
    }

    private void OnRebind(object sender, RoutedEventArgs e)
    {
        if (_editing == null || BrowseExe() is not { } path) return;
        CommitTemplate();
        if (!_settings.Rebind(_editing, path))
        {
            if (_settings.Find(path) is { } other) Edit(other);
            HintLabel.Text = "此路径已有配置，已切换到原配置。";
            return;
        }
        Edit(_editing);
        Changed();
    }

    public void ChooseWindow()
    {
        Tabs.SelectedIndex = 0;
        GeneralPage.ScrollToTop();
        Chooser.Visibility = Visibility.Visible;
        Populate(LockList);
        Dispatcher.InvokeAsync(() => LockList.IsDropDownOpen = true);
    }

    private void OnChoose(object sender, RoutedEventArgs e) => ChooseWindow();
    private void OnConfirmLock(object sender, RoutedEventArgs e) => Lock(LockList.SelectedItem as WindowTarget);
    private void OnLock(object sender, RoutedEventArgs e) => Lock(_windows.Observe().Recent);
    private void OnUnlock(object sender, RoutedEventArgs e)
    {
        _windows.Unlock();
        HintLabel.Text = "已恢复跟随前台。";
    }

    private void Lock(WindowTarget? target)
    {
        if (target == null || !_windows.TryLock(target))
        {
            _windows.Refresh();
            HintLabel.Text = "窗口已不可用，请刷新列表后重选。";
            return;
        }
        Chooser.Visibility = Visibility.Collapsed;
        HintLabel.Text = "已锁定。正在编辑的配置保持不变。";
    }

    private void OnBrowseDirectory(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择截图保存根目录", InitialDirectory = SaveDirectoryTextBox.Text };
        if (dialog.ShowDialog(this) != true) return;
        if (_editing == null) _settings.SaveDirectory = dialog.FolderName;
        else _editing.SaveDirectory = dialog.FolderName;
        SaveDirectoryTextBox.Text = dialog.FolderName;
        Changed();
    }

    private async void OnOpenDirectory(object sender, RoutedEventArgs e)
    {
        try
        {
            var root = SaveDirectoryTextBox.Text;
            if (!Path.IsPathFullyQualified(root) || !await Task.Run(() => Directory.Exists(root)))
            {
                HintLabel.Text = "目录尚不存在或不可用。首次保存时会创建目录。";
                return;
            }
            Process.Start(new ProcessStartInfo(root) { UseShellExecute = true });
        }
        catch (Exception ex) { HintLabel.Text = "无法打开目录。" + ex.Message; }
    }

    private void OnLayout(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LayoutBox.SelectedIndex < 0) return;
        var layout = (ArchiveLayout)LayoutBox.SelectedIndex;
        if (_editing == null) _settings.Layout = layout;
        else _editing.Layout = layout;
        Changed();
    }

    private string CommittedTemplate => _editing?.FileNameTemplate ?? _settings.FileNameTemplate;

    private void OnTemplateDefault(object sender, RoutedEventArgs e)
    {
        TemplateBox.Text = ArchivePlan.DefaultTemplate;
        WriteTemplate(); // An explicit default is an override, even when the global value matches.
    }

    private void OnTemplate(object sender, TextChangedEventArgs e)
    {
        // The text box owns the draft. Timed saves and captures only see committed values.
        if (!_loading)
            Preview();
    }

    private void OnTemplateKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CommitTemplate(keepInvalid: true);
        else if (e.Key == Key.Escape)
            TemplateBox.Text = CommittedTemplate;
        else
            return;
        e.Handled = true;
    }

    private void OnTemplateBlur(object sender, KeyboardFocusChangedEventArgs e) => CommitTemplate();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        CommitTemplate();
        base.OnClosing(e);
    }

    private void CommitTemplate(bool keepInvalid = false)
    {
        if (_loading || TemplateBox.Text == CommittedTemplate)
            return;
        if (Preview())
            WriteTemplate();
        else if (!keepInvalid)
        {
            TemplateBox.Text = CommittedTemplate;
            HintLabel.Text = "文件名模板无效，已恢复上次生效的模板。";
        }
    }

    private void WriteTemplate()
    {
        if (_editing == null) _settings.FileNameTemplate = TemplateBox.Text;
        else _editing.FileNameTemplate = TemplateBox.Text;
        Changed();
        HintLabel.Text = _warning ?? "文件名模板已生效。";
    }

    private bool Preview()
    {
        try
        {
            var example = _editing?.ExecutablePath ?? (_settings.Find(_candidate?.ExecutablePath) == null ? _candidate?.ExecutablePath : null);
            var plan = _settings.ArchiveFor(example) with { FileNameTemplate = TemplateBox.Text };
            PreviewPath.Text = plan.Preview(DateTimeOffset.Now);
            PreviewPath.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            PreviewPath.Text = ex.Message + " 无效输入不会生效。";
            PreviewPath.Foreground = System.Windows.Media.Brushes.LightSalmon;
            return false;
        }
    }
}
