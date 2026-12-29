using System.Numerics;

namespace SnapEdge.Core;

// The low 16 bits mirror XINPUT_GAMEPAD.wButtons, excluding reserved bits.
[Flags]
public enum PadButton : uint
{
    None = 0,
    Up = 0x0001,
    Down = 0x0002,
    Left = 0x0004,
    Right = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
    LeftTrigger = 0x10000,
    RightTrigger = 0x20000,
}

public static class PadChord
{
    public const PadButton Recommended = PadButton.Back | PadButton.RightShoulder;
    internal const PadButton Digital = (PadButton)0xf3ff;
    private const PadButton Supported = Digital | PadButton.LeftTrigger | PadButton.RightTrigger;

    public static bool IsValid(PadButton buttons) =>
        (buttons & ~Supported) == 0 &&
        BitOperations.PopCount((uint)buttons) is 2 or 3 &&
        !buttons.HasFlag(PadButton.Up | PadButton.Down) &&
        !buttons.HasFlag(PadButton.Left | PadButton.Right);

    public static string Format(PadButton buttons) => buttons == PadButton.None ? "未绑定" :
        string.Join(" + ", Enum.GetValues<PadButton>()
            .Where(key => key != PadButton.None && buttons.HasFlag(key))
            .Select(key => key switch
            {
                PadButton.Up => "↑",
                PadButton.Down => "↓",
                PadButton.Left => "←",
                PadButton.Right => "→",
                PadButton.LeftThumb => "LS",
                PadButton.RightThumb => "RS",
                PadButton.LeftShoulder => "LB",
                PadButton.RightShoulder => "RB",
                PadButton.LeftTrigger => "LT",
                PadButton.RightTrigger => "RT",
                _ => key.ToString(),
            }));
}
