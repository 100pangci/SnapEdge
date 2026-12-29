using System.Collections.Concurrent;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using SnapEdge.App.Interop;
using SnapEdge.Core;

namespace SnapEdge.App.Services;

/// <summary>Selection and path cache belong to the UI thread. Capture workers only validate snapshots.</summary>
public sealed class WindowTracker : IDisposable
{
    private readonly DispatcherTimer? _timer;
    private readonly WindowSelection _selection;
    private readonly NativeMethods.WinEventProc? _onDestroy;
    private readonly Func<(WindowTarget? Foreground, bool IsOwnForeground)> _sample;
    private readonly nint _hook;
    private readonly ConcurrentDictionary<nint, (long Number, uint Pid, long? Created)> _generations = new();
    private readonly Dictionary<(uint Pid, long Created), string> _paths = [];
    private long _nextGeneration;
    private WindowSnapshot? _published;

    public WindowTracker()
    {
        _selection = new WindowSelection(Validate);
        _sample = ReadForeground;
        _onDestroy = OnDestroy;
        _hook = NativeMethods.SetWinEventHook(NativeMethods.EventObjectDestroy, NativeMethods.EventObjectDestroy,
            0, _onDestroy, 0, 0, NativeMethods.WinEventSkipOwnProcess);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    internal WindowTracker(Func<(WindowTarget? Foreground, bool IsOwnForeground)> sample,
        Func<WindowTarget, WindowAvailability> validate)
    {
        _sample = sample;
        _selection = new WindowSelection(validate);
    }

    public event Action<WindowSnapshot>? Changed;

    private (WindowTarget?, bool) ReadForeground()
    {
        var root = NativeMethods.GetAncestor(NativeMethods.GetForegroundWindow(), NativeMethods.GaRoot);
        NativeMethods.GetWindowThreadProcessId(root, out var pid);
        return (TrySnapshot(root), pid == Environment.ProcessId);
    }

    public bool TryLock(WindowTarget target)
    {
        if (!_selection.TryLock(target))
            return false;
        Refresh();
        return _selection.LockState == WindowAvailability.Available;
    }

    public void Unlock()
    {
        _selection.Unlock();
        Refresh();
    }

    public IReadOnlyList<WindowTarget> ListWindows()
    {
        var targets = new List<WindowTarget>();
        NativeMethods.EnumWindows((handle, _) =>
        {
            if (TrySnapshot(handle) is { } target)
                targets.Add(target);
            return true;
        }, 0);
        return targets;
    }

    // Explicit refreshes also apply changes to settings or a position deferred during a press.
    public WindowSnapshot Refresh(bool force = false)
    {
        var current = Observe();
        if (force || _published != current)
        {
            _published = current;
            Changed?.Invoke(current);
        }
        return current;
    }

    // An input query may update selection history but must never acknowledge a UI notification.
    public WindowSnapshot Observe()
    {
        var (foreground, own) = _sample();
        _selection.Sample(foreground);
        var locked = _selection.Locked;
        var target = _selection.Resolve(true);
        var failure = _onDestroy != null && _hook == 0 ? "无法监视窗口销毁，请重新启动 SnapEdge。" :
            locked is null ? (target is null ? "没有可用的前台窗口。" : null) :
            _selection.LockState switch
            {
                WindowAvailability.Temporary => "锁定窗口暂不可用，请恢复后重试。",
                WindowAvailability.Invalid => "锁定已失效，请解锁或重新选择窗口。",
                _ => null,
            };

        string prefix = locked is null ? "跟随前台" : _selection.LockState switch
        {
            WindowAvailability.Temporary => "锁定 · 暂不可用",
            WindowAvailability.Invalid => "锁定失效",
            _ => "已锁定",
        };
        var status = (locked ?? target) is { } display ? $"{prefix} · {display.Label}" : $"{prefix} · {failure}";
        return new(foreground, _selection.Recent, locked, target, status, failure, own, _selection.LockState);
    }

    private WindowTarget? TrySnapshot(nint handle)
    {
        if (_hook == 0 || handle == 0 || !Available(handle) || IsShell(handle))
            return null;
        var thread = NativeMethods.GetWindowThreadProcessId(handle, out var pid);
        if (pid == 0 || pid == Environment.ProcessId || thread == 0 || NativeMethods.GetAncestor(handle, NativeMethods.GaRoot) != handle)
            return null;

        using var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, pid);
        var created = GetCreationTime(process);
        if (!_generations.TryGetValue(handle, out var instance) || instance.Pid != pid || instance.Created != created)
            _generations[handle] = instance = (++_nextGeneration, pid, created);
        var path = GetPath(process, pid, created);
        var title = new StringBuilder(512);
        NativeMethods.GetWindowText(handle, title, title.Capacity);
        var target = new WindowTarget(handle, pid, thread, path, title.ToString(), created, instance.Number);
        return Matches(target, created) ? target : null;
    }

