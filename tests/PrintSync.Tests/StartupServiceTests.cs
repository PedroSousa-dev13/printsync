using PrintSync.Services;

namespace PrintSync.Tests;

public class StartupServiceTests
{
    private sealed class FakeBackend : IStartupBackend
    {
        public string? Command { get; set; }
        public string? Read() => Command;
        public bool Write(string? command) { Command = command; return true; }
    }

    [Fact]
    public void BuildCommand_QuotesPathAndStartsMinimized()
    {
        var service = new StartupService(new FakeBackend(), @"C:\Program Files\PrintSync\PrintSync.exe");
        Assert.Equal("\"C:\\Program Files\\PrintSync\\PrintSync.exe\" --minimized", service.BuildCommand());
    }

    [Fact]
    public void SetEnabled_WritesAndRemovesEntry()
    {
        var backend = new FakeBackend();
        var service = new StartupService(backend, @"C:\Apps\PrintSync.exe");

        Assert.True(service.SetEnabled(true));
        Assert.Equal(service.BuildCommand(), backend.Command);
        Assert.True(service.IsEnabled(service.BuildCommand()));

        Assert.True(service.SetEnabled(false));
        Assert.Null(backend.Command);
        Assert.False(service.IsEnabled());
    }

    [Fact]
    public void IsEnabled_DetectsForeignEntryOnlyWhenNoExpectedCommand()
    {
        var backend = new FakeBackend { Command = "\"C:\\Other\\PrintSync.exe\"" };
        var service = new StartupService(backend);
        Assert.True(service.IsEnabled());
        Assert.False(service.IsEnabled("\"C:\\Apps\\PrintSync.exe\" --minimized"));
    }

    [Fact]
    public void SetEnabled_EmptyExecutablePathFails()
    {
        var service = new StartupService(new FakeBackend(), "");
        Assert.False(service.SetEnabled(true));
    }
}
