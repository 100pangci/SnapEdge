namespace SnapEdge.Core;

/// <summary>The root is the only mutable document edited and persisted by the dispatcher.</summary>
public sealed class AppSettings
{
    public const int CurrentVersion = 2;
    public int Version => CurrentVersion;
    public string SaveDirectory { get; set; } = DefaultDirectory;
    public ArchiveLayout Layout { get; set; }
    public string FileNameTemplate { get; set; } = ArchivePlan.DefaultTemplate;
    public bool CropClientArea { get; set; } = true;
    public bool AutoCropBlackBorders { get; set; } = true;
    public byte BlackBrightnessThreshold { get; set; } = 18;
    public byte BlackColorTolerance { get; set; } = 20;
    public bool CopyToClipboard { get; set; }
    public bool ShowCaptureFeedback { get; set; } = true;
    public double ButtonOpacity { get; set; } = 0.9;
    public double ButtonSize { get; set; } = 62;
    public bool AutoSnap { get; set; } = true;
    public bool AutoPeek { get; set; } = true;
    public bool LaunchAtStartup { get; set; }
    public string? MonitorDeviceName { get; set; }
    public string SnapSide { get; set; } = "Right";
    public double HorizontalPositionFraction { get; set; } = 0.98;
    public double VerticalPositionFraction { get; set; } = 0.5;
    public bool GamepadEnabled { get; set; }
    public bool AllowAnyForeground { get; set; }
    public int GamepadSlot { get; set; }
    public PadButton Binding { get; set; } = PadChord.Recommended;
    public List<GameProfile> Profiles { get; set; } = [];