    private string? GetPath(SafeProcessHandle process, uint pid, long? created)
    {
        if (process.IsInvalid)
            return null;
        if (created is long stamp && _paths.TryGetValue((pid, stamp), out var cached))
            return cached;

        var path = new StringBuilder(32768);
        int size = path.Capacity;
        if (!NativeMethods.QueryFullProcessImageName(process, 0, path, ref size) || size == 0)
            return null;

        string name = path.ToString();
        if (created is long key)
        {
            if (_paths.Count >= 64)
                _paths.Clear();
            _paths[(pid, key)] = name;
        }
        return name;
    }

    private static long? GetCreationTime(SafeProcessHandle process) =>
        !process.IsInvalid && NativeMethods.GetProcessTimes(process, out long created, out _, out _, out _)
            ? created : null;

    private void OnDestroy(nint hook, uint type, nint handle, int objectId, int childId, uint thread, uint time)
    {
        // Only OBJID_WINDOW / CHILDID_SELF. Never invalidate a lock for a destroyed control.
        if (objectId == 0 && childId == 0 && _generations.TryRemove(handle, out var instance)
            && instance.Created is long created)
            _paths.Remove((instance.Pid, created));
    }

    private bool Matches(WindowTarget target, long? created)
    {
        uint thread = NativeMethods.GetWindowThreadProcessId(target.Handle, out var pid);
        return pid != Environment.ProcessId && _generations.TryGetValue(target.Handle, out var instance) &&
               target.Matches(target.Handle, pid, thread, created, instance.Number) &&
               NativeMethods.GetAncestor(target.Handle, NativeMethods.GaRoot) == target.Handle;
    }

    internal WindowAvailability Validate(WindowTarget target)
    {
        long? created = null;
        if (target.Created.HasValue)
        {
            using var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, target.ProcessId);
            created = GetCreationTime(process);
        }
        if (!Matches(target, created))
            return WindowAvailability.Invalid;
        return Available(target.Handle) ? WindowAvailability.Available : WindowAvailability.Temporary;
    }

    private static bool Available(nint handle) =>
        NativeMethods.IsWindow(handle) && NativeMethods.IsWindowVisible(handle) && !NativeMethods.IsIconic(handle) &&
        NativeMethods.DwmGetWindowAttribute(handle, NativeMethods.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked == 0 &&
        NativeMethods.GetWindowRect(handle, out var rect) && rect.Width > 0 && rect.Height > 0;

    private static bool IsShell(nint handle)
    {
        if (handle == NativeMethods.GetDesktopWindow() || handle == NativeMethods.GetShellWindow())
            return true;
        var name = new StringBuilder(256);
        if (NativeMethods.GetClassName(handle, name, name.Capacity) == 0)
            return true;
        return name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "TaskListThumbnailWnd"
            or "TaskSwitcherWnd" or "XamlExplorerHostIslandWindow" or "#32768" or "tooltips_class32";
    }

    public void Dispose()
    {
        _timer?.Stop();
        if (_hook != 0)
            NativeMethods.UnhookWinEvent(_hook);
        GC.KeepAlive(_onDestroy);
        _generations.Clear();
    }
}
