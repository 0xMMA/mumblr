using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Mumblr.App.Views;
using Mumblr.Demo;

// sample <sample directory>            asks Claude again, which costs a call
// pictures <sample directory> <out>    the stills as PNG, and the frames of the clip in <out>/clip
if (args is ["sample", var samples])
{
    await Sample.RecordAsync(samples);
    return 0;
}

if (args is not ["pictures", var directory, var output])
{
    Console.Error.WriteLine("usage: sample <sample directory> | pictures <sample directory> <out>");
    return 2;
}

// Only so that the window does not say that it is missing. Nothing here goes to the network.
Environment.SetEnvironmentVariable("ELEVENLABS_API_KEY", "none");
Directory.CreateDirectory(output);
AppBuilder.Configure<Mumblr.App.App>().UseSkia().WithMumblrFonts()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());

var pictures = new Pictures(Sample.Load(directory), output);
var work = pictures.TakeAsync();
while (!work.IsCompleted)
{
    Dispatcher.UIThread.RunJobs();
    pictures.OnStage?.Film();
    Thread.Sleep(1);
}

await work;
return 0;
