using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.ViewModels;

namespace Mumblr.App.Views;

/// <summary>
/// The settings, over the window and not in it: that one is as narrow as somebody wants it, and need not grow
/// for this.
/// </summary>
public partial class SettingsWindow : Window
{
    private const int WordsTab = 0, HotkeysTab = 3;

    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);

        // There is no button for it, so this is when what was typed counts.
        AddHandler(LostFocusEvent, (_, _) => Save(), RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => Save();
        Closing += OnClosing;
        Closed += (_, _) => ViewModel?.Dispose();

        LetTheListChoose(this.FindControl<ComboBox>("AddLanguage")!);
    }

    /// <summary>
    /// Every choice in this box adds a language, so only one that was meant counts: a click on an entry, or Enter.
    /// A letter, the wheel or an arrow chooses too, on the closed box and in the open list.
    /// </summary>
    private void LetTheListChoose(ComboBox box)
    {
        var isMeant = false;
        box.DropDownOpened += (_, _) => isMeant = false;
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (box.IsDropDownOpen)
            {
                isMeant = e.Key is Key.Enter or Key.Space;
            }
            else if (e.Key is Key.Down or Key.Up)
            {
                box.IsDropDownOpen = true;
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        box.AddHandler(PointerReleasedEvent, (_, e) =>
            isMeant = box.IsDropDownOpen && (e.Source as Visual)?.FindAncestorOfType<ComboBoxItem>(includeSelf: true) is not null, RoutingStrategies.Tunnel);
        box.SelectionChanged += (_, _) =>
        {
            if (!box.IsDropDownOpen && box.SelectedItem is not null)
                Dispatcher.UIThread.Post(() => box.SelectedItem = null);
        };
        box.DropDownClosed += (_, _) =>
        {
            var code = isMeant ? box.SelectedItem as string : null;

            // Not from inside the box's own change: the list it chooses from is about to be another one.
            Dispatcher.UIThread.Post(() =>
            {
                box.SelectedItem = null;
                if (code is not null)
                    ViewModel?.AddLanguageCommand.Execute(code);
            });
        };
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    private void Save() => ViewModel?.Save();

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        var tabs = this.FindControl<TabControl>("Tabs")!;
        var seen = ProblemTab is { } tab && tab == tabs.SelectedIndex;
        Save();

        // What cannot be used is not saved, and closing would hide that. Once it has been seen, it closes.
        if (seen || ProblemTab is not { } problem || e.CloseReason != WindowCloseReason.WindowClosing)
            return;

        e.Cancel = true;
        tabs.SelectedIndex = problem;
    }

    private int? ProblemTab =>
        ViewModel is { HasKeyProblem: true } ? HotkeysTab
        : ViewModel is { ReplacementsNotice.Length: > 0 } ? WordsTab
        : null;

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
