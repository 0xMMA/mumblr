using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Mumblr.App.Views;

/// <summary>
/// The two typefaces, shipped with the app so that the window measures the same everywhere. iA
/// Writer Quattro for the text - drawn for drafts, with a typewriter's rhythm and a book face's
/// widths - and IBM Plex Sans, which it descends from, for everything around it.
/// </summary>
public static class AppFonts
{
    /// <summary>The bold cut of the text face, for headings and emphasis.</summary>
    public static FontFamily Strong { get; } = new("fonts:mumblr-strong#iA Writer Quattro S");

    /// <summary>
    /// The bold cut of Quattro sits in a collection of its own because the file declares weight 400,
    /// the same as the regular one. In one collection the two are the same font, and whichever was
    /// read last wins - which set every dictation in bold. The licence reserves the name, so the
    /// file cannot simply be corrected.
    /// </summary>
    public static AppBuilder WithMumblrFonts(this AppBuilder builder) =>
        builder.ConfigureFonts(fonts =>
        {
            fonts.AddFontCollection(Embedded("fonts:mumblr", "avares://mumblr/Assets/Fonts/Regular"));
            fonts.AddFontCollection(Embedded("fonts:mumblr-strong", "avares://mumblr/Assets/Fonts/Strong"));
        });

    private static EmbeddedFontCollection Embedded(string key, string folder) =>
        new(new Uri(key, UriKind.Absolute), new Uri(folder, UriKind.Absolute));
}
