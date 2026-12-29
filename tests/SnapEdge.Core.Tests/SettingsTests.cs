using System.Text;
using System.Text.Json;
using SnapEdge.App.Services;
using Xunit;

namespace SnapEdge.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("SnapEdge-settings-");
    private string Config => Path.Combine(_temp.FullName, "settings.json");
    public void Dispose() => _temp.Delete(recursive: true);

    [Fact]
    public async Task MigratesOriginalUnversionedDocumentOnceWithoutLosingPreferences()
    {
        const string legacy = """
            {
              "SaveDirectory": "D:\\旧图\\保存",
              "CropClientArea": false,
              "AutoCropBlackBorders": false,
              "BlackBrightnessThreshold": 27,
              "BlackColorTolerance": 17,
              "CopyToClipboard": true,
              "ShowCaptureFeedback": false,
              "ButtonOpacity": 0.58,
              "ButtonSize": 85,
              "AutoSnap": false,
              "AutoPeek": false,
              "LaunchAtStartup": true,
              "MonitorDeviceName": "\\\\.\\DISPLAY2",
              "SnapSide": "Left",
              "HorizontalPositionFraction": 0.18,
              "VerticalPositionFraction": 0.78
            }
            """;
        await File.WriteAllTextAsync(Config, legacy);
        var service = new SettingsService(Config);
        var migrated = await service.LoadAsync();
        Assert.Null(service.Warning);
        Assert.Equal(legacy, await File.ReadAllTextAsync(Config + ".v1.bak"));
        var current = await File.ReadAllTextAsync(Config);
        using var json = JsonDocument.Parse(current);
        Assert.Equal(AppSettings.CurrentVersion, json.RootElement.GetProperty("Version").GetInt32());
        var loaded = await new SettingsService(Config).LoadAsync();
        Assert.Equal(current, await File.ReadAllTextAsync(Config));
        Assert.Single(_temp.GetFiles("*.bak"));
        foreach (var settings in new[] { migrated, loaded })
        {
            Assert.Equal(@"D:\旧图\保存", settings.SaveDirectory);
            Assert.False(settings.CropClientArea);
            Assert.False(settings.AutoCropBlackBorders);
            Assert.Equal(27, settings.BlackBrightnessThreshold);
            Assert.Equal(17, settings.BlackColorTolerance);
            Assert.True(settings.CopyToClipboard);
            Assert.False(settings.ShowCaptureFeedback);
            Assert.Equal(0.58, settings.ButtonOpacity);
            Assert.Equal(85, settings.ButtonSize);
            Assert.False(settings.AutoSnap);
            Assert.False(settings.AutoPeek);
            Assert.True(settings.LaunchAtStartup);
            Assert.Equal(@"\\.\DISPLAY2", settings.MonitorDeviceName);
            Assert.Equal("Left", settings.SnapSide);
            Assert.Equal(0.18, settings.HorizontalPositionFraction);
            Assert.Equal(0.78, settings.VerticalPositionFraction);
            Assert.Equal(ArchiveLayout.Flat, settings.Layout);
            Assert.Equal(ArchivePlan.DefaultTemplate, settings.FileNameTemplate);
            Assert.False(settings.GamepadEnabled);
            Assert.Empty(settings.Profiles);
        }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"Version":3}""")]
    [InlineData("""{"SchemaVersion":"future"}""")]
    public async Task RejectsBadOrNewDocumentsAndLeavesOriginalUntouchedEvenOnFlush(string source)
    {
        await File.WriteAllTextAsync(Config, source);
        var service = new SettingsService(Config);
        var settings = await service.LoadAsync();
        Assert.True(service.IsReadOnly);
        Assert.NotNull(service.Warning);
        settings.AddProfile(@"C:\A\game.exe");
        await service.SaveAsync(settings);
        Assert.Equal(source, await File.ReadAllTextAsync(Config));
        Assert.Single(_temp.GetFiles());
    }

    [Fact]
    public async Task Utf8BomAndPreviousBackupSurviveMigrationByteForByte()
    {
        await File.WriteAllTextAsync(Config, """{"ButtonSize":90}""", Encoding.UTF8);
        var original = await File.ReadAllBytesAsync(Config);
        await File.WriteAllTextAsync(Config + ".v1.bak", "earlier file");
        var service = new SettingsService(Config);
        var s = await service.LoadAsync();
        Assert.Null(service.Warning);
        Assert.Equal(90, s.ButtonSize);
        Assert.Equal("earlier file", await File.ReadAllTextAsync(Config + ".v1.bak"));
        var extra = Assert.Single(_temp.GetFiles("settings.json.*.v1.bak"));
        Assert.Equal(original, await File.ReadAllBytesAsync(extra.FullName));
    }

    [Fact]
    public async Task FailedBackupPreventsMigrationAndLaterWrites()
    {
        const string source = """{"ButtonSize":90}""";
        await File.WriteAllTextAsync(Config, source);
        Directory.CreateDirectory(Config + ".v1.bak");
        var service = new SettingsService(Config);
        var s = await service.LoadAsync();
        Assert.True(service.IsReadOnly);
        Assert.Equal(90, s.ButtonSize);
        await service.SaveAsync(s);
        Assert.Equal(source, await File.ReadAllTextAsync(Config));
    }

    [Fact]
    public async Task ReadFailureCannotBeFollowedByAnAccidentalOverwrite()
    {
        const string source = """{"AutoPeek":false}""";
        await File.WriteAllTextAsync(Config, source);
        var service = new SettingsService(Config);
        using (File.Open(Config, FileMode.Open, FileAccess.Read, FileShare.None))
            await service.LoadAsync();
        Assert.True(service.IsReadOnly);
        await service.SaveAsync(new AppSettings());
        Assert.Equal(source, await File.ReadAllTextAsync(Config));
    }

    [Fact]
    public async Task FailedReplacementLeavesNoTemporaryFileAndRetryIsPossible()
    {
        var service = new SettingsService(Config);
        var s = new AppSettings();
        await service.SaveAsync(s);
        var original = await File.ReadAllBytesAsync(Config);
        using (File.Open(Config, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            s.ButtonSize = 90;
            var error = await Record.ExceptionAsync(() => service.SaveAsync(s));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(Config));
        Assert.Empty(_temp.GetFiles("*.tmp"));
        await service.SaveAsync(s);
        Assert.Equal(90, (await service.LoadAsync()).ButtonSize);
    }

    [Fact]
    public async Task MissingAndOutOfRangeValuesDoNotResetOtherFields()
    {
        await File.WriteAllTextAsync(Config, """
            {"BlackBrightnessThreshold":999,"BlackColorTolerance":-1,
             "ButtonSize":8,"ButtonOpacity":1.1,"AutoSnap":false,
             "Profiles":[null,{"ExecutablePath":"relative.exe"},
                {"ExecutablePath":"C:\\a.exe","ButtonOpacity":0.1,"VerticalPositionFraction":2},
                {"ExecutablePath":"C:\\A.exe"}]}
            """);
        var service = new SettingsService(Config);
        var s = await service.LoadAsync();
        Assert.Null(service.Warning);
        Assert.Equal(128, s.BlackBrightnessThreshold);
        Assert.Equal(0, s.BlackColorTolerance);
        Assert.Equal(48, s.ButtonSize);
        Assert.Equal(1, s.ButtonOpacity);
        Assert.False(s.AutoSnap);
        Assert.True(s.AutoPeek);
        var profile = Assert.Single(s.Profiles);
        Assert.Equal(0.45, profile.ButtonOpacity);
        Assert.Equal(1, profile.VerticalPositionFraction);
    }

    [Fact]
    public void MatchUsesCanonicalPathOnlyAndAutoMatchingIsReadOnly()
    {
        var s = new AppSettings();
        var a = s.AddProfile(@"C:\one\game.exe");
        var b = s.AddProfile(@"C:\two\game.exe", gameDate: true);
        Assert.Equal(ArchiveLayout.GameDate, b.Layout);
        var w = new WindowTarget(7, 12, 3, @"\\?\c:\ONE\GAME.EXE", "第一章");
        foreach (var target in new[] { w, w with { Title = "第二章" }, w with { Handle = 8 } })
            Assert.Same(a, s.Find(target.ExecutablePath));
        Assert.Same(a, s.AddProfile(@"c:\one\sub\..\game.exe"));
        Assert.Same(b, s.Find(@"C:\two\game.exe"));
        Assert.False(s.Rebind(b, a.ExecutablePath));
        Assert.True(s.Rebind(b, @"C:\three\game.exe"));
        Assert.Null(s.Find(@"C:\two\game.exe"));
        Assert.Null(s.Find(null));
        Assert.Null(s.Find("game.exe"));
        Assert.Equal(s.Layout, s.Resolve(@"C:\other\game.exe").Layout);
        Assert.Equal(2, s.Profiles.Count);
    }

    [Fact]
    public void NullInheritsFalseDisablesAndDeletingAProfileDoesNotChangeTheFrozenSnapshot()
    {
        var s = new AppSettings();
        var p = s.AddProfile(@"C:\a.exe");
        p.AutoPeek = p.CropClientArea = p.ShowCaptureFeedback = false;
        p.Binding = PadButton.None;
        var frozen = s.Resolve(p.ExecutablePath);
        s.CopyToClipboard = true;
        s.ButtonSize = 88;
        var live = s.Resolve(p.ExecutablePath);
        Assert.True(live.CopyToClipboard);
        Assert.Equal(88, live.ButtonSize);
        Assert.False(live.ShowCaptureFeedback);
        Assert.Equal(PadButton.None, live.Binding);
        Assert.False(live.AutoPeek);
        Assert.False(live.CropClientArea);
        p.Reset(ProfileGroup.Capture);
        Assert.True(s.Resolve(p.ExecutablePath).CropClientArea);
        Assert.False(p.AutoPeek);
        p.Reset();
        Assert.Null(p.AutoPeek);
        Assert.Null(p.Binding);
        Assert.Equal(PadChord.Recommended, s.Resolve(p.ExecutablePath).Binding);
        s.Profiles.Remove(p);
        Assert.True(s.Resolve(p.ExecutablePath).ShowCaptureFeedback);
        Assert.False(frozen.CopyToClipboard);
        Assert.False(frozen.ShowCaptureFeedback);
        Assert.Empty(frozen.Profiles);
    }

    [Fact]
    public async Task OverlappingSavesAndDragDuringSwitchKeepNewestDocumentAndOriginalScope()
    {
        var service = new SettingsService(Config);
        var s = await service.LoadAsync();
        var a = s.AddProfile(@"C:\one\game.exe");
        var b = s.AddProfile(@"C:\two\game.exe");
        var delayed = new List<Task>();
        for (var i = 0; i < 12; i++)
        {
            var target = i % 2 == 0 ? a : b;
            target.BlackBrightnessThreshold = (byte)(i + 1);
            delayed.Add(service.SaveAsync(s));
        }
        var pressed = s.Resolve(a.ExecutablePath);
        pressed.MonitorDeviceName = "second";
        pressed.VerticalPositionFraction = 0.75;
        s.SetPosition(a, pressed);
        b.AutoSnap = false;
        await service.SaveAsync(s);
        await Task.WhenAll(delayed);
        var result = await new SettingsService(Config).LoadAsync();
        Assert.Equal(11, result.Resolve(a.ExecutablePath).BlackBrightnessThreshold);
        Assert.Equal(12, result.Resolve(b.ExecutablePath).BlackBrightnessThreshold);
        Assert.False(result.Resolve(b.ExecutablePath).AutoSnap);
        Assert.Equal(0.75, result.Resolve(a.ExecutablePath).VerticalPositionFraction);
        Assert.Equal(0.5, result.Resolve(b.ExecutablePath).VerticalPositionFraction);
        Assert.Null(result.MonitorDeviceName);
        Assert.Empty(_temp.GetFiles("*.tmp"));
        Assert.False(File.Exists(Config + ".v1.bak"));
    }
}
