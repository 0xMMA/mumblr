using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Skills;

namespace Mumblr.Demo;

/// <summary>
/// What is said in the demo, and what Claude really made of it. The demo plays the answer back; asking for a new
/// one is a step of its own, because it costs a call.
/// </summary>
internal sealed record Sample(string[] Spoken, string Prompt, string Summary, string ClaudeDirectory)
{
    public static Sample Load(string directory)
    {
        string Read(string name) => File.ReadAllText(Path.Combine(directory, name)).ReplaceLineEndings("\n").Trim();
        return new(Read("dictation.txt").Split('\n'), Read("prompt.md"), Read("summary.txt"), Path.GetFullPath(Path.Combine(directory, "claude")));
    }

    public static async Task RecordAsync(string directory)
    {
        var work = Directory.CreateTempSubdirectory("mumblr-demo-").FullName;
        try
        {
            var file = Path.Combine(work, "dictated.md");
            var spoken = await File.ReadAllLinesAsync(Path.Combine(directory, "dictation.txt"));
            await File.WriteAllTextAsync(file, string.Join(" ", spoken) + "\n");

            var result = await new ClaudeCommandRunner(() => new ClaudeConfig()).RunAsync(ShippedCommands.Prompt.Text!, file);
            if (!result.Success)
                throw new InvalidOperationException(result.Summary);

            await File.WriteAllTextAsync(Path.Combine(directory, "prompt.md"), (await File.ReadAllTextAsync(file)).Trim() + "\n");
            await File.WriteAllTextAsync(Path.Combine(directory, "summary.txt"), result.Summary.Trim() + "\n");
            Console.WriteLine($"{result.Model}, {result.Duration.TotalSeconds:0} s");
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }
}
