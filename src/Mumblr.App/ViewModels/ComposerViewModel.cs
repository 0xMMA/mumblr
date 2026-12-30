using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mumblr.Core.Skills;

namespace Mumblr.App.ViewModels;

/// <summary>
/// The field that tells Claude what to change, and the menu a "/" opens in it. It behaves like the
/// prompt of Claude Code because that is where its users already have the habit: arrows choose,
/// Tab completes so that more can be typed, Enter runs, Escape closes.
/// </summary>
public sealed partial class ComposerViewModel : ObservableObject
{
    private readonly ISkillCatalog skills;

    /// <summary>
    /// Runs what was typed. The callback is for the moment it is accepted: a refused command stays
    /// in the field, because retyping it is not the user's job.
    /// </summary>
    private readonly Func<string, Action, Task> run;

    /// <summary>What the disk held when the menu opened. Null while it is closed.</summary>
    private IReadOnlyList<SlashCommand>? available;

    public ComposerViewModel(ISkillCatalog skills, Func<string, Action, Task> run)
    {
        this.skills = skills;
        this.run = run;
    }

    [ObservableProperty]
    private string text = string.Empty;

    [ObservableProperty]
    private bool isMenuOpen;

    [ObservableProperty]
    private SlashCommand? selected;

    public ObservableCollection<SlashCommand> Matches { get; } = [];

    public bool HasNoMatches => IsMenuOpen && Matches.Count == 0;

    /// <summary>The field shares one slot between "hold to speak" and "run": there is nothing to run while it is empty.</summary>
    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    /// <summary>A command that failed, to try again or to change. The space keeps a "/name" from opening the menu.</summary>
    public void PutBack(string input)
    {
        if (!HasText && input.Length > 0)
            Text = input.StartsWith('/') ? input + " " : input;
    }

    partial void OnTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasText));

        // Only while the name itself is being typed. After the first space it is an instruction
        // that happens to start with a skill, and a menu over it would be in the way.
        if (value.StartsWith('/') && !value.Any(char.IsWhiteSpace))
            OpenMenu(value[1..]);
        else
            CloseMenu();
    }

    private void OpenMenu(string filter)
    {
        available ??= skills.List();

        var matches = available
            .Select(command => (Command: command, Rank: Rank(command, filter)))
            .Where(match => match.Rank is not null)
            // Stable, so equal ranks keep the catalog's order: shipped first, then by name.
            .OrderBy(match => match.Rank)
            .Select(match => match.Command)
            .ToList();

        if (!matches.SequenceEqual(Matches))
        {
            Matches.Clear();
            foreach (var match in matches)
                Matches.Add(match);
        }

        Selected = Matches.FirstOrDefault();
        IsMenuOpen = true;
        OnPropertyChanged(nameof(HasNoMatches));
    }

    /// <summary>
    /// Lower is better, null is no match: the whole name, its start, a part of it, the description. The
    /// whole name counts for itself, or Enter on "/pr" would run "/prompt".
    /// </summary>
    private static int? Rank(SlashCommand command, string filter)
    {
        if (command.Name.Equals(filter, StringComparison.OrdinalIgnoreCase))
            return 0;

        if (command.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            return 1;

        if (command.Name.Split(':', '-').Any(part => part.StartsWith(filter, StringComparison.OrdinalIgnoreCase)))
            return 2;

        if (command.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            return 3;

        // One or two letters are in every description there is.
        return filter.Length > 2 && command.Description.Contains(filter, StringComparison.OrdinalIgnoreCase) ? 4 : null;
    }

    [RelayCommand]
    private void CloseMenu()
    {
        IsMenuOpen = false;
        available = null;
        OnPropertyChanged(nameof(HasNoMatches));
    }

    /// <summary>Wraps around, so the last entry is one press away from the first.</summary>
    public void MoveSelection(int step)
    {
        if (Matches.Count == 0)
            return;

        var index = Selected is null ? -1 : Matches.IndexOf(Selected);
        Selected = Matches[((index + step) % Matches.Count + Matches.Count) % Matches.Count];
    }

    /// <summary>Tab, or a click: the name goes into the field and the user carries on typing, or presses Enter.</summary>
    public void Complete(SlashCommand? command = null)
    {
        if ((command ?? Selected) is not { } chosen)
            return;

        Text = chosen.Display + " ";
    }

    /// <summary>Enter: with the menu open the highlighted entry runs, otherwise what the field says.</summary>
    [RelayCommand]
    private async Task SubmitAsync()
    {
        var input = IsMenuOpen && Selected is { } chosen ? chosen.Display : Text.Trim();
        if (input.Length == 0)
            return;

        CloseMenu();
        await run(input, () => Text = string.Empty);
    }
}
