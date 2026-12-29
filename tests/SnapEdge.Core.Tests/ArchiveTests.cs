using System.Security.AccessControl;
using System.Security.Principal;
using SnapEdge.App.Services;
using Xunit;

namespace SnapEdge.Core.Tests;

public sealed class ArchiveTests : IDisposable
{
    private static readonly DateTimeOffset Pressed = new(2026, 12, 29, 20, 30, 45, 123, TimeSpan.FromHours(8));
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("SnapEdge-archive-");
    private string Root => Path.Combine(_temp.FullName, "album");
    private ArchivePlan Plan => new(Root, ArchiveLayout.GameDate, ArchivePlan.DefaultTemplate, "千恋＊万花", "げーむ");
    public void Dispose() => _temp.Delete(recursive: true);

    [Theory]
    [InlineData(ArchiveLayout.Flat, "")]
    [InlineData(ArchiveLayout.Date, "2026-12-29")]
    [InlineData(ArchiveLayout.Game, "千恋＊万花")]
    [InlineData(ArchiveLayout.GameDate, @"千恋＊万花\2026-12-29")]
    public void PreviewUsesLocalTriggerOffsetAndDoesNotCreateDirectories(ArchiveLayout layout, string folders)
    {
        var plan = Plan with { Layout = layout };
        var expected = Path.Combine(Root, folders, "SnapEdge_20261229_203045_123.png");
        Assert.Equal(expected, plan.Preview(Pressed));
        Assert.False(Directory.Exists(Root));
        Assert.Equal(expected, ArchiveWriter.Write(plan, Pressed, stream => stream.WriteByte(1)));
    }

    [Fact]
    public void SnapshotRetainsLocalDateAcrossMidnightAndChangesToNameRootAndTemplate()
    {
        var s = new AppSettings { SaveDirectory = Root };
        var p = s.AddProfile(@"C:\a\げーむ.exe", gameDate: true);
        p.DisplayName = "千恋＊万花";
        p.FileNameTemplate = "{game}_{exe}_{date}_{time}_{ms}.PNG";
        var frozen = s.ArchiveFor(p.ExecutablePath);
        var before = new DateTimeOffset(2026, 12, 29, 23, 59, 59, 999, TimeSpan.FromHours(8));
        var after = before.AddMilliseconds(2);
        p.DisplayName = "changed";
        p.SaveDirectory = Path.Combine(Root, "new");
        p.FileNameTemplate = "new";
        Assert.Contains(@"new\changed\2026-12-30\new.png", s.ArchiveFor(p.ExecutablePath).Preview(after));
        var saved = ArchiveWriter.Write(frozen, before, stream => stream.WriteByte(1));
        Assert.Equal(Path.Combine(Root, @"千恋＊万花\2026-12-29\千恋＊万花_げーむ_20261229_235959_999.png"), saved);
        s.Profiles.Remove(p);
        Assert.True(File.Exists(saved));
    }

    [Fact]
    public async Task SanitizedFolderCollisionsAreStableAfterDeletionAndRestart()
    {
        var s = new AppSettings { SaveDirectory = Root, Layout = ArchiveLayout.Game };
        var a = s.AddProfile(@"C:\one\game.exe");
        var b = s.AddProfile(@"C:\two\game.exe");
        a.DisplayName = "AB:CD.";
        b.DisplayName = "ab?cd";
        var service = new SettingsService(Path.Combine(_temp.FullName, "s.json"));
        await service.SaveAsync(s);
        var first = s.ArchiveFor(a.ExecutablePath).GameFolder;
        var second = s.ArchiveFor(b.ExecutablePath).GameFolder;
        Assert.Equal("AB_CD", first);
        Assert.StartsWith("ab_cd~", second);
        s.Profiles.Remove(a);
        await service.SaveAsync(s);
        var restored = await service.LoadAsync();
        Assert.Equal(second, restored.ArchiveFor(b.ExecutablePath).GameFolder);
        restored.Profiles[0].DisplayName = "新名称";
        Assert.Equal("新名称", restored.ArchiveFor(b.ExecutablePath).GameFolder);
        Assert.NotEqual(s.ArchiveFor(@"C:\other\game.exe").GameFolder, s.ArchiveFor(@"D:\other\game.exe").GameFolder);
        Assert.Equal(ArchivePlan.Unknown, s.ArchiveFor(null).GameFolder);
        Assert.Single(s.Profiles);
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("lpt².bin", "_lpt².bin")]
    [InlineData("COM8 .tmp", "_COM8 .tmp")]
    [InlineData("aux...", "_aux")]
    [InlineData(" . . ", "未识别窗口")]
    [InlineData("游\u0001戏 *", "游_戏 _")]
    [InlineData(@"D:\NUL", "D__NUL")]
    [InlineData("🎮{time}", "🎮{time}")]
    public void UnsafeGameNamesCannotCreateSubfoldersOrInjectTokens(string input, string expected)
    {
        var plan = new ArchivePlan(Root, ArchiveLayout.Game, "{game}", input, "game");
        Assert.Equal(Path.Combine(Root, expected, expected + ".png"), plan.Preview(Pressed));
    }

