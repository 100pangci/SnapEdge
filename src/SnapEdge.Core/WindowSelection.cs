namespace SnapEdge.Core;

/// <summary>A snapshot for a single root HWND. Generation changes on EVENT_OBJECT_DESTROY.</summary>
public sealed record WindowTarget(
    nint Handle, uint ProcessId, uint ThreadId, string? ExecutablePath, string Title,
    long? Created = null, long Generation = 0)
{
    public string Label =>
        $"{(string.IsNullOrWhiteSpace(Title) ? "无标题" : Title)} · {Path.GetFileName(ExecutablePath) ?? "路径不可读"} · PID {ProcessId} · 0x{Handle:X}";

    public string ChoiceLabel => $"0x{Handle:X} · PID {ProcessId} · {Path.GetFileName(ExecutablePath) ?? "路径不可读"} · {Title}";

    public override string ToString() => Label;

    public bool SameInstance(WindowTarget other) =>
        Matches(other.Handle, other.ProcessId, other.ThreadId, other.Created, other.Generation);

    public bool Matches(nint handle, uint pid, uint thread, long? created, long generation) =>
        Handle == handle && ProcessId == pid && ThreadId == thread &&
        Created == created && Generation == generation;
}

public enum WindowAvailability { Available, Temporary, Invalid }

/// <summary>Target is safe to capture. A failed lock still identifies the profile and its binding.</summary>
public sealed record WindowSnapshot(WindowTarget? Foreground, WindowTarget? Recent, WindowTarget? Locked,
    WindowTarget? Target, string Status, string? Failure, bool IsOwnForeground, WindowAvailability LockState)
{
    public WindowTarget? DisplayTarget => Locked ?? Target ?? Recent;
}

/// <summary>Session-only selection. A failed lock remains selected until explicit user action.</summary>
public sealed class WindowSelection(Func<WindowTarget, WindowAvailability> validate)
{
    public WindowTarget? Locked { get; private set; }
    public WindowTarget? Recent { get; private set; }
    public WindowTarget? Foreground { get; private set; }
    public WindowAvailability LockState { get; private set; }
    private bool _recentAvailable;

    public void Sample(WindowTarget? foreground)
    {
        Foreground = foreground;
        if (foreground is not null)
            Recent = foreground;
        _recentAvailable = foreground != null;
        if (foreground is null && Recent is not null)
        {
            var state = validate(Recent);
            if (state == WindowAvailability.Invalid)
                Recent = null;
            _recentAvailable = state == WindowAvailability.Available;
        }

        if (Locked is null || LockState == WindowAvailability.Invalid)
            return;

        LockState = validate(Locked);
        if (foreground is not null && foreground.SameInstance(Locked))
            Locked = foreground;
    }

    public WindowTarget? Resolve(bool allowFallback)
    {
        if (Locked is not null)
            return LockState == WindowAvailability.Available ? Locked : null;
        if (Foreground is not null)
            return Foreground;
        return allowFallback && _recentAvailable ? Recent : null;
    }

    // Compare the sampled eligibility at delivery as well. Changing titles do not rearm the pad.
    public static string? GamepadScope(WindowTarget? target, WindowTarget? locked, AppSettings settings, long version)
    {
        if (target is null || (locked != null && !target.SameInstance(locked)))
            return null;
        if (locked == null && !settings.AllowAnyForeground && settings.Find(target.ExecutablePath) == null)
            return null;
        return $"{locked != null}/{target.Handle}/{target.ProcessId}/{target.ThreadId}/{target.Created}/{target.Generation}/{target.ExecutablePath}/{version}";
    }

    public bool TryLock(WindowTarget target)
    {
        if (validate(target) != WindowAvailability.Available)
            return false;
        Locked = target;
        LockState = WindowAvailability.Available;
        return true;
    }

    public void Unlock()
    {
        Locked = null;
        LockState = default;
    }
}
