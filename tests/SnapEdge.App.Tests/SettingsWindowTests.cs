using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using SnapEdge.App.Services;
using SnapEdge.App.Windows;
using SnapEdge.Core;

namespace SnapEdge.App.Tests;

public sealed class SettingsWindowTests
{
    private static readonly WindowTarget A = new(1, 11, 111, @"C:\one\game.exe", "红色 A");
    private static readonly WindowTarget B = new(2, 22, 222, @"C:\two\game.exe", "蓝色 B");
    private static readonly DateTimeOffset Pressed = new(2026, 12, 29, 20, 30, 45, 123, TimeSpan.FromHours(8));
    private const string Valid = "CG_{time}_{ms}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReusedEditorCreatesOnlyTheRefreshedGame(bool lockB) => Sta.Run(() =>
    {
        using var session = new Session();
        var editor = session.Editor;
        editor.TemplateBox.Text = Valid;
        if (lockB)
        {
            editor.LockList.Items.Add(B);
            editor.LockList.SelectedItem = B;
            Click(editor.LockSelected);
        }
        else
        {
            session.Foreground = B;
            session.Windows.Refresh();
            session.Foreground = null; // The settings window has focus again.
            session.Windows.Refresh();
        }

        Assert.Contains(B.ExecutablePath!, editor.CandidateLabel.Text);
        Assert.Contains("未匹配", editor.ActiveLabel.Text);
        Assert.Equal(A.ExecutablePath, editor.BoundPath.Text);
        Assert.Equal(Valid, editor.TemplateBox.Text);
        Assert.Null(session.Settings.Profiles.Single().FileNameTemplate);
        Click(editor.CreateCurrent);
        Assert.DoesNotContain("未匹配", editor.ActiveLabel.Text);
        Assert.Equal(B.ExecutablePath, editor.BoundPath.Text);
        Click(editor.CreateCurrent);
        Assert.Collection(session.SaveAndReload().Profiles,
            a => { Assert.Equal(A.ExecutablePath, a.ExecutablePath); Assert.Equal(Valid, a.FileNameTemplate); },
            b => { Assert.Equal(B.ExecutablePath, b.ExecutablePath); Assert.Null(b.FileNameTemplate); });
    });

    [Fact]
    public void FailedLockBlocksCreationUntilRestoreOrReselection() => Sta.Run(() =>
    {
        using var session = new Session();
        var editor = session.Editor;
        session.Foreground = B;
        Click(editor.LockCurrent);
        session.Foreground = A;
        session.BState = WindowAvailability.Temporary;
        session.Windows.Refresh();
        Assert.False(editor.CreateCurrent.IsEnabled);
        Assert.Contains("恢复", editor.CandidateLabel.Text);
        session.BState = WindowAvailability.Available;
        session.Windows.Refresh();
        Assert.True(editor.CreateCurrent.IsEnabled);
        Assert.Contains(B.ExecutablePath!, editor.CandidateLabel.Text);
        session.BState = WindowAvailability.Invalid;
        session.Windows.Refresh();
        session.BState = WindowAvailability.Available;
        session.Foreground = B with { Generation = 1 };
        session.Windows.Refresh();
        Assert.False(editor.CreateCurrent.IsEnabled);
        Assert.Contains("解锁", editor.CandidateLabel.Text);
        Assert.Single(session.Settings.Profiles);

        editor.LockList.Items.Add(A);
        editor.LockList.SelectedItem = A;
        Click(editor.LockSelected);
        Assert.Contains(A.ExecutablePath!, editor.CandidateLabel.Text);
        Click(editor.Unlock);
        Assert.Contains(B.ExecutablePath!, editor.CandidateLabel.Text);
        Assert.Equal(A.ExecutablePath, editor.BoundPath.Text);
    });

    [Fact]
    public void RecentGameIsRevalidatedWhileSettingsHasFocus() => Sta.Run(() =>
    {
        using var session = new Session();
        var editor = session.Editor;
        session.Foreground = B;
        session.Windows.Refresh();
        session.Foreground = null;
        session.BState = WindowAvailability.Temporary;
        session.Windows.Refresh();
        Assert.False(editor.CreateCurrent.IsEnabled);
        session.BState = WindowAvailability.Available;
        session.Windows.Refresh();
        Assert.True(editor.CreateCurrent.IsEnabled);
        Assert.Contains(B.ExecutablePath!, editor.CandidateLabel.Text);
        session.BState = WindowAvailability.Invalid;
        Click(editor.CreateCurrent);
        Assert.False(editor.CreateCurrent.IsEnabled);
        Assert.Equal(A.ExecutablePath, Assert.Single(session.SaveAndReload().Profiles).ExecutablePath);
    });

    [Fact]
    public void CreateRechecksIdentityAndKeepsManualSelectionIndependent() => Sta.Run(() =>
    {
        using var session = new Session(addProfile: false);
        var editor = session.Editor;
        editor.LayoutBox.SelectedIndex = (int)ArchiveLayout.Game;
        Assert.Contains(session.Settings.ArchiveFor(A.ExecutablePath).GameFolder!, editor.PreviewPath.Text);
        session.Foreground = B; // Click before the next timer sample.
        Click(editor.CreateCurrent);
        Assert.Empty(session.Settings.Profiles);
        Assert.Contains(B.ExecutablePath!, editor.CandidateLabel.Text);
        Assert.Contains(session.Settings.ArchiveFor(B.ExecutablePath).GameFolder!, editor.PreviewPath.Text);
        Click(editor.CreateCurrent);
        session.Foreground = B with { ExecutablePath = @"\\?\C:\TWO\GAME.EXE" };
        session.Windows.Refresh();
        Click(editor.CreateCurrent);
        Assert.Single(session.Settings.Profiles);
        session.Foreground = B with { ExecutablePath = null };
        session.Windows.Refresh();
        Assert.False(editor.CreateCurrent.IsEnabled);
        Assert.Contains("浏览 EXE", editor.CandidateLabel.Text);
        editor.GameList.Items.Add(A);
        editor.GameList.SelectedItem = A;
        Click(editor.CreateSelected);
        Assert.Equal(A.ExecutablePath, editor.BoundPath.Text);
        Assert.Equal([B.ExecutablePath, A.ExecutablePath], session.SaveAndReload().Profiles.Select(p => p.ExecutablePath));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TemplatePrefixesNeverReachSettingsOrPng(bool game, bool explicitValue) => Sta.Run(() =>
    {
        using var session = new Session(game, explicitValue);
        var editor = session.Editor;
        editor.CopyToClipboardCheckBox.IsChecked = true; // A delayed settings save is pending.
        editor.TemplateBox.SelectAll();
        editor.TemplateBox.SelectedText = "";
        foreach (var character in "CG_{bad}")
        {
            editor.TemplateBox.AppendText(character.ToString());
            Assert.Equal(ArchivePlan.DefaultTemplate, session.Settings.Resolve(A.ExecutablePath).FileNameTemplate);
            if (editor.TemplateBox.Text == "CG_")
            {
                // Deliver the 300 ms save here, while the draft is a valid prefix.
                var intermediate = session.SaveAndReload();
                Assert.Equal(ArchivePlan.DefaultTemplate, intermediate.Resolve(A.ExecutablePath).FileNameTemplate);
                Assert.True(intermediate.Resolve(A.ExecutablePath).CopyToClipboard);
                Assert.Equal("SnapEdge_20261229_203045_122.png", session.CaptureDuringEdit());
            }
        }

        Assert.Contains("{bad}", editor.PreviewPath.Text);
        Assert.Equal(1, session.Changes);
        editor.AutoPeekCheckBox.IsChecked = false;
        if (game)
            editor.Scope.SelectedIndex = 0;
        editor.Close();
        var saved = session.SaveAndReload();
        Assert.False(saved.Resolve(A.ExecutablePath).AutoPeek);
        Assert.Equal(ArchivePlan.DefaultTemplate, saved.FileNameTemplate);
        if (game)
            Assert.Equal(explicitValue ? ArchivePlan.DefaultTemplate : null, saved.Profiles.Single().FileNameTemplate);
        using var json = JsonDocument.Parse(File.ReadAllBytes(session.Store.ConfigPath));
        Assert.Equal(ArchivePlan.DefaultTemplate, json.RootElement.GetProperty("FileNameTemplate").GetString());
        if (game)
            Assert.Equal(explicitValue, json.RootElement.GetProperty("Profiles")[0].TryGetProperty("FileNameTemplate", out _));
        Assert.Equal("SnapEdge_20261229_203045_123.png", SavePng(saved));
    });

    [Theory]
    [InlineData("Enter")]
    [InlineData("Blur")]
    [InlineData("Switch")]
    [InlineData("Close")]
    public void ValidTemplateCommitsOnlyAtTheEditingBoundary(string boundary) => Sta.Run(() =>
    {
        using var session = new Session();
        var editor = session.Editor;
        editor.TemplateBox.Text = Valid;
        Assert.Null(session.Settings.Profiles.Single().FileNameTemplate);
        switch (boundary)
        {
            case "Enter": Press(editor.TemplateBox, Key.Enter); break;
            case "Blur": Blur(editor.TemplateBox); break;
            case "Switch": editor.Scope.SelectedIndex = 0; break;
            case "Close": editor.Close(); break;
        }
        Assert.Equal(1, session.Changes);
        var saved = session.SaveAndReload();
        Assert.Equal(ArchivePlan.DefaultTemplate, saved.FileNameTemplate);
        Assert.Equal(Valid, saved.Profiles.Single().FileNameTemplate);
        Assert.Equal("CG_203045_123.png", SavePng(saved));
    });

    [Fact]
    public void CancelInvalidPasteAndLateBlurPreserveInheritance() => Sta.Run(() =>
    {
        using var session = new Session();
        var editor = session.Editor;
        var box = editor.TemplateBox;
        Blur(box);
        box.Text = Valid;
        Press(box, Key.Escape);
        Assert.Equal(ArchivePlan.DefaultTemplate, box.Text);
        box.Text = "CG_{bad}";
        Press(box, Key.Enter);
        Assert.Contains("{bad}", editor.PreviewPath.Text);
        Blur(box);
        Assert.Equal(ArchivePlan.DefaultTemplate, box.Text);
        Assert.Equal(0, session.Changes);
        Assert.Null(session.Settings.Profiles.Single().FileNameTemplate);
        box.Text = Valid;
        Click(editor.TemplateDefault);
        Blur(box);
        Assert.Equal(ArchivePlan.DefaultTemplate, session.Settings.Profiles.Single().FileNameTemplate);
        box.Text = Valid;
        Click(editor.ResetOutput);
        Blur(box);
        Assert.Null(session.SaveAndReload().Profiles.Single().FileNameTemplate);
    });

    private static string SavePng(AppSettings settings)
    {
        var request = CaptureRequest.Freeze(1, CaptureInput.Mouse, Pressed, A, 0, settings);
        var path = new ScreenshotStorage().SavePngAsync(request.Archive, Pressed, [0, 0, 255, 255], 1, 1).GetAwaiter().GetResult();
        Assert.True(File.Exists(path));
        return Path.GetFileName(path);
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Blur(TextBox box) => box.RaiseEvent(
        new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });

    private static void Press(TextBox box, Key key)
    {
        using var source = new HwndSource(new HwndSourceParameters("Keys") { WindowStyle = 0 });
        box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private sealed class Session : IDisposable, IWindowCaptureSource
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("SnapEdge-editor-");
        private readonly GamepadService _pad = new(null);
        private readonly CaptureSession _session;
        private readonly CapturePipeline _pipeline;
        private readonly List<CaptureNotice> _notices = [];
        public WindowTarget? Foreground = A;
        public WindowAvailability BState;
        public int Changes;
        public readonly AppSettings Settings;
        public readonly SettingsService Store;
        public readonly SettingsWindow Editor;
        public readonly WindowTracker Windows;

        public Session(bool addProfile = true, bool explicitValue = false)
        {
            Settings = new() { SaveDirectory = _directory.FullName };
            Store = new(Path.Combine(_directory.FullName, "settings.json"));
            if (addProfile)
                Settings.AddProfile(A.ExecutablePath!).FileNameTemplate = explicitValue ? ArchivePlan.DefaultTemplate : null;
            Windows = new(() => (Foreground, Foreground == null), w => w.SameInstance(B) ? BState : WindowAvailability.Available);
            Editor = new(Settings, Windows, _pad, Windows.Refresh(), SettingsChanged, null);
            var storage = new ScreenshotStorage();
            _pipeline = new(this, (request, frame) => storage.SavePngAsync(request.Archive, request.TriggeredAt,
                frame.BgraPixels, frame.Width, frame.Height), _ => Task.CompletedTask, _notices.Add);
            _session = new(Settings, Windows, _pad, _pipeline, _notices.Add, () => Editor.IsActive,
                (snapshot, _, profile) => Editor.ShowActive(snapshot, profile));
        }

        private void SettingsChanged()
        {
            Changes++;
            _session.SettingsChanged();
        }

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, bool cropClient, Action<int, int> reserve,
            CancellationToken cancellationToken)
        {
            reserve(1, 1);
            return Task.FromResult(new CapturedFrame(1, 1, [0, 0, 255, 255], CropRectangle.Full(1, 1)));
        }

        public string CaptureDuringEdit()
        {
            var candidate = _session.BeginCapture(CaptureInput.Mouse, Pressed.AddMilliseconds(-1), Windows.Observe());
            candidate.Confirm();
            candidate.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.Equal(CaptureOutcome.Saved, Assert.Single(_notices).Outcome);
            return Assert.Single(_directory.GetFiles("*.png")).Name;
        }

        public AppSettings SaveAndReload()
        {
            Store.SaveAsync(Settings).GetAwaiter().GetResult();
            return Store.LoadAsync().GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            _session.StopInput();
            Editor.Close();
            Windows.Dispose();
            _pad.ShutdownAsync().GetAwaiter().GetResult();
            _pipeline.StopAsync().GetAwaiter().GetResult();
            _directory.Delete(recursive: true);
        }
    }
}
