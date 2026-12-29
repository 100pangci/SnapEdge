using SnapEdge.Core;
using Xunit;

namespace SnapEdge.Core.Tests;

public sealed class WindowSelectionTests
{
    private static readonly WindowTarget A = new(101, 24, 9, @"C:\games\game.exe", "A", 1234, 1);
    private static readonly WindowTarget B = A with { Handle = 102, Title = "B", Generation = 2 };

    [Fact]
    public void SameProcessWindowsSharePathButLockFollowsOnlySelectedWindow()
    {
        var selection = new WindowSelection(_ => WindowAvailability.Available);
        selection.Sample(A);
        Assert.True(selection.TryLock(A));
        selection.Sample(B);
        Assert.Equal(B, selection.Recent);
        Assert.Equal(A, selection.Resolve(false));
        Assert.Equal(A, selection.Resolve(true));
        Assert.False(A.SameInstance(B));

        var nextChapter = A with { Title = "第二章" };
        selection.Sample(nextChapter);
        Assert.True(nextChapter.SameInstance(A));
        Assert.Equal(nextChapter, selection.Resolve(true));
        Assert.True(selection.TryLock(B));
        Assert.Equal(B, selection.Resolve(false));
        selection.Unlock();
        Assert.Equal(nextChapter, selection.Resolve(false));
    }

    [Fact]
    public void HiddenOrMinimizedLockCanRecoverButNeverFallsBack()
    {
        var visibility = WindowAvailability.Available;
        var selection = new WindowSelection(t => t.SameInstance(A) ? visibility : WindowAvailability.Available);
        Assert.True(selection.TryLock(A));
        visibility = WindowAvailability.Temporary;
        selection.Sample(B);
        Assert.Equal(WindowAvailability.Temporary, selection.LockState);
        Assert.Null(selection.Resolve(true));
        Assert.Null(selection.Resolve(false));
        visibility = WindowAvailability.Available;
        selection.Sample(B);
        Assert.Equal(A, selection.Resolve(true));
    }

    [Fact]
    public void DestroyedLockRemainsInvalidEvenIfAnIdenticalSnapshotReappears()
    {
        var original = WindowAvailability.Available;
        var selection = new WindowSelection(t => t.SameInstance(A) ? original : WindowAvailability.Available);
        Assert.True(selection.TryLock(A));
        original = WindowAvailability.Invalid;
        selection.Sample(B);
        Assert.Null(selection.Resolve(true));
        Assert.False(selection.TryLock(A));
        original = WindowAvailability.Available;
        selection.Sample(A);
        Assert.Null(selection.Resolve(true));
        Assert.True(selection.TryLock(B));
        Assert.Equal(B, selection.Resolve(false));
    }

    [Fact]
    public void NewProcessOrHandleGenerationCannotReplaceLockedWindow()
    {
        WindowTarget[] replacements =
        [
            A with { Generation = 3 },
            A with { ProcessId = 25 },
            A with { ThreadId = 10 },
            A with { Created = 1235 },
            A with { Created = null },
            A with { Handle = 103 },
        ];
        foreach (var replacement in replacements)
        {
            var live = A;
            var selection = new WindowSelection(t => t.SameInstance(live)
                ? WindowAvailability.Available : WindowAvailability.Invalid);
            Assert.True(selection.TryLock(A));
            live = replacement;
            selection.Sample(live);
            Assert.Equal(WindowAvailability.Invalid, selection.LockState);
            Assert.Null(selection.Resolve(true));
            Assert.Null(selection.Resolve(false));
            selection.Unlock();
            Assert.Equal(replacement, selection.Resolve(true));
        }
    }

    [Fact]
    public void RecentWindowIsValidatedAndUsedOnlyForPermittedInput()
    {
        var state = WindowAvailability.Available;
        var selection = new WindowSelection(_ => state);
        var inaccessible = A with { ExecutablePath = null, Created = null };
        selection.Sample(inaccessible);
        selection.Sample(null);
        Assert.Null(selection.Resolve(false));
        Assert.Equal(inaccessible, selection.Resolve(true));
        state = WindowAvailability.Temporary;
        selection.Sample(null);
        Assert.Null(selection.Resolve(true));
        state = WindowAvailability.Invalid;
        selection.Sample(null);
        Assert.Null(selection.Recent);
        Assert.False(selection.TryLock(inaccessible));
    }

    [Fact]
    public void PadScopeRejectsOtherWindowsStaleVersionsAndUnconfiguredGames()
    {
        var settings = new AppSettings();
        Assert.Null(WindowSelection.GamepadScope(A, null, settings, 1));
        Assert.NotNull(WindowSelection.GamepadScope(A, A, settings, 1));
        Assert.Null(WindowSelection.GamepadScope(B, A, settings, 1));
        settings.AddProfile(A.ExecutablePath!);
        var scope = WindowSelection.GamepadScope(A, null, settings, 1);
        Assert.NotNull(scope);
        Assert.Equal(scope, WindowSelection.GamepadScope(A with { Title = "next" }, null, settings, 1));
        Assert.NotEqual(scope, WindowSelection.GamepadScope(B, null, settings, 1));
        Assert.NotEqual(scope, WindowSelection.GamepadScope(A, null, settings, 2));
        Assert.NotEqual(scope, WindowSelection.GamepadScope(A, A, settings, 1));
        var other = A with { ExecutablePath = @"D:\other\game.exe" };
        Assert.Null(WindowSelection.GamepadScope(other, null, settings, 1));
        settings.AllowAnyForeground = true;
        Assert.NotNull(WindowSelection.GamepadScope(other, null, settings, 1));
        Assert.Null(WindowSelection.GamepadScope(null, A, settings, 1));
    }

    [Fact]
    public void ClientGeometryUsesPhysicalFrameOriginEvenOnNegativeMonitor()
    {
        var client = new CropRectangle(-1915, 60, 1280, 720);
        var extended = new CropRectangle(-1916, 30, 1282, 751);
        var window = new CropRectangle(-1923, 30, 1296, 758);
        Assert.Equal(new CropRectangle(1, 30, 1280, 720),
            WindowGeometry.MapClient(1282, 751, client, extended, window));
        Assert.Equal(new CropRectangle(8, 30, 1280, 720),
            WindowGeometry.MapClient(1296, 758, client, extended, window));
        Assert.Equal(CropRectangle.Full(1280, 720),
            WindowGeometry.MapClient(1280, 720, client, null, null));
    }

    [Fact]
    public void RejectsOutOfFrameCropAndResizedWindowEvenWithSameAspectRatio()
    {
        var bounds = new CropRectangle(5, 10, 1920, 1080);
        Assert.Throws<InvalidOperationException>(() => WindowGeometry.MapClient(
            1920, 1080, new(4, 20, 1900, 1000), bounds, null));
        Assert.Throws<InvalidOperationException>(() => WindowGeometry.MapClient(
            1280, 720, new(8, 20, 1900, 1000), bounds, null));
    }
}
