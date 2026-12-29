namespace SnapEdge.Core;

/// <summary>Dispatcher-owned gesture. Null pointer denotes a real left mouse button.</summary>
public sealed class PressGesture(Func<CaptureInput, Candidate> begin, Action openSettings)
{
    public const int LongPressMs = 500;
    private Candidate? _candidate;
    private bool _opened;
    private int? _touch;
    public bool Active { get; private set; }
    public bool Dragging { get; private set; }
    public bool Owns(int? touch) => Active && _touch == touch;

    public bool Down(int? touch, bool revealOnly = false)
    {
        if (Active)
            return false;
        _touch = touch;
        Active = true;
        _opened = Dragging = false;
        _candidate = revealOnly ? null : begin(touch.HasValue ? CaptureInput.Touch : CaptureInput.Mouse);
        return true;
    }

    public void RightClick()
    {
        if (!Active) openSettings();
    }

    public bool Move(int? touch, double xDip, double yDip)
    {
        if (!Owns(touch) || _opened)
            return false;
        if (!Dragging && xDip * xDip + yDip * yDip >= 8 * 8)
        {
            Dragging = true;
            _candidate?.Cancel();
        }
        return Dragging;
    }

    public void Tick(long elapsedMs)
    {
        if (!Active || _touch is null || _opened || Dragging || elapsedMs < LongPressMs)
            return;
        _opened = true;
        _candidate?.Cancel();
        openSettings();
    }

    public void Up(int? touch, long elapsedMs)
    {
        if (!Owns(touch))
            return;
        Tick(elapsedMs);
        if (!_opened && !Dragging)
            _candidate?.Confirm();
        Clear();
    }

    public void Lost(int? touch)
    {
        if (!Owns(touch))
            return;
        _candidate?.Cancel();
        Clear();
    }

    private void Clear()
    {
        Active = Dragging = false;
        _candidate = null;
        _touch = null;
    }
}
