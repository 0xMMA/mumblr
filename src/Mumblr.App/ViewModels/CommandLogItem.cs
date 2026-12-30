using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Mumblr.Core.Commands;

namespace Mumblr.App.ViewModels;

/// <summary>
/// One change to the page, by Claude for the most part: the card over the text while it runs, a line in the
/// history afterwards.
/// Nothing here ever reaches the content file.
/// </summary>
public sealed partial class CommandLogItem : ObservableObject
{
    /// <summary>What was asked, in the user's words. Empty until a spoken command is transcribed.</summary>
    [ObservableProperty]
    private string commandText = string.Empty;

    /// <summary>What Claude says it changed, or what went wrong.</summary>
    [ObservableProperty]
    private string response = string.Empty;

    [ObservableProperty]
    private CommandStatus status = CommandStatus.Recording;

    /// <summary>Counts up while the edit runs and stays at what it took.</summary>
    [ObservableProperty]
    private string duration = string.Empty;

    /// <summary>Which model and effort answered, so a downgraded config is visible in the history.</summary>
    [ObservableProperty]
    private string engine = string.Empty;

    /// <summary>The buffer this edit started from: what an undo goes back to.</summary>
    internal string TextBefore { get; set; } = string.Empty;

    /// <summary>
    /// The buffer right after this edit. What stands behind it later was dictated since, and an
    /// undo that took those words along with the edit would lose something nobody asked it to.
    /// </summary>
    internal string TextAfter { get; set; } = string.Empty;

    /// <summary>What an undo of this has to put right besides the text.</summary>
    internal Action? Undone { get; init; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public string Time => StartedAt.ToString("HH:mm");

    /// <summary>The one line that matters at each moment of the edit's life.</summary>
    public string Headline => Status switch
    {
        CommandStatus.Recording => "Listening. Let go to run it.",
        CommandStatus.Transcribing => "Writing down what you said",
        CommandStatus.Running => "Claude is editing",
        CommandStatus.Unchanged => Response.Length > 0 ? $"Nothing changed. {Response}" : "Nothing changed.",
        CommandStatus.Cancelled => "Cancelled",
        CommandStatus.Reverted => $"Undone. {Response}",
        _ => Response,
    };

    public bool HasCommandText => CommandText.Length > 0;

    public bool IsBusy => Status is CommandStatus.Recording or CommandStatus.Transcribing or CommandStatus.Running;

    public bool IsFailed => Status is CommandStatus.Failed;

    /// <summary>What was dictated after this edit, in case an undo has to put it back by hand.</summary>
    public List<string> SaidSince { get; } = [];

    /// <summary>The user is speaking the command. From the next state on it is Claude's.</summary>
    public bool IsListening => Status is CommandStatus.Recording;

    public bool IsWorking => Status is CommandStatus.Transcribing or CommandStatus.Running;

    /// <summary>The edit the next undo takes back. Undo goes one step at a time, so there is one.</summary>
    [ObservableProperty]
    private bool isNextUndo;

    /// <summary>For the odd moment somebody wonders what answered; nothing to read past every day.</summary>
    public string Details => Engine.Length > 0 ? $"{Engine}, {Duration}" : Duration;

    partial void OnCommandTextChanged(string value) => OnPropertyChanged(nameof(HasCommandText));

    partial void OnResponseChanged(string value) => OnPropertyChanged(nameof(Headline));

    partial void OnDurationChanged(string value) => OnPropertyChanged(nameof(Details));

    partial void OnEngineChanged(string value) => OnPropertyChanged(nameof(Details));

    partial void OnStatusChanged(CommandStatus value)
    {
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsListening));
        OnPropertyChanged(nameof(IsWorking));
    }
}
