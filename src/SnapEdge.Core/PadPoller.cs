using System.Numerics;

namespace SnapEdge.Core;

public readonly record struct PadSample(ushort Digital, byte LeftTrigger = 0, byte RightTrigger = 0);

public interface IPadStateSource
{
    // One-based, as displayed in settings. A missing device returns null.
    PadSample? Read(int slot);
}

public sealed record PadOptions(bool Enabled, int Slot, PadButton Binding, string? ScopeKey,
    bool Paused = false, bool Recording = false);

public readonly record struct PadStatus(int ConnectedMask, int RecordingSlot = 0,
    PadButton Pressed = PadButton.None, PadButton Candidate = PadButton.None, bool ReadError = false);

public readonly record struct PadPollResult(PadStatus Status, int TriggerMask, DateTimeOffset TriggeredAt);

/// <summary>Single-reader state. A new options instance invalidates any held combination.</summary>
public sealed class PadPoller(IPadStateSource source, TimeProvider clock)
{
    public const int ProbeMilliseconds = 1000;
    public const int SampleMilliseconds = 16;
    private const int TriggerDown = 160;
    private const int TriggerUp = 96;
    private readonly Controller[] _pads = [new(), new(), new(), new()];
    private PadOptions? _previous;
    private long _lastPoll;
    private int _recordingSlot;
    private PadButton _candidate;

    public PadPollResult Poll(PadOptions options)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        // Include time asleep. Never turn a held key into a new press on resume.
        if (!ReferenceEquals(_previous, options) || now - _lastPoll is < 0 or > 500)
        {
            foreach (var pad in _pads)
                pad.Armed = false;
            _candidate = PadButton.None;
            _recordingSlot = 0;
        }
        _previous = options;
        _lastPoll = now;
        if (!options.Enabled)
            return default;

        var capture = !options.Paused && !options.Recording &&
                      options.ScopeKey != null && PadChord.IsValid(options.Binding);
        var connected = 0;
        var triggered = 0;
        var error = false;
        var at = default(DateTimeOffset);
        for (var i = 0; i < _pads.Length; i++)
        {
            var pad = _pads[i];
            var slot = i + 1;
            if (pad.NextProbe <= now || pad.NextProbe > now + ProbeMilliseconds)
                pad.Read(source, slot, now);

            error |= pad.ReadError;
            if (!pad.Connected)
            {
                if (slot == _recordingSlot)
                {
                    _recordingSlot = 0;
                    _candidate = PadButton.None;
                }
                continue;
            }

            connected |= 1 << i;
            if (options.Slot != 0 && options.Slot != slot)
                continue;
            if (options.Recording)
            {
                Record(pad, slot);
            }
            else if (capture)
            {
                if ((pad.Pressed & options.Binding) == 0)
                    pad.Armed = true;
                else if (pad.Armed && pad.Pressed.HasFlag(options.Binding))
                {
                    pad.Armed = false;
                    if (triggered == 0)
                        at = clock.GetLocalNow();
                    triggered |= 1 << i;
                }
            }
        }

        var pressed = _recordingSlot == 0 ? PadButton.None : _pads[_recordingSlot - 1].Pressed;
        return new(new(connected, _recordingSlot, pressed, _candidate, error), triggered, at);
    }

    private void Record(Controller pad, int slot)
    {
        if (pad.Pressed == PadButton.None)
        {
            pad.Armed = true;
            return;
        }
        if (!pad.Armed || (_recordingSlot != 0 && slot != _recordingSlot))
            return;
        _recordingSlot = slot;
        // Keep the largest simultaneous chord as individual keys come up.
        if (pad.StartedPress || BitOperations.PopCount((uint)pad.Pressed) >= BitOperations.PopCount((uint)_candidate))
            _candidate = pad.Pressed;
    }

    private sealed class Controller
    {
        public bool Connected;
        public bool Armed;
        public bool ReadError;
        public bool StartedPress;
        public long NextProbe;
        public PadButton Pressed;

        public void Read(IPadStateSource source, int slot, long now)
        {
            PadSample? sample;
            try
            {
                sample = source.Read(slot);
                ReadError = false;
            }
            catch (IOException)
            {
                sample = null;
                ReadError = true;
            }
            if (sample is not { } state)
            {
                NextProbe = now + ProbeMilliseconds;
                Connected = Armed = false;
                Pressed = PadButton.None;
                return;
            }

            Connected = true;
            NextProbe = 0;
            var buttons = (PadButton)state.Digital & PadChord.Digital;
            if (Down(PadButton.LeftTrigger, state.LeftTrigger))
                buttons |= PadButton.LeftTrigger;
            if (Down(PadButton.RightTrigger, state.RightTrigger))
                buttons |= PadButton.RightTrigger;
            StartedPress = Pressed == PadButton.None && buttons != PadButton.None;
            Pressed = buttons;
        }

        private bool Down(PadButton trigger, byte value) =>
            Pressed.HasFlag(trigger) ? value > TriggerUp : value >= TriggerDown;
    }
}
