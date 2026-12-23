using PrintSync.Services;

namespace PrintSync.Tests;

public class HotkeyBindingTests
{
    [Theory]
    [InlineData("Ctrl+Shift+S", HotkeyBinding.ModControl | HotkeyBinding.ModShift, 0x53)]
    [InlineData("ctrl+alt+f12", HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x7B)]
    [InlineData("Win+PrintScreen", HotkeyBinding.ModWin, 0x2C)]
    [InlineData("Alt+1", HotkeyBinding.ModAlt, '1')]
    [InlineData("Ctrl+Shift+Space", HotkeyBinding.ModControl | HotkeyBinding.ModShift, 0x20)]
    public void TryParseAndRoundTrip(string text, uint expectedMods, int expectedVk)
    {
        Assert.True(HotkeyBinding.TryParse(text, out var b));
        Assert.Equal(expectedMods, b.Modifiers);
        Assert.Equal(expectedVk, b.VirtualKey);
        Assert.True(b.IsValid);
        Assert.Equal(b, HotkeyBinding.TryParse(b.ToString(), out var again) ? again : default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("S")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+UnknownKey")]
    [InlineData("Ctrl+A+B")]
    public void InvalidBindingsAreRejected(string text)
    {
        Assert.False(HotkeyBinding.TryParse(text, out _));
    }

    [Fact]
    public void NativeModifiersIncludeNoRepeat()
    {
        Assert.True(HotkeyBinding.TryParse("Ctrl+Shift+S", out var b));
        Assert.Equal((HotkeyBinding.ModControl | HotkeyBinding.ModShift | HotkeyBinding.ModNoRepeat), b.NativeModifiers);
    }

    [Fact]
    public void ConflictsWithRequiresSameModifiersAndKey()
    {
        Assert.True(HotkeyBinding.TryParse("Ctrl+Shift+S", out var a));
        Assert.True(HotkeyBinding.TryParse("ctrl+shift+s", out var b));
        Assert.True(HotkeyBinding.TryParse("Ctrl+Alt+S", out var c));
        Assert.True(a.ConflictsWith(b));
        Assert.False(a.ConflictsWith(c));
    }

    [Fact]
    public void ResolveFallsBackToDefaultsForDuplicates()
    {
        var settings = new HotkeySettings
        {
            Region = "Ctrl+Alt+S",
            Fullscreen = "Ctrl+Alt+S", // duplicate of Region
            Window = "invalid"
        };
        var (region, full, window) = settings.Resolve();
        Assert.Equal("Ctrl+Alt+S", region.ToString());
        Assert.Equal(HotkeySettings.DefaultFullscreen, full.ToString());
        Assert.Equal(HotkeySettings.DefaultWindow, window.ToString());
    }

    [Fact]
    public void NormalizeCanonicalizesAndDeduplicates()
    {
        var settings = new HotkeySettings
        {
            Region = "ctrl+alt+s",
            Fullscreen = "CTRL+ALT+S", // duplicate
            Window = "Win+F9"
        }.Normalize();
        Assert.Equal("Ctrl+Alt+S", settings.Region);
        Assert.Equal(HotkeySettings.DefaultFullscreen, settings.Fullscreen);
        Assert.Equal("Win+F9", settings.Window);
    }
}