    private static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify),
        "SnapEdge");

    public BlackBorderOptions ToBlackBorderOptions() => new()
    {
        BrightnessThreshold = BlackBrightnessThreshold,
        ColorTolerance = BlackColorTolerance,
    };

    public void Normalize()
    {
        SaveDirectory = string.IsNullOrWhiteSpace(SaveDirectory)
            ? DefaultDirectory
            : Environment.ExpandEnvironmentVariables(SaveDirectory.Trim());
        FileNameTemplate ??= ArchivePlan.DefaultTemplate;
        if (!Enum.IsDefined(Layout))
            Layout = ArchiveLayout.Flat;
        ButtonOpacity = Math.Clamp(ButtonOpacity, 0.45, 1.0);
        ButtonSize = Math.Clamp(ButtonSize, 48, 96);
        HorizontalPositionFraction = Math.Clamp(HorizontalPositionFraction, 0, 1);
        VerticalPositionFraction = Math.Clamp(VerticalPositionFraction, 0, 1);
        SnapSide = NormalizeSide(SnapSide);
        BlackBrightnessThreshold = Math.Min(BlackBrightnessThreshold, (byte)128);
        BlackColorTolerance = Math.Min(BlackColorTolerance, (byte)128);
        if (GamepadSlot is < 0 or > 4)
            GamepadSlot = 0;
        if (!PadChord.IsValid(Binding))
            Binding = PadButton.None;

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Profiles ??= [];
        Profiles.RemoveAll(profile =>
        {
            if (NormalizeExecutable(profile?.ExecutablePath) is not { } path || !paths.Add(path))
                return true;
            profile!.ExecutablePath = path;
            profile.Normalize();
            return false;
        });
        foreach (var (profile, folder) in ArchivePlan.AssignFolders(Profiles))
            profile.AssignedFolder = folder;
    }

    internal static string NormalizeSide(string? side) =>
        string.Equals(side, "Left", StringComparison.OrdinalIgnoreCase) ? "Left" : "Right";

    public static string? NormalizeExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        path = path.Trim();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];
        try
        {
            return Path.IsPathFullyQualified(path) && Path.HasExtension(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public GameProfile? Find(string? path) => NormalizeExecutable(path) is { } normalized
        ? Profiles.Find(p => StringComparer.OrdinalIgnoreCase.Equals(p.ExecutablePath, normalized))
        : null;

    public GameProfile AddProfile(string path, bool gameDate = false)
    {
        if (Find(path) is { } existing)
            return existing;
        var normalized = NormalizeExecutable(path) ?? throw new ArgumentException("请选择可执行文件的完整路径。");
        var profile = new GameProfile
        {
            ExecutablePath = normalized,
            DisplayName = Path.GetFileNameWithoutExtension(normalized),
            Layout = gameDate ? ArchiveLayout.GameDate : null,
        };
        Profiles.Add(profile);
        return profile;
    }

    public bool Rebind(GameProfile profile, string path)
    {
        if (!Profiles.Contains(profile) || NormalizeExecutable(path) is not { } normalized ||
            (Find(normalized) is { } other && other != profile))
            return false;
        profile.ExecutablePath = normalized;
        return true;
    }

    public void SetPosition(GameProfile? profile, AppSettings position)
    {
        if (profile is null)
        {
            MonitorDeviceName = position.MonitorDeviceName;
            SnapSide = position.SnapSide;
            HorizontalPositionFraction = position.HorizontalPositionFraction;
            VerticalPositionFraction = position.VerticalPositionFraction;
        }
        else if (Profiles.Contains(profile))
        {
            profile.MonitorDeviceName = position.MonitorDeviceName;
            profile.SnapSide = position.SnapSide;
            profile.HorizontalPositionFraction = position.HorizontalPositionFraction;
            profile.VerticalPositionFraction = position.VerticalPositionFraction;
        }
    }

    public AppSettings Resolve(string? path)
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.Profiles = [];
        if (Find(path) is not { } profile)
            return copy;

        copy.MonitorDeviceName = profile.MonitorDeviceName ?? MonitorDeviceName;
        copy.SnapSide = profile.SnapSide ?? SnapSide;
        copy.HorizontalPositionFraction = profile.HorizontalPositionFraction ?? HorizontalPositionFraction;
        copy.VerticalPositionFraction = profile.VerticalPositionFraction ?? VerticalPositionFraction;
        copy.ButtonSize = profile.ButtonSize ?? ButtonSize;
        copy.ButtonOpacity = profile.ButtonOpacity ?? ButtonOpacity;
        copy.AutoSnap = profile.AutoSnap ?? AutoSnap;
        copy.AutoPeek = profile.AutoPeek ?? AutoPeek;
        copy.CropClientArea = profile.CropClientArea ?? CropClientArea;
        copy.AutoCropBlackBorders = profile.AutoCropBlackBorders ?? AutoCropBlackBorders;
        copy.BlackBrightnessThreshold = profile.BlackBrightnessThreshold ?? BlackBrightnessThreshold;
        copy.BlackColorTolerance = profile.BlackColorTolerance ?? BlackColorTolerance;
        copy.SaveDirectory = profile.SaveDirectory ?? SaveDirectory;
        copy.Layout = profile.Layout ?? Layout;
        copy.FileNameTemplate = profile.FileNameTemplate ?? FileNameTemplate;
        copy.CopyToClipboard = profile.CopyToClipboard ?? CopyToClipboard;
        copy.ShowCaptureFeedback = profile.ShowCaptureFeedback ?? ShowCaptureFeedback;
        copy.Binding = profile.Binding ?? Binding;
        return copy;
    }

    public ArchivePlan ArchiveFor(string? path)
    {
        var normalized = NormalizeExecutable(path);
        var profile = Find(normalized);
        var exe = Path.GetFileNameWithoutExtension(normalized) ?? ArchivePlan.Unknown;
        var game = string.IsNullOrWhiteSpace(profile?.DisplayName) ? exe : profile.DisplayName;
        var folder = profile != null ? profile.AssignedFolder ?? ArchivePlan.AssignFolders(Profiles)[profile]
            : normalized == null ? ArchivePlan.Unknown : ArchivePlan.Distinguish(exe, normalized);
        return new ArchivePlan(profile?.SaveDirectory ?? SaveDirectory, profile?.Layout ?? Layout,
            profile?.FileNameTemplate ?? FileNameTemplate, game, exe, folder);
    }
}
