using Mumblr.Core.Hotkeys;

namespace Mumblr.Core.Tests;

public sealed class HotkeyDefinitionTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Space", "Ctrl+Alt+Space")]
    [InlineData("space + alt + ctrl", "Ctrl+Alt+Space")]
    [InlineData("Win+f9+Shift", "Shift+Win+F9")]
    public void What_is_written_back_means_the_same(string typed, string written)
    {
        HotkeyDefinition.TryParse(typed, out var hotkey).ShouldBeTrue();

        hotkey.Text.ShouldBe(written);
        HotkeyDefinition.Parse(written).ShouldBe(hotkey);
    }

    [Theory]
    [InlineData("Ctrl+Alt")]
    [InlineData("Strg+Alt+R")]
    [InlineData("Ctrl+A+B")]
    [InlineData("")]
    public void What_is_no_hotkey_is_refused(string typed) => HotkeyDefinition.TryParse(typed, out _).ShouldBeFalse();
}
