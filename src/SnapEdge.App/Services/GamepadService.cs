using System.Runtime.InteropServices;
using System.Windows.Threading;
using SnapEdge.Core;

namespace SnapEdge.App.Services;

public sealed class GamepadService
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Task _worker;
    private volatile PadOptions _options = new(false, 0, PadButton.None, null);
    private volatile bool _stopping;

    public GamepadService() : this(new XInput()) { }

    // A caller driving Poll/Deliver synchronously needs no background reader.
    internal GamepadService(IPadStateSource? source)
    {
        _worker = source is null ? Task.CompletedTask : Task.Run(() => PollAsync(new PadPoller(source, TimeProvider.System)));
    }

    internal PadOptions Options => _options;
    public event Action<string, PadButton, DateTimeOffset>? Triggered;
    public event Action? StatusChanged;
    public PadStatus Status { get; private set; }
    public bool Unavailable { get; private set; }
    public bool IsRecording => _options.Recording;

    public void Configure(bool enabled, int slot, PadButton binding, string? scopeKey, bool paused) =>
        SetOptions(new(enabled, slot, binding, scopeKey, paused, enabled && IsRecording));

    public void SetRecording(bool recording) =>
        SetOptions(_options with { Recording = recording && _options.Enabled && !Unavailable });

    private void SetOptions(PadOptions options)
    {
        _dispatcher.VerifyAccess();
        if (_stopping || options == _options)
            return;

        _options = options;
        if (_wake.CurrentCount == 0)
            _wake.Release();
        Status = options.Enabled ? new(Status.ConnectedMask) : default;
        StatusChanged?.Invoke();
    }

    public Task ShutdownAsync()
    {
        _dispatcher.VerifyAccess();
        if (!_stopping)
        {
            _stopping = true;
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }
        return _worker;
    }

    private async Task PollAsync(PadPoller poller)
    {
        PadOptions? sent = null;
        var last = default(PadStatus);
        // A periodic timer avoids accumulating a full Windows timer tick of drift per sample.
        using var timer = new PeriodicTimer(Timeout.InfiniteTimeSpan);
        var sampling = false;
        while (!_stopping)
        {
            var options = _options;
            var connected = false;
            if (options.Enabled)
            {
                PadPollResult result;
                try
                {
                    result = poller.Poll(options);
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        Unavailable = true;
                        SetRecording(false);
                        StatusChanged?.Invoke();
                    });
                    return;
                }

                connected = result.Status.ConnectedMask != 0;
                if (!ReferenceEquals(options, sent) || result.Status != last || result.TriggerMask != 0)
                {
                    // At most one pending dispatch. Stale input cannot target a different game.
                    await DispatchAsync(options, result);
                    sent = options;
                    last = result.Status;
                }
            }
            if (sampling != connected)
            {
                sampling = connected;
                timer.Period = sampling ? TimeSpan.FromMilliseconds(PadPoller.SampleMilliseconds) : Timeout.InfiniteTimeSpan;
            }
            if (sampling)
                await timer.WaitForNextTickAsync().ConfigureAwait(false);
            else
                await _wake.WaitAsync(options.Enabled ? PadPoller.ProbeMilliseconds : Timeout.Infinite).ConfigureAwait(false);
        }
    }

    private DispatcherOperation DispatchAsync(PadOptions options, PadPollResult result) =>
        _dispatcher.InvokeAsync(() => Deliver(options, result), DispatcherPriority.Input);

    internal void Deliver(PadOptions options, PadPollResult result)
    {
        if (_stopping || !ReferenceEquals(_options, options))
            return;

        if (Status != result.Status)
        {
            Status = result.Status;
            StatusChanged?.Invoke();
        }
        for (var bits = result.TriggerMask; bits != 0; bits &= bits - 1)
        {
            if (!_stopping && ReferenceEquals(_options, options) && options.ScopeKey != null)
                Triggered?.Invoke(options.ScopeKey, options.Binding, result.TriggeredAt);
        }
    }

    private sealed class XInput : IPadStateSource
    {
        public PadSample? Read(int slot)
        {
            var error = XInputGetState((uint)(slot - 1), out var state);
            return error switch
            {
                0 => new PadSample(state.Buttons, state.LeftTrigger, state.RightTrigger),
                1167 => null, // ERROR_DEVICE_NOT_CONNECTED
                _ => throw new IOException($"XInput 读取失败（{error}）"),
            };
        }

        [DllImport("xinput1_4.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint XInputGetState(uint index, out State state);

        // XINPUT_STATE contains dwPacketNumber followed by a 12-byte XINPUT_GAMEPAD.
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct State
        {
            [FieldOffset(4)] public ushort Buttons;
            [FieldOffset(6)] public byte LeftTrigger;
            [FieldOffset(7)] public byte RightTrigger;
        }
    }
}
