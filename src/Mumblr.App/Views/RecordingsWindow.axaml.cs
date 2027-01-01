using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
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
        if (isOnShow)
            _ = viewModel.RefreshAsync();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || e.Key != Key.Escape)
            return;

        e.Handled = true;
        Close();
    }
}
