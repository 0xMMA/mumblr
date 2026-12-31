using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Mumblr.App.ViewModels;

namespace Mumblr.App.Views;

/// <summary>
/// The settings, over the window and not in it: that one is as narrow as somebody wants it, and need not grow
/// for this.
/// </summary>
public partial class SettingsWindow : Window
{
    private const int HotkeysTab = 3;

    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);

        // There is no button for it, so this is when what was typed counts.
        AddHandler(LostFocusEvent, (_, _) => Save(), RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => Save();
        Closing += OnClosing;
        Closed += (_, _) => ViewModel?.Dispose();

        var languages = this.FindControl<ComboBox>("AddLanguage")!;
        languages.AddHandler(KeyDownEvent, OpenInsteadOfChoosing, RoutingStrategies.Tunnel);
        languages.SelectionChanged += (_, _) =>
        {
            // A letter or the wheel on the closed box. Every one of them would add a language.
            if (!languages.IsDropDownOpen && languages.SelectedItem is not null)
                Dispatcher.UIThread.Post(() => languages.SelectedItem = null);
        };
        languages.DropDownClosed += (_, _) =>
        {
            if (languages.SelectedItem is not string code)
                return;

            // Not from inside the box's own change: the list it chooses from is about to be another one.
            Dispatcher.UIThread.Post(() =>
            {
                languages.SelectedItem = null;
                ViewModel?.AddLanguageCommand.Execute(code);
            });
        };
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    private void Save() => ViewModel?.Save();

    private static void OpenInsteadOfChoosing(object? sender, KeyEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } box || e.Key is not (Key.Down or Key.Up))
            return;

        box.IsDropDownOpen = true;
        e.Handled = true;
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        var hasBeenSaid = ViewModel is { HasKeyProblem: true };
        Save();

        // A hotkey that cannot be used is not saved, and closing would hide that. Once it has been seen, it closes.
        if (hasBeenSaid || ViewModel is not { HasKeyProblem: true } || e.CloseReason != WindowCloseReason.WindowClosing)
            return;

        e.Cancel = true;
        this.FindControl<TabControl>("Tabs")!.SelectedIndex = HotkeysTab;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled)
            return;

        // In a field of one line, the way everybody says that it is done.
        if (e.Key == Key.Enter)
            Save();

        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        Close();
    }
}
