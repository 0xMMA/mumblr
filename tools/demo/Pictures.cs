namespace Mumblr.Demo;

internal sealed class Pictures(Sample sample, string output)
{
    /// <summary>The one that is making the clip right now.</summary>
    public Recorder? OnStage { get; private set; }

    public async Task TakeAsync()
    {
        using (var recorder = OnStage = new Recorder(sample, output, scale: 1.5))
            await recorder.ClipAsync(Path.Combine(output, "clip"));
        using (var recorder = OnStage = new Recorder(sample, output, scale: 1.5, herdr: true, pinned: true))
            await recorder.HerdrClipAsync(Path.Combine(output, "herdr-clip"));
        using (var recorder = OnStage = new Recorder(sample, output, scale: 1.5, herdr: true, pressesEnter: true, layout: Layout.InFront))
            await recorder.ZenClipAsync(Path.Combine(output, "zen-clip"));
        OnStage = null;

        using (var recorder = new Recorder(sample, output, scale: 2, height: 600))
        {
            await recorder.ViewModel.ToggleRecordingCommand.ExecuteAsync(null);
            // So that the clock in the picture has something to show.
            await Task.Delay(7000);
            recorder.Speech.Write(string.Join(" ", sample.Spoken[..2]));
            await recorder.SettleAsync();
            recorder.Speech.Hear(sample.Spoken[2][..sample.Spoken[2].LastIndexOf(" how", StringComparison.Ordinal)]);
            recorder.Voice(220);
            await recorder.StillAsync(Path.Combine(output, "recording.png"));

            recorder.Speech.Write(sample.Spoken[2]);
            await recorder.SettleAsync();
            await recorder.ViewModel.ToggleRecordingCommand.ExecuteAsync(null);
            recorder.ViewModel.Composer.Text = "/prompt ";
            var edit = recorder.ViewModel.Composer.SubmitCommand.ExecuteAsync(null);
            await recorder.SettleAsync();
            recorder.Claude.Answer.SetResult();
            await edit;
            await recorder.StillAsync(Path.Combine(output, "edited.png"));
        }

        using (var recorder = new Recorder(sample, output, scale: 2, height: 420, herdr: true, pinned: true))
        {
            await recorder.SettleAsync();
            await recorder.ViewModel.ToggleRecordingCommand.ExecuteAsync(null);
            recorder.Speech.Write(string.Join(" ", Recorder.Errand));
            await recorder.SettleAsync();
            await recorder.ViewModel.ToggleRecordingCommand.ExecuteAsync(null);
            await recorder.StillAsync(Path.Combine(output, "herdr.png"));
        }

        using (var recorder = new Recorder(sample, output, scale: 2, height: 420, herdr: true))
        {
            await recorder.SettleAsync();
            await recorder.SettingsAsync(Path.Combine(output, "settings.png"), height: 640);
            await recorder.RowsAsync(Path.Combine(output, "zen.png"));
        }
    }
}
