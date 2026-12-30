using Avalonia;
using Avalonia.Headless;
using Mumblr.App.Tests;
using Mumblr.App.Views;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Mumblr.App.Tests;

/// <summary>Boots a headless Avalonia app so the dispatcher the view model posts to actually runs.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Mumblr.App.App>()
            // The real text engine and the real fonts. The headless stand-in gives every letter the
            // same width, and a layout test over that measures a window nobody has.
            .UseSkia()
            .WithMumblrFonts()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
