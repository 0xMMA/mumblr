using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Mumblr.App.ViewModels;

namespace Mumblr.App.Views;

/// <summary>The recordings in the folder, over the window like the settings and for the same reason.</summary>
public partial class RecordingsWindow : Window
{
    public RecordingsWindow()
    {
        AvaloniaXamlLoader.Load(this);

        // Another window may have recorded something, or somebody has been in the folder.
        Activated += (_, _) => _ = ViewModel?.RefreshAsync();
        Closed += (_, _) => Look(false);

        // Written down as it comes: a button that is pressed is switched off while it works, and has lost the focus
        // before anybody can ask how it got there.
        AddHandler(GotFocusEvent, (_, e) => isByKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
    }

    private RecordingsViewModel? ViewModel => DataContext as RecordingsViewModel;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Look(true);
    }

    private void Look(bool isOnShow)
    {
        if (ViewModel is not { } viewModel)
            return;

        viewModel.IsOnShow = isOnShow;
        viewModel.PropertyChanged -= OnViewModelChanged;
        if (isOnShow)
            viewModel.PropertyChanged += OnViewModelChanged;
        else
            viewModel.CancelTidyUpCommand.Execute(null);
        if (isOnShow)
            _ = viewModel.RefreshAsync();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || e.Key != Key.Escape)
            return;

        e.Handled = true;
        if (ViewModel is { IsTidyingUp: true } viewModel)
            viewModel.CancelTidyUpCommand.Execute(null);
        else
            Close();
    }

    /// <summary>The place in the list, when it was there that something was deleted.</summary>
    private int? place;

    private bool isByKeyboard;

    /// <summary>The button that had the focus is gone, and whoever came by keyboard would start at the top again.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;

        switch (e.PropertyName)
        {
            case nameof(RecordingsViewModel.IsTidyingUp):
                MoveFocus(() => this.FindControl<Control>(viewModel.IsTidyingUp ? "OldOnes" : "TidyUp"));
                break;

            case nameof(RecordingsViewModel.IsPuttingAway) when viewModel.IsPuttingAway:
                place = viewModel.Selected is { } row ? viewModel.Rows.IndexOf(row) : null;
                break;

            case nameof(RecordingsViewModel.IsPuttingAway):
                var list = this.FindControl<ListBox>("List");
                MoveFocus(() =>
                {
                    if (place is not { } was || viewModel.Rows.Count == 0)
                        return this.FindControl<Control>("TidyUp");

                    // In a long list only what can be seen is there.
                    var next = Math.Min(was, viewModel.Rows.Count - 1);
                    list?.ScrollIntoView(next);
                    return list?.ContainerFromIndex(next);
                });
                break;
        }
    }

    /// <summary>
    /// Only if it is still here. There is one focus for all windows, and whoever has gone back to the page in the meantime
    /// and types there would be typing into nothing.
    /// </summary>
    private void MoveFocus(Func<Control?> to) => Dispatcher.UIThread.Post(
        () =>
        {
            if (FocusManager?.GetFocusedElement() is not Visual has || GetTopLevel(has) == this)
                to()?.Focus(isByKeyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        },
        DispatcherPriority.Background);
}