    [Fact]
    public void TruncationPreservesUnicodeAndLeavesSpaceForCollisionSuffix()
    {
        var game = string.Concat(Enumerable.Repeat("🎮", 200));
        var plan = new ArchivePlan(Root, ArchiveLayout.Game, "{game}{game}{game}", game, "game");
        var relative = Path.GetRelativePath(Root, plan.Preview(Pressed));
        Assert.DoesNotContain('\ufffd', relative);
        Assert.All(relative.Split(Path.DirectorySeparatorChar), segment => Assert.InRange(segment.Length, 1, 204));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" .png ")]
    [InlineData("..")]
    [InlineData(@"..\escape")]
    [InlineData("folder/file")]
    [InlineData(@"C:\game")]
    [InlineData("a:b")]
    [InlineData("{title}")]
    [InlineData("x{time")]
    [InlineData("{{date}}")]
    [InlineData("x\u0001y")]
    public void RejectsUnusableNamesBeforeAnyIo(string template)
    {
        var plan = Plan with { FileNameTemplate = template };
        Assert.Throws<ArgumentException>(() => ArchiveWriter.Write(plan, Pressed, _ => Assert.Fail()));
        Assert.False(Directory.Exists(Root));
    }

    [Fact]
    public async Task ConcurrentSameMillisecondSavesNeverReplaceExistingFiles()
    {
        var plan = Plan;
        var first = ArchiveWriter.Write(plan, Pressed, stream => stream.WriteByte(0));
        var paths = await Task.WhenAll(Enumerable.Range(1, 6).Select(i => Task.Run(() =>
            ArchiveWriter.Write(plan, Pressed, stream => stream.WriteByte((byte)i)))));
        Assert.Equal(6, paths.Distinct().Count());
        Assert.Contains(Path.ChangeExtension(first, null) + "_6.png", paths);
        Assert.Equal(0, File.ReadAllBytes(first).Single());
        for (var i = 0; i < paths.Length; i++)
            Assert.Equal(i + 1, File.ReadAllBytes(paths[i]).Single());
    }

    [Fact]
    public void MidWriteFailureOrCancellationCleansOnlyOurOwnTemporaryFile()
    {
        var first = ArchiveWriter.Write(Plan, Pressed, stream => stream.WriteByte(9));
        Assert.Throws<IOException>(() => ArchiveWriter.Write(Plan, Pressed, stream =>
        {
            stream.WriteByte(1);
            throw new IOException("disk full");
        }));
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => ArchiveWriter.Write(Plan, Pressed, stream =>
        {
            stream.WriteByte(2);
            cancel.Cancel();
        }, cancel.Token));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(first)!));
        Assert.Equal(9, File.ReadAllBytes(first).Single());
        Assert.NotEqual(first, ArchiveWriter.Write(Plan, Pressed, stream => stream.WriteByte(3)));
    }

    [Fact]
    public void NtfsDenyCreateDoesNotDamageOlderFilesAndIsRecoverable()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var plan = Plan with { Layout = ArchiveLayout.Flat };
        var first = ArchiveWriter.Write(plan, Pressed, stream => stream.WriteByte(42));
        var album = new DirectoryInfo(Root);
        using var user = WindowsIdentity.GetCurrent();
        var restricted = album.GetAccessControl();
        var deny = new FileSystemAccessRule(user.User!, FileSystemRights.CreateFiles, AccessControlType.Deny);
        restricted.AddAccessRule(deny);
        try
        {
            album.SetAccessControl(restricted);
            Assert.Throws<UnauthorizedAccessException>(() => ArchiveWriter.Write(plan, Pressed, _ => Assert.Fail()));
        }
        finally
        {
            restricted.RemoveAccessRuleSpecific(deny);
            album.SetAccessControl(restricted);
        }
        Assert.Single(album.GetFiles());
        Assert.Equal(42, File.ReadAllBytes(first).Single());
        Assert.NotEqual(first, ArchiveWriter.Write(plan, Pressed, stream => stream.WriteByte(7)));
    }

    [Fact]
    public void UnwritableDestinationDoesNotFallbackToAnotherPath()
    {
        File.WriteAllText(Root, "occupied");
        Assert.ThrowsAny<IOException>(() => ArchiveWriter.Write(Plan, Pressed, _ => Assert.Fail()));
        Assert.Equal("occupied", File.ReadAllText(Root));
        Assert.Single(_temp.GetFiles());
    }
}
