using System.Text.Json.Serialization;

namespace SnapEdge.Core;

public enum ProfileGroup { Position, Appearance, Capture, Output, Gamepad, All }

/// <summary>Null means inherited. A false value or an empty chord is an explicit override.</summary>
public sealed class GameProfile
{
    // A validated assignment can be reused directly on the input thread until either
    // part of its identity changes. Reallocation happens when taking a preview or saving.
    public string ExecutablePath
    {
        get;
        set
        {
            if (!string.Equals(field, value, StringComparison.OrdinalIgnoreCase))
                AssignedFolder = null;
            field = value;
        }
    } = "";

    public string DisplayName
    {
        get;
        set
        {
            if (field != value)
                AssignedFolder = null;
            field = value;
        }
    } = "";

    [JsonInclude] public string? AssignedFolder { get; internal set; }
    public string? MonitorDeviceName { get; set; }
    public string? SnapSide { get; set; }
    public double? HorizontalPositionFraction { get; set; }
    public double? VerticalPositionFraction { get; set; }
    public double? ButtonSize { get; set; }
    public double? ButtonOpacity { get; set; }
    public bool? AutoSnap { get; set; }
    public bool? AutoPeek { get; set; }
    public bool? CropClientArea { get; set; }
    public bool? AutoCropBlackBorders { get; set; }
    public byte? BlackBrightnessThreshold { get; set; }
    public byte? BlackColorTolerance { get; set; }
    public string? SaveDirectory { get; set; }
    public ArchiveLayout? Layout { get; set; }
    public string? FileNameTemplate { get; set; }
    public bool? CopyToClipboard { get; set; }
    public bool? ShowCaptureFeedback { get; set; }
    public PadButton? Binding { get; set; }

    public void Reset(ProfileGroup group = ProfileGroup.All)
    {
        if (group is ProfileGroup.Position or ProfileGroup.All)
        {
            MonitorDeviceName = SnapSide = null;
            HorizontalPositionFraction = VerticalPositionFraction = null;
        }
        if (group is ProfileGroup.Appearance or ProfileGroup.All)
        {
            ButtonSize = ButtonOpacity = null;
            AutoSnap = AutoPeek = null;
        }
        if (group is ProfileGroup.Capture or ProfileGroup.All)
        {
            CropClientArea = AutoCropBlackBorders = null;
            BlackBrightnessThreshold = BlackColorTolerance = null;
        }
        if (group is ProfileGroup.Output or ProfileGroup.All)
        {
            SaveDirectory = FileNameTemplate = null;
            Layout = null;
            CopyToClipboard = ShowCaptureFeedback = null;
        }
        if (group is ProfileGroup.Gamepad or ProfileGroup.All)
            Binding = null;
    }

    internal void Normalize()
    {
        DisplayName ??= "";
        if (SnapSide != null)
            SnapSide = AppSettings.NormalizeSide(SnapSide);
        if (HorizontalPositionFraction is { } x)
            HorizontalPositionFraction = Math.Clamp(x, 0, 1);
        if (VerticalPositionFraction is { } y)
            VerticalPositionFraction = Math.Clamp(y, 0, 1);
        if (ButtonOpacity is { } opacity)
            ButtonOpacity = Math.Clamp(opacity, 0.45, 1);
        if (ButtonSize is { } size)
            ButtonSize = Math.Clamp(size, 48, 96);
        if (BlackBrightnessThreshold > 128)
            BlackBrightnessThreshold = 128;
        if (BlackColorTolerance > 128)
            BlackColorTolerance = 128;
        if (SaveDirectory != null)
            SaveDirectory = string.IsNullOrWhiteSpace(SaveDirectory)
                ? null : Environment.ExpandEnvironmentVariables(SaveDirectory.Trim());
        if (Layout is { } layout && !Enum.IsDefined(layout))
            Layout = null;
        if (Binding is { } chord && !PadChord.IsValid(chord))
            Binding = PadButton.None;
    }
}
