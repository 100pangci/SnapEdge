using Xunit;
using static SnapEdge.Core.PadButton;

namespace SnapEdge.Core.Tests;

public sealed class PadPollerTests
{
    private const PadButton Combo = Back | RightShoulder;
    private readonly Source _source = new();
    private readonly Clock _clock = new();
    private readonly PadPoller _poller;
    private PadOptions _options = new(true, 0, Combo, "window A");

    public PadPollerTests() => _poller = new PadPoller(_source, _clock);

    [Theory]
    [InlineData(Back)]
    [InlineData(RightShoulder)]
    public void TriggersAtFirstCompleteSampleAndRequiresFullRelease(PadButton first)
    {
        Assert.Equal(0, Read(None).TriggerMask);
        Assert.Equal(0, Read(first).TriggerMask);
        var shot = Read(Combo);
        Assert.Equal(1, shot.TriggerMask);
        Assert.Equal(_clock.GetLocalNow(), shot.TriggeredAt);
        for (var i = 0; i < 125; i++)
            Assert.Equal(0, Read(Combo).TriggerMask);
        Assert.Equal(0, Read(first).TriggerMask);
        Assert.Equal(0, Read(Combo).TriggerMask);
        Read(None);
        Assert.Equal(1, Read(Combo).TriggerMask);
    }

    [Fact]
    public void IndependentTriggerHysteresisWorksForThreeKeyBinding()
    {
        _options = _options with { Binding = A | LeftTrigger | RightTrigger };
        Read(None);
        Assert.Equal(0, Read(A, 159, 255).TriggerMask);
        Assert.Equal(1, Read(A, 160, 128).TriggerMask);
        Read(None, 97, 0);
        Assert.Equal(0, Read(A, 180, 200).TriggerMask);
        Read(None, 96, 96);
        Assert.Equal(1, Read(A, 160, 160).TriggerMask);
    }

    [Fact]
    public void DoesNotCombineControllersAndFiltersByOneBasedSlot()
    {
        _source.States[3] = new PadSample();
        Assert.Equal(9, Read(None).Status.ConnectedMask);
        _source.States[3] = new PadSample((ushort)Back);
        Assert.Equal(0, Read(RightShoulder).TriggerMask);
        _source.States[3] = new PadSample((ushort)Combo);
        Assert.Equal(9, Read(Combo).TriggerMask);
        _options = _options with { Slot = 4 };
        _source.States[3] = new PadSample();
        Read(None);
        _source.States[3] = new PadSample((ushort)Combo);
        Assert.Equal(8, Read(Combo).TriggerMask);
    }

    [Fact]
    public void RecordingKeepsPeakChordOnOnePadAndDoesNotCapture()
    {
        _options = _options with { Recording = true };
        _source.States[2] = new PadSample();
        Assert.Equal(None, Read(Combo).Status.Candidate);
        Read(None);
        Read(Back);
        _source.States[2] = new PadSample((ushort)(X | Y | Start));
        var recorded = Read(Combo);
        Assert.Equal(0, recorded.TriggerMask);
        Assert.Equal(1, recorded.Status.RecordingSlot);
        Assert.Equal(Combo, Read(RightShoulder).Status.Candidate);
        Assert.Equal(Combo, Read(None).Status.Candidate);
        Assert.Equal(X | Y, Read(X | Y).Status.Candidate);
        _options = _options with { Recording = false };
        Assert.Equal(0, Read(Combo).TriggerMask);
    }

    [Fact]
    public void DisconnectBacksOffAndRequiresReleaseOnReconnect()
    {
        Read(None);
        _source.States[0] = null;
        Assert.Equal(0, _poller.Poll(_options).Status.ConnectedMask);
        var reads = _source.Reads;
        for (var i = 0; i < 50; i++)
            Assert.Equal(0, Read(Combo).Status.ConnectedMask);
        Assert.Equal(reads, _source.Reads);
        _clock.Advance(300);
        var held = Read(Combo);
        Assert.Equal(1, held.Status.ConnectedMask);
        Assert.Equal(0, held.TriggerMask);
        Read(None);
        Assert.Equal(1, Read(Combo).TriggerMask);
    }

    [Fact]
    public void PausingScopeChangeAndResumeDoNotReplayHeldButtons()
    {
        Assert.Equal(0, Read(Combo).TriggerMask);
        Read(None);
        _options = _options with { ScopeKey = "window B" };
        Assert.Equal(0, Read(Combo).TriggerMask);
        Read(None);
        _options = _options with { Binding = X | Y };
        Assert.Equal(0, Read(X | Y).TriggerMask);
        foreach (var inactive in new[] { _options with { Paused = true }, _options with { ScopeKey = null }, _options with { Binding = None } })
        {
            var active = _options;
            _options = inactive;
            Read(None);
            Assert.Equal(0, Read(X | Y).TriggerMask);
            _options = active;
            Assert.Equal(0, Read(X | Y).TriggerMask);
        }
        Read(None);
        _clock.Advance(30_000);
        Assert.Equal(0, Read(X | Y).TriggerMask);
        Read(None);
        Assert.Equal(1, Read(X | Y).TriggerMask);
    }

    [Fact]
    public void DisabledDoesNotPollAndRapidReenableInvalidatesPreviousState()
    {
        Read(None);
        var reads = _source.Reads;
        _options = _options with { Enabled = false };
        Assert.Equal(0, Read(Combo).TriggerMask);
        Assert.Equal(reads, _source.Reads);
        _options = _options with { Enabled = true };
        Assert.Equal(0, Read(Combo).TriggerMask);
        Read(None);
        // Both changes occurred between samples. Values compare equal, epochs differ.
        _options = _options with { Enabled = false };
        _options = _options with { Enabled = true };
        Assert.Equal(0, Read(Combo).TriggerMask);
    }

    [Fact]
    public void DeviceReadErrorRecoversLikeReconnect()
    {
        Read(None);
        _source.Fail = true;
        Assert.True(Read(Combo).Status.ReadError);
        _clock.Advance(1100);
        _source.Fail = false;
        Assert.Equal(0, Read(Combo).TriggerMask);
        Assert.False(Read(None).Status.ReadError);
        Assert.Equal(1, Read(Combo).TriggerMask);
    }

    [Theory]
    [InlineData(None)]
    [InlineData(A | A)]
    [InlineData(Up | Down)]
    [InlineData(Left | Right | A)]
    [InlineData(Back | Start | X | Y)]
    [InlineData(Back | (PadButton)0x400)]
    public void RejectsInvalidChords(PadButton chord) => Assert.False(PadChord.IsValid(chord));

    [Fact]
    public void SupportsOnlyReadableButtonsAndMasksReservedBits()
    {
        Assert.Equal("Back + RB", PadChord.Format(PadChord.Recommended));
        Assert.True(PadChord.IsValid(Up | Right | LeftThumb));
        _options = _options with { Recording = true };
        Read(None);
        Assert.Equal(Combo, Read(Combo | (PadButton)0xc00).Status.Candidate);
    }

    private PadPollResult Read(PadButton buttons, byte left = 0, byte right = 0)
    {
        _source.States[0] = new PadSample((ushort)buttons, left, right);
        _clock.Advance(PadPoller.SampleMilliseconds);
        return _poller.Poll(_options);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public void Advance(int milliseconds) => _now = _now.AddMilliseconds(milliseconds);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Source : IPadStateSource
    {
        public readonly PadSample?[] States = new PadSample?[4];
        public int Reads;
        public bool Fail;

        public PadSample? Read(int slot)
        {
            Reads++;
            return Fail ? throw new IOException() : States[slot - 1];
        }
    }
}
