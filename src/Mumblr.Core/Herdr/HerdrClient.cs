using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mumblr.Core.Herdr;

/// <param name="Success">The text is in the input of the pane.</param>
/// <param name="Message">Where it went, or why it did not; for the window.</param>
public sealed record HerdrResult(bool Success, string Message);

/// <summary>Puts text into the pane the user is looking at in herdr, a terminal multiplexer for coding agents.</summary>
public interface IHerdr
{
    /// <summary>Looks along the whole PATH, which can hold a network drive that is asleep. Not for the UI thread.</summary>
    bool IsInstalled();

    /// <summary>
    /// The first half of <see cref="PasteAsync"/>, for somebody who knows that there will be a text and does not
    /// have it yet. Never throws: what is in the way comes out of the paste.
    /// </summary>
    Task<HerdrTarget> FindTargetAsync(CancellationToken cancellationToken = default);

    /// <param name="target">Found beforehand. Without one, or with one that is too old, it is looked for now.</param>
    Task<HerdrResult> PasteAsync(string text, HerdrTarget? target = null, CancellationToken cancellationToken = default);
}

/// <summary>The pane the user was looking at a moment ago, or why there was none to write into.</summary>
public sealed class HerdrTarget
{
    internal string? Problem { get; init; }
    internal HerdrClient.Machine? Machine { get; init; }
    internal HerdrClient.Pane? Pane { get; init; }
    internal long FoundAt { get; init; }
}

/// <summary>One call of the herdr CLI: its arguments in, its exit code and output back.</summary>
public delegate Task<HerdrOutput> HerdrCall(IReadOnlyList<string> arguments, CancellationToken cancellationToken);

public sealed record HerdrOutput(int ExitCode, string Stdout, string Stderr);

/// <summary>
/// Goes through the CLI. The text arrives like a paste and stays in the input: mumblr never presses
/// Enter, because what a misheard word does in an agent cannot be taken back.
/// </summary>
public sealed class HerdrClient : IHerdr
{
    /// <summary>Windows ends a command line at 32767 characters, and quoting can double a text.</summary>
    private const int ChunkLength = 12_000;

    /// <summary>
    /// After that it is looked for again. A long take in Batch is worked on for longer than this.
    /// </summary>
    private static readonly TimeSpan TargetLifetime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// An agent at work can begin to ask something at any moment, and would take the text for the answer. This is
    /// no more than it can do anyway while the text is on its way.
    /// </summary>
    private static readonly TimeSpan BusyTargetLifetime = TimeSpan.FromMilliseconds(300);

    private readonly Func<string?> find;
    private readonly HerdrCall call;
    private readonly TimeProvider time;

    public HerdrClient(Func<string?> find, HerdrCall call, TimeProvider? time = null)
    {
        this.find = find;
        this.call = call;
        this.time = time ?? TimeProvider.System;
    }

    public static HerdrClient Default() => new(HerdrProcess.Find, HerdrProcess.CallAsync);

    public bool IsInstalled() => find() is not null;

    public async Task<HerdrTarget> FindTargetAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var machine = await SelectedMachineAsync(cancellationToken).ConfigureAwait(false);
            var pane = await FocusedPaneAsync(machine, cancellationToken).ConfigureAwait(false);

