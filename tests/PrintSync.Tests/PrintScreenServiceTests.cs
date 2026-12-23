using PrintSync.Services;

namespace PrintSync.Tests;

public class PrintScreenServiceTests
{
    private sealed class FakeBackend : IPrintScreenBackend
    {
        public PrintScreenRegistrySnapshot State { get; set; } = new(true, 1);
        public int NotifyCount { get; private set; }
        public bool WriteResult { get; set; } = true;
        public bool RestoreResult { get; set; } = true;

        public PrintScreenRegistrySnapshot Read() => State;

        public bool Write(int value)
        {
            if (!WriteResult) return false;
            State = new PrintScreenRegistrySnapshot(true, value);
            return true;
        }

        public bool Restore(PrintScreenRegistrySnapshot snapshot)
        {
            if (!RestoreResult) return false;
            State = snapshot;
            return true;
        }

        public void NotifySystem() => NotifyCount++;
    }

    [Fact]
    public void Enable_DisablesWindowsSettingAndRemembersOriginal()
    {
        var backend = new FakeBackend { State = new(true, 1) };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();

        bool ok = service.Enable(settings);

        Assert.True(ok);
        Assert.Equal(new PrintScreenRegistrySnapshot(true, 0), backend.State);
        Assert.True(settings.PrintScreenBackupPending);
        Assert.True(settings.PrintScreenOriginalExists);
        Assert.Equal(1, settings.PrintScreenOriginalValue);
        Assert.Equal(1, backend.NotifyCount);
    }

    [Fact]
    public void Disable_RestoresPreviousValue()
    {
        var backend = new FakeBackend { State = new(true, 1) };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();
        service.Enable(settings);

        bool ok = service.Disable(settings);

        Assert.True(ok);
        Assert.Equal(new PrintScreenRegistrySnapshot(true, 1), backend.State);
        Assert.False(settings.PrintScreenBackupPending);
        Assert.False(settings.PrintScreenOriginalExists);
        Assert.Equal(2, backend.NotifyCount);
    }

    [Fact]
    public void Disable_RestoresAbsentValueWhenItDidNotExist()
    {
        var backend = new FakeBackend { State = new(false, 0) };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();
        service.Enable(settings);

        Assert.False(settings.PrintScreenOriginalExists);
        bool ok = service.Disable(settings);

        Assert.True(ok);
        Assert.Equal(new PrintScreenRegistrySnapshot(false, 0), backend.State);
        Assert.False(settings.PrintScreenBackupPending);
    }

    [Fact]
    public void Enable_TwiceDoesNotOverwriteOriginalBackup()
    {
        var backend = new FakeBackend { State = new(true, 1) };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();

        service.Enable(settings);
        service.Enable(settings);

        Assert.True(settings.PrintScreenOriginalExists);
        Assert.Equal(1, settings.PrintScreenOriginalValue);
        service.Disable(settings);
        Assert.Equal(new PrintScreenRegistrySnapshot(true, 1), backend.State);
    }

    [Fact]
    public void Enable_FailsWithoutChangingBackupWhenWriteFails()
    {
        var backend = new FakeBackend { State = new(true, 1), WriteResult = false };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();

        bool ok = service.Enable(settings);

        Assert.False(ok);
        Assert.True(settings.PrintScreenBackupPending);
        Assert.Equal(new PrintScreenRegistrySnapshot(true, 1), backend.State);
        Assert.Equal(0, backend.NotifyCount);
    }

    [Fact]
    public void Disable_KeepsBackupPendingWhenRestoreFails()
    {
        var backend = new FakeBackend { State = new(true, 1) };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();
        service.Enable(settings);
        backend.RestoreResult = false;

        bool ok = service.Disable(settings);

        Assert.False(ok);
        Assert.True(settings.PrintScreenBackupPending);
        Assert.True(settings.PrintScreenOriginalExists);
        Assert.Equal(1, settings.PrintScreenOriginalValue);
    }

    [Fact]
    public void Disable_WithoutPendingBackupDoesNothing()
    {
        var backend = new FakeBackend { State = new(true, 1) };
        var service = new PrintScreenService(backend);
        var settings = new AppSettings();

        bool ok = service.Disable(settings);

        Assert.True(ok);
        Assert.Equal(new PrintScreenRegistrySnapshot(true, 1), backend.State);
        Assert.Equal(0, backend.NotifyCount);
    }

    [Fact]
    public void NormalizePrintScreenAction_DefaultsToRegion()
    {
        Assert.Equal(AppSettings.PrintScreenRegion, AppSettings.NormalizePrintScreenAction(null));
        Assert.Equal(AppSettings.PrintScreenRegion, AppSettings.NormalizePrintScreenAction("nonsense"));
        Assert.Equal(AppSettings.PrintScreenFullscreen, AppSettings.NormalizePrintScreenAction("fullscreen"));
        Assert.Equal(AppSettings.PrintScreenWindow, AppSettings.NormalizePrintScreenAction("window"));
        Assert.Equal("region", new AppSettings().PrintScreenAction);
        Assert.False(new AppSettings().UsePrintScreenKey);
    }
}
