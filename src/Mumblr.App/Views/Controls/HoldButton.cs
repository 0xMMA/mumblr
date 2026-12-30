using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;

namespace Mumblr.App.Views.Controls;

/// <summary>
/// A button that wants to be held for a moment. For what should not happen by accident and does not
/// deserve a question either: the bar filling up says that something is coming, and letting go stops it.
/// </summary>
public sealed class HoldButton : Button
{
    public static readonly StyledProperty<ICommand?> HoldCommandProperty = AvaloniaProperty.Register<HoldButton, ICommand?>(nameof(HoldCommand));

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(350) };

    /// <summary>The hold has done its work, and the release that ends it is no click.</summary>
    private bool held;

    /// <summary>Enter is a press like any other here, but the base class acts on it at once.</summary>
    private bool enterIsDown;

    public HoldButton()
    {
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            PseudoClasses.Set(":holding", false);
            held = true;
            if (HoldCommand is { } command && command.CanExecute(null))
                command.Execute(null);
        };
    }

    /// <summary>What a full hold does. <see cref="Button.Command"/> is what a short press does.</summary>
    public ICommand? HoldCommand
    {
        get => GetValue(HoldCommandProperty);
        set => SetValue(HoldCommandProperty, value);
    }

    /// <summary>For the tests. The fill in the template takes as long as the default; see <c>Styles.axaml</c>.</summary>
    internal TimeSpan HoldTime
    {
        get => timer.Interval;
        set => timer.Interval = value;
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsPressedProperty)
            Hold(change.GetNewValue<bool>());
        else if (change.Property == IsVisibleProperty)
        {
            // Gone from under the finger, so no release will come.
            Hold(false);
            held = false;
        }
    }

    /// <summary>Moving off a button is how a press is called off everywhere else.</summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (timer.IsEnabled && IsPressed && !new Rect(Bounds.Size).Contains(e.GetPosition(this)))
            Hold(false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            base.OnKeyDown(e);
            return;
        }

        // Repeats while it is down.
        if (!enterIsDown)
            Hold(enterIsDown = true);
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !enterIsDown)
        {
            base.OnKeyUp(e);
            return;
        }

        enterIsDown = false;
        Hold(false);
        OnClick();
        e.Handled = true;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        enterIsDown = false;
        Hold(false);
    }

    /// <summary>The release. After a full hold everything has been done already.</summary>
    protected override void OnClick()
    {
        if (!held)
            base.OnClick();
        held = false;
    }

    private void Hold(bool down)
    {
        PseudoClasses.Set(":holding", down);
        timer.Stop();
        if (!down)
            return;

        held = false;
        timer.Start();
    }
}
