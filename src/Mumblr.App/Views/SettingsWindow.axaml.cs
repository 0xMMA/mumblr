using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Mumblr.App.ViewModels;

namespace Mumblr.App.Views;

/// <summary>
/// The settings, over the window and not in it: that one is as narrow as somebody wants it, and need not grow
/// for this.
/// </summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);

        // There is no button for it, so this is when what was typed counts.
        AddHandler(LostFocusEvent, (_, _) => Save(), RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => Save();
        Closing += (_, _) => Save();
        Closed += (_, _) => (DataContext as SettingsViewModel)?.Dispose();
    }

    private void Save() => (DataContext as SettingsViewModel)?.Save();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || e.Key != Key.Escape)
            return;

        e.Handled = true;
        Close();
    }
}
