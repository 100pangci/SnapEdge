using System.Drawing;
using SnapEdge.Core;
using Forms = System.Windows.Forms;

namespace SnapEdge.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Icon _applicationIcon;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Forms.ToolStripMenuItem _status = new() { Enabled = false };
    private WindowTarget? _candidate;

    public TrayService(WindowTracker tracker, Action openSettings, Action chooseWindow, Action exit)
    {
        _applicationIcon = LoadApplicationIcon();
        _menu.Items.Add(_status);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        var follow = (Forms.ToolStripMenuItem)_menu.Items.Add("跟随前台 / 解锁", null, (_, _) => tracker.Unlock());
        var current = _menu.Items.Add("锁定当前游戏", null, (_, _) =>
        {
            if (_candidate is null || !tracker.TryLock(_candidate))
                Warn("锁定失败", "窗口已不可用，请重新选择。");
        });
        _menu.Items.Add("选择窗口…", null, (_, _) => chooseWindow());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("打开设置", null, (_, _) => openSettings());
        _menu.Items.Add("退出 SnapEdge", null, (_, _) => exit());
        _menu.Opening += (_, _) =>
        {
            tracker.Resolve(true);
            _candidate = tracker.Recent;
            current.Enabled = _candidate is not null;
            current.ToolTipText = _candidate?.Label ?? "没有可用窗口";
            follow.Checked = tracker.Locked is null;
            SetStatus(tracker.Status);
        };
        _icon = new Forms.NotifyIcon
        {
            Icon = _applicationIcon,
            Text = "SnapEdge",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => openSettings();
    }

    private static string Short(string value, int limit) =>
        value.Length <= limit ? value : value[..(limit - 1)] + "…";

    public void SetStatus(string status)
    {
        _status.Text = Short(status, 55).Replace("&", "&&");
        _icon.Text = Short("SnapEdge · " + status, 120);
    }

    public void Notify(CaptureNotice notice)
    {
        var title = notice.Outcome switch
        {
            CaptureOutcome.Saved => "截图已保存",
            CaptureOutcome.CopyFailed => "截图已保存，复制失败",
            CaptureOutcome.SaveFailed => "保存失败",
            CaptureOutcome.Busy => "截图繁忙",
            _ => "截图失败",
        };
        var kind = notice.Outcome switch
        {
            CaptureOutcome.Saved => Forms.ToolTipIcon.Info,
            CaptureOutcome.CopyFailed or CaptureOutcome.Busy => Forms.ToolTipIcon.Warning,
            _ => Forms.ToolTipIcon.Error,
        };
        _icon.ShowBalloonTip(2200, "SnapEdge " + title,
            Short($"#{notice.Id} · {notice.At:HH:mm:ss.fff}  {notice.Message}", 220), kind);
    }

    public void Warn(string title, string message) =>
        _icon.ShowBalloonTip(3000, "SnapEdge " + title, Short(message, 220), Forms.ToolTipIcon.Warning);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _applicationIcon.Dispose();
    }

    private static Icon LoadApplicationIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/SnapEdge;component/Assets/SnapEdge.ico", UriKind.Absolute));
        if (resource is null)
            return (Icon)SystemIcons.Application.Clone();

        using (resource.Stream)
            return new Icon(resource.Stream);
    }
}
