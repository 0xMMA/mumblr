using System;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using AvaloniaEdit.Rendering;
using Mumblr.App.Attention;
using Mumblr.App.ViewModels;
using Mumblr.App.Views.Controls;
using Mumblr.Core.Skills;

namespace Mumblr.App.Views;

/// <summary>
/// Hosts the AvaloniaEdit buffer and exposes it to the view model through <see cref="IEditorHost"/>.
/// The lock and the insert marker are decided in the view model; this class only carries them out.
/// </summary>
public partial class MainWindow : Window, IEditorHost, IAttentionService
{
    /// <summary>Around 75 characters of the text face. Past that the eye loses the next line's start.</summary>
    private const double TextWidth = 680;
    private const double SideMargin = 24;

    private TextEditor? editor;
    private readonly PartialText partial;
    private readonly WindowAttention attention;

    public event Action? TextChanged;

    public MainWindow()
    {
        InitializeComponent();
        partial = new PartialText { Foreground = Brush("YouTextBrush") };
        Shape = new WindowShape(this);

        // As a row it is in front of everything, and red already.
        attention = new WindowAttention(() => IsActive, flashing => TaskbarFlash.Set(this, flashing && !Shape.IsZen));
        Activated += (_, _) => attention.WindowActivated();
        Deactivated += (_, _) => attention.WindowDeactivated();

        var commandButton = this.FindControl<Button>("CommandButton");
        if (commandButton is not null)
        {
            // Hold-to-talk with the mouse, mirroring the global hold key.
            commandButton.AddHandler(PointerPressedEvent, OnCommandButtonPressed, RoutingStrategies.Tunnel);
            commandButton.AddHandler(PointerReleasedEvent, OnCommandButtonReleased, RoutingStrategies.Tunnel);
        }

        editor = this.FindControl<TextEditor>("Editor");
        if (editor is not null)
        {
            editor.SyntaxHighlighting = Highlighting.Value;
            editor.Options.EnableHyperlinks = false;
            editor.Options.EnableEmailHyperlinks = false;
            // On top of the font's own 1.3, which makes it about one and a half times the letters.
            editor.Options.LineHeightFactor = 1.18;
            editor.Options.AllowScrollBelowDocument = false;
            editor.TextArea.CaretBrush = Brushes.White;
            editor.TextArea.SelectionBrush = Brush("SelectionBrush");
            editor.TextArea.SelectionForeground = null;
            editor.TextArea.SelectionCornerRadius = 2;
            editor.TextArea.TextView.LineTransformers.Add(partial);
            LockUndo(editor);
            editor.TextChanged += (_, _) => TextChanged?.Invoke();
            editor.SizeChanged += (_, e) => LayOutPage(e.NewSize.Width);
        }

        if (this.FindControl<TextBox>("Composer") is { } composer)
        {
            // A command that failed or was called off is put back whole, and is carried on from its end.
            composer.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty && string.IsNullOrEmpty(e.OldValue as string))
                    composer.CaretIndex = composer.Text?.Length ?? 0;
            };