            return new()
            {
                Machine = machine,
                Pane = pane,
                // An open question takes keys as its answer, and nobody would see which one.
                Problem = pane.Status == "blocked" ? $"{pane.Name} is waiting for an answer from you. Give it first, then send." : null,
                FoundAt = time.GetTimestamp(),
            };
        }
        catch (HerdrException ex)
        {
            return new() { Problem = ex.Message, FoundAt = time.GetTimestamp() };
        }
    }

    public async Task<HerdrResult> PasteAsync(string text, HerdrTarget? target = null, CancellationToken cancellationToken = default)
    {
        if (target is null || time.GetElapsedTime(target.FoundAt) > (target.Pane is { IsQuiet: false } ? BusyTargetLifetime : TargetLifetime))
            target = await FindTargetAsync(cancellationToken).ConfigureAwait(false);

        if (target is not { Problem: null, Pane: { } pane })
            return new(false, target.Problem ?? "No pane has the focus in herdr.");

        var machine = target.Machine;
        try
        {
            await SendAsync(machine, pane, HerdrPaste.Wrap(text, keepLines: pane.Agent is not null), cancellationToken).ConfigureAwait(false);
            return new(true, $"Sent to {pane.Name}{(machine is null ? "" : $" on {machine.Label}")}");
        }
        catch (HerdrException ex)
        {
            return new(false, ex.Message);
        }
    }

    /// <summary>
    /// The machine the herdr window shows. Every machine has a focused pane of its own, so asking the
    /// local one alone would write into a pane nobody is looking at.
    /// </summary>
    private async Task<Machine?> SelectedMachineAsync(CancellationToken cancellationToken)
    {
        var machines = await AskAsync(["machine", "list", "--json"], cancellationToken).ConfigureAwait(false) as JsonArray
            ?? throw new HerdrException("herdr gave no list of its machines.");

        foreach (var machine in machines.OfType<JsonObject>())
        {
            // Not documented, but in the output of 0.9.5. Without it the answer would be a guess.
            if (!machine.ContainsKey("selected"))
                throw new HerdrException("This version of herdr does not say which machine you are looking at. Update it.");

            if (Flag(machine, "selected") && Flag(machine, "enabled"))
                return new(Text(machine, "id") ?? throw new HerdrException("herdr named no id for the machine you are looking at."),
                    Text(machine, "label") ?? "the other machine");
        }

        return null;
    }

    private async Task<Pane> FocusedPaneAsync(Machine? machine, CancellationToken cancellationToken)
    {
        var answer = await AskAsync([.. On(machine), "pane", "list"], cancellationToken).ConfigureAwait(false);
        var panes = ((answer as JsonObject)?["result"] as JsonObject)?["panes"] as JsonArray;

        var focused = panes?.OfType<JsonObject>().FirstOrDefault(pane => Flag(pane, "focused"))
            ?? throw new HerdrException("No pane has the focus in herdr.");

        return new(
            Text(focused, "pane_id") ?? throw new HerdrException("herdr named no id for the pane."),
            Text(focused, "agent"),
            Text(focused, "agent_status"),
            Text(focused, "foreground_cwd") ?? Text(focused, "cwd"));
    }

    private async Task SendAsync(Machine? machine, Pane pane, string paste, CancellationToken cancellationToken)
    {
        var sent = 0;
        try
        {
            while (sent < paste.Length)
            {
                var length = Math.Min(ChunkLength, paste.Length - sent);

                // The end marker goes over in one piece, or it is an Escape and some characters.
                var left = paste.Length - sent - length;
                if (left > 0 && left < HerdrPaste.End.Length)
                    length -= HerdrPaste.End.Length;

                if (sent + length < paste.Length && char.IsHighSurrogate(paste[sent + length - 1]))
                    length--;

                await RunAsync([.. On(machine), "pane", "send-text", pane.Id, paste.Substring(sent, length)], cancellationToken).ConfigureAwait(false);
                sent += length;
            }
        }
        catch (HerdrException ex) when (ex.TimedOut && paste.Length <= ChunkLength)
        {
            throw new HerdrException(MayHaveArrived);
        }
        catch (HerdrException ex) when (sent > 0 || ex.TimedOut)
        {
            // The pane has seen the start of a paste, or may have, and would swallow every key until its end.
            using var last = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await RunAsync([.. On(machine), "pane", "send-text", pane.Id, HerdrPaste.End], last.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The first failure is the one to report.
            }

            throw new HerdrException(ex.TimedOut ? MayHaveArrived : $"{ex.Message.TrimEnd('.')}. Only a part of the text arrived.");
        }
    }

    private static string[] On(Machine? machine) => machine is null ? [] : ["--machine", machine.Id];

    private async Task<JsonNode?> AskAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var output = await RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonNode.Parse(output);
        }
        catch (JsonException)
        {
            throw new HerdrException("herdr answered something mumblr cannot read.");
        }
    }

    private async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        HerdrOutput output;
        try
        {
            output = await call(arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new HerdrException("herdr did not answer in time.", timedOut: true);
        }
        catch (Exception ex)
        {
            throw new HerdrException($"herdr could not be started: {ex.Message}");
        }

        return output.ExitCode == 0 ? output.Stdout : throw new HerdrException(Reason(output));
    }

    /// <summary>herdr reports an error as JSON or as a line of text, on either stream.</summary>
    private static string Reason(HerdrOutput output)
    {
        foreach (var text in new[] { output.Stdout, output.Stderr })
        {
            try
            {
                if (JsonNode.Parse(text)?["error"] is JsonObject error)
                    return Text(error, "code") == "server_not_running"
                        ? "herdr is not running."
                        : $"herdr: {Text(error, "message") ?? Text(error, "code")}";
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // Not JSON, or not the shape it has for an error.
            }
        }

        var line = $"{output.Stderr}\n{output.Stdout}".Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return line is null ? $"herdr failed with exit code {output.ExitCode}." : $"herdr: {line}";
    }

    private static string? Text(JsonObject from, string key) =>
        from[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static bool Flag(JsonObject from, string key) =>
        from[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    internal sealed record Machine(string Id, string Label);

    internal sealed record Pane(string Id, string? Agent, string? Status, string? Directory)
    {
        /// <summary>Nobody in it who could ask something without having been told something first.</summary>
        public bool IsQuiet => Agent is null || Status is "idle" or "done";

        /// <summary>"claude in mumblr": which of the panes it was, in words that are on the screen over there.</summary>
        public string Name
        {
            get
            {
                // A path of the machine the pane is on, which need not be this one.
                var folder = Directory?.TrimEnd('/', '\\').Split('/', '\\')[^1];
                return (Agent ?? "the terminal") + (string.IsNullOrEmpty(folder) ? string.Empty : $" in {folder}");
            }
        }
    }

    private const string MayHaveArrived = "herdr did not answer in time. The text may have arrived anyway, so look there before you send it again.";

    private sealed class HerdrException(string message, bool timedOut = false) : Exception(message)
    {
        /// <summary>Nobody knows whether the call did what it was for.</summary>
        public bool TimedOut => timedOut;
    }
}