            // Tunnelled: the box would otherwise have moved its caret or left for the next control
            // before the menu gets to see an arrow or a Tab.
            composer.AddHandler(KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);
        }

        // It has no title bar, so all of it is one. The buttons in it have taken their press by then.
        if (this.FindControl<Border>("ZenRow") is { } row)
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                    BeginMoveDrag(e);
            };

        if (this.FindControl<ListBox>("SkillList") is { } list)
            list.AddHandler(PointerReleasedEvent, OnSkillClicked, RoutingStrategies.Tunnel);

        if (this.FindControl<ComboBox>("MicrophonePicker") is { } picker)
            picker.DropDownOpened += (_, _) => ViewModel?.RescanDevices();

        if (this.FindControl<Border>("EditCard") is { } card)
        {
            card.PointerEntered += (_, _) => ViewModel?.HoldEditCard(true);
            card.PointerExited += (_, _) => ViewModel?.HoldEditCard(false);
            Activated += (_, _) =>
            {
                ViewModel?.WindowActivated(true);
                CatchUpBehindClick();
            };
            Deactivated += (_, _) =>
            {
                pointerIsDown = false;
                ViewModel?.WindowActivated(false);
            };
            AddHandler(PointerPressedEvent, (_, _) => pointerIsDown = true, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(PointerReleasedEvent, (_, _) =>
            {
                pointerIsDown = false;
                if (catchUpIsDue)
                    CatchUpBehindClick();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            card.PropertyChanged += (_, e) =>
            {
                if (editor is not null && (e.Property == IsVisibleProperty || e.Property == BoundsProperty))
                    LayOutPage(editor.Bounds.Width);
            };
        }
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    /// <summary>Full, or the row of Zen mode.</summary>
    internal WindowShape Shape { get; }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (ViewModel is not { } viewModel)
            return;

        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(MainViewModel.IsZen))
                Shape.Become(viewModel.IsZen);
        };
        Shape.Become(viewModel.IsZen);
    }

    private bool pointerIsDown;
    private bool catchUpIsDue;

    /// <summary>
    /// The click that brought the window back may be one on Undo, and the row it is meant for has to stay under
    /// the pointer until the button is up again. Windows reports the window first and the button after it.
    /// </summary>
    private void CatchUpBehindClick()
    {
        catchUpIsDue = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (pointerIsDown || !catchUpIsDue)
                return;

            catchUpIsDue = false;
            ViewModel?.CatchUpWithFile();
        }, DispatcherPriority.Background);
    }

    private static IBrush? Brush(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true ? value as IBrush : null;

    /// <summary>
    /// The editor's undo does not ask whether the editor is read-only, so Ctrl+Z took words out of a
    /// text that Claude was working on or that was still being dictated.
    /// </summary>
    private static void LockUndo(TextEditor editor)
    {
        foreach (var binding in editor.TextArea.DefaultInputHandler.CommandBindings)
            if (binding.Command == ApplicationCommands.Undo || binding.Command == ApplicationCommands.Redo)
                binding.CanExecute += (_, e) => e.CanExecute &= !editor.IsReadOnly;
    }

    private static readonly Lazy<IHighlightingDefinition> Highlighting = new(() =>
    {
        using var reader = XmlReader.Create(AssetLoader.Open(new Uri("avares://mumblr/Assets/dictation.xshd")));
        var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);

        // Here rather than in the xshd: the loader reads a fontFamily there and then drops it.
        foreach (var name in new[] { "Heading", "Strong" })
            definition.GetNamedColor(name).FontFamily = AppFonts.Strong;

        return definition;
    });

    /// <summary>
    /// Keeps the column readable in a wide window. Padding rather than a narrower editor, so the
    /// scroll bar stays at the window's edge where a hand expects it.
    /// </summary>
    private void LayOutPage(double width)
    {
        var side = Math.Max(SideMargin, (width - TextWidth) / 2);
        var card = this.FindControl<Border>("EditCard");

        // The card gets its room instead of lying over the last lines, which are the ones most
        // likely to be read while it is there.
        var bottom = card is { IsVisible: true } ? card.Bounds.Height + card.Margin.Bottom : 0;
        editor!.Padding = new Thickness(side, 14, side, bottom);

        if (this.FindControl<TextBlock>("PageHint") is { } hint)
            hint.Margin = new Thickness(side + 2, 18, side, 0);
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.Composer is not { } composer)
            return;

        switch (e.Key)
        {
            case Key.Enter:
                composer.SubmitCommand.Execute(null);
                break;
            case Key.Up when composer.IsMenuOpen:
                composer.MoveSelection(-1);
                break;
            case Key.Down when composer.IsMenuOpen:
                composer.MoveSelection(1);
                break;
            case Key.Tab when composer is { IsMenuOpen: true, Selected: not null } && e.KeyModifiers == KeyModifiers.None:
                composer.Complete();
                PutCaretBehindCompletion();
                break;
            case Key.Escape when composer.IsMenuOpen:
                composer.CloseMenuCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnSkillClicked(object? sender, PointerReleasedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not SlashCommand command)
            return;

        ViewModel?.Composer.Complete(command);
        PutCaretBehindCompletion();
    }

    private void PutCaretBehindCompletion()
    {
        if (this.FindControl<TextBox>("Composer") is not { } box)
            return;

        box.Focus();
        box.CaretIndex = box.Text?.Length ?? 0;
    }

    /// <summary>
    /// Escape calls off what is going on, from wherever the focus is: a running edit, then what a
    /// failed one left behind, then the history.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || e.Key != Key.Escape || ViewModel is not { } viewModel)
            return;

        if (viewModel.IsCommandActive)
            viewModel.CancelEditCommand.Execute(null);
        else if (viewModel.IsEditCardOpen)
            viewModel.CloseEditCardCommand.Execute(null);
        else if (viewModel.IsHistoryOpen)
            viewModel.ToggleHistoryCommand.Execute(null);
        else
            return;

        e.Handled = true;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private SettingsWindow? settings;

    private void OnSettingsClicked(object? sender, RoutedEventArgs e) => ShowSettings();

    internal SettingsWindow? ShowSettings()
    {
        if (settings is not null)
        {
            settings.Activate();
            return settings;
        }

        if (ViewModel is not { } viewModel)
            return null;

        settings = new SettingsWindow { DataContext = viewModel.OpenSettings() };
        settings.Closed += (_, _) => settings = null;
        settings.Show(this);
        return settings;
    }

    private RecordingsWindow? recordings;

    private void OnRecordingsClicked(object? sender, RoutedEventArgs e) => ShowRecordings();

    internal RecordingsWindow? ShowRecordings()
    {
        if (recordings is not null)
        {
            recordings.Activate();
            return recordings;
        }

        if (ViewModel is not { } viewModel)
            return null;

        recordings = new RecordingsWindow { DataContext = viewModel.OpenRecordings() };
        recordings.Closed += (_, _) => recordings = null;
        recordings.Show(this);
        return recordings;
    }

    private void OnCommandButtonPressed(object? sender, PointerPressedEventArgs e) =>
        ViewModel?.PressCommandButton();

    private void OnCommandButtonReleased(object? sender, PointerReleasedEventArgs e) =>
        ViewModel?.ReleaseCommandButton();

    public string Text
    {
        get => editor?.Document?.Text ?? string.Empty;
        set
        {
            if (editor?.Document is null || editor.Document.Text == value)
                return;

            var before = editor.Document.Text;
            var same = before.AsSpan().CommonPrefixLength(value);

            var wasReadOnly = editor.IsReadOnly;
            editor.IsReadOnly = false;
            editor.Document.Text = value;
            editor.IsReadOnly = wasReadOnly;

            // Claude's edit, an undo: what the reader wants to see is where the text is different now.
            // The caret goes to the end all the same, because the next recording starts at it.
            editor.CaretOffset = value.Length;
            var changed = editor.Document.GetLocation(same);
            editor.ScrollToHome();
            editor.ScrollTo(changed.Line, changed.Column, VisualYPosition.LineTop, editor.ViewportHeight / 3, minimumScrollFraction: 0);
        }
    }

    public int CaretOffset
    {
        get => editor?.CaretOffset ?? 0;
        set
        {
            if (editor is not null)
                editor.CaretOffset = Math.Clamp(value, 0, Text.Length);
        }
    }

    public bool IsReadOnly
    {
        get => editor?.IsReadOnly ?? false;
        set
        {
            if (editor is not null)
                editor.IsReadOnly = value;
        }
    }

    public void Insert(int offset, string text)
    {
        if (editor?.Document is null || string.IsNullOrEmpty(text))
            return;

        // The document itself is never read-only, only the editor is, so committed segments can be
        // written while the user is locked out.
        var clamped = Math.Clamp(offset, 0, editor.Document.TextLength);
        editor.Document.Insert(clamped, text);

        editor.CaretOffset = clamped + text.Length;
        FollowWriting(clamped + text.Length);
    }

    public void ShowPartial(int offset, string text)
    {
        if (editor?.Document is null || (text.Length == 0 && partial.Text.Length == 0))
            return;

        partial.Set(Math.Clamp(offset, 0, editor.Document.TextLength), text);
        editor.TextArea.TextView.Redraw(editor.Document.GetLineByOffset(partial.Offset));

        if (text.Length > 0)
            FollowWriting(partial.Offset);
    }

    /// <summary>
    /// Keeps the place where words are appearing in view. A take is usually one long line that wraps,
    /// so scrolling to the line would show its beginning; at the end of the text the end is meant.
    /// </summary>
    private void FollowWriting(int offset)
    {
        if (offset < editor!.Document.TextLength)
        {
            editor.TextArea.Caret.BringCaretToView();
            return;
        }

        editor.ScrollToEnd();

        // "The end" is remembered as such, not as a number: left alone it would drag the page down
        // again with the next line typed anywhere, long after the take is over.
        // Through the scroll viewer, because the editor's own ScrollToVerticalOffset is an empty body.
        Dispatcher.UIThread.Post(() =>
        {
            if (editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } viewer)
                viewer.Offset = viewer.Offset;
        }, DispatcherPriority.Background);
    }

    // Explicit: Begin and End next to Show and Close on a Window say nothing on their own.
    void IAttentionService.Begin() => attention.Begin();

    void IAttentionService.End() => attention.End();

    public async Task<bool> CopyToClipboardAsync(string text)
    {
        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return false;

        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception)
        {
            // Windows lets one program hold it at a time, and a clipboard manager does.
            return false;
        }
    }
}
