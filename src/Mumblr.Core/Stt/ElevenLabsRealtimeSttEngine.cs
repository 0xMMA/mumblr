using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Mumblr.Core.Text;

namespace Mumblr.Core.Stt;

/// <summary>
/// Scribe over a websocket. Committed segments append to the buffer as you speak,
/// partials only ever reach the preview line.
/// </summary>
public sealed class ElevenLabsRealtimeSttEngine : ISttEngine
{
    /// <summary>100 ms of 16 kHz mono PCM16.</summary>
    private const int ChunkBytes = 3200;

    private readonly Func<string> apiKeyFactory;
    private readonly Func<ClientWebSocket> socketFactory;
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly MemoryStream pending = new();
    private readonly Lock pendingGate = new();

    /// <summary>One take per engine, so once stopped it stays stopped - also when it was still connecting.</summary>
    private readonly CancellationTokenSource stopped = new();

    private ClientWebSocket? socket;
    private CancellationTokenSource? receiveCts;
    private Task? receiveLoop;

    /// <summary>What the server still sends once it was told to commit. Null while the take is running.</summary>
    private LastWords? lastWords;

    /// <summary>All words are in and the line is being cut. What happens to it now is nobody's failure.</summary>
    private volatile bool saidGoodbye;

    /// <summary>
    /// How long a second segment may take behind the first, and how long after the stop one may still come.
    /// Measured: 45 ms behind it, and 140 to 230 ms after the stop.
    /// </summary>
    internal (TimeSpan BehindTheFirst, TimeSpan AfterTheStop) Patience { get; set; } =
        (TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(300));

    public ElevenLabsRealtimeSttEngine(Func<string>? apiKeyFactory = null, Func<ClientWebSocket>? socketFactory = null)
    {
        this.apiKeyFactory = apiKeyFactory ?? (() => ApiKeyProvider.Require());
        this.socketFactory = socketFactory ?? (() => new ClientWebSocket());
    }

    public SttMode Mode => SttMode.Realtime;
    public bool SupportsPartials => true;

    public event Action<string>? PartialTranscript;
    public event Action<string>? SegmentCommitted;
    public event Action<Exception>? Failed;

    public async Task StartAsync(SttSessionOptions options, CancellationToken cancellationToken = default)
    {
        var keyterms = KeytermPlanner.Plan(options.Keyterms, KeytermLimits.Realtime);
        var uri = ElevenLabsRequest.BuildRealtimeUri(options, keyterms);

        var ws = socketFactory();
        ws.Options.SetRequestHeader("xi-api-key", apiKeyFactory());

        try
        {
            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopped.Token);
            await ws.ConnectAsync(uri, connecting.Token).ConfigureAwait(false);

            // Published first and asked second: a stop in between finds the socket or is found here.
            socket = ws;
            if (stopped.IsCancellationRequested && Interlocked.Exchange(ref socket, null) is not null)
                throw new OperationCanceledException("Stopped while connecting.");
        }
        catch
        {
            ws.Dispose();
            throw;
        }

        lock (pendingGate)
            pending.SetLength(0);

        receiveCts = new CancellationTokenSource();
        receiveLoop = Task.Run(() => ReceiveLoopAsync(ws, receiveCts.Token), CancellationToken.None);
    }

    public async ValueTask PushAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken cancellationToken = default)
    {
        var ws = socket;
        if (ws is not { State: WebSocketState.Open })
            return;

        byte[] ready;
        lock (pendingGate)
        {
            // The capture thread fills this while the UI thread may be stopping the take.
            pending.Write(pcm16.Span);
            if (pending.Length < ChunkBytes)
                return;

            var buffered = pending.ToArray();
            var whole = buffered.Length / ChunkBytes * ChunkBytes;
            ready = buffered[..whole];

            pending.SetLength(0);
            pending.Write(buffered, whole, buffered.Length - whole);
        }

        for (var offset = 0; offset < ready.Length; offset += ChunkBytes)
            await SendChunkAsync(ws, ready.AsMemory(offset, ChunkBytes), commit: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        stopped.Cancel();

        var ws = Interlocked.Exchange(ref socket, null);
        if (ws is null)
            return;

        var last = lastWords = new LastWords();

        try
        {
            if (ws.State == WebSocketState.Open)
            {
                // Flush the tail and ask the server to commit whatever is left.
                byte[] tail;
                lock (pendingGate)
                {
                    tail = pending.ToArray();
                    pending.SetLength(0);
                }

                await SendChunkAsync(ws, tail, commit: true, cancellationToken).ConfigureAwait(false);
                var stoppedAt = Stopwatch.GetTimestamp();

                // Nothing within five seconds: everything already committed is in the buffer.
                if (await ArrivesAsync(last.First, TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false))
                {
                    var rest = Patience.AfterTheStop - Stopwatch.GetElapsedTime(stoppedAt);
                    await ArrivesAsync(last.All, rest > Patience.BehindTheFirst ? rest : Patience.BehindTheFirst, cancellationToken).ConfigureAwait(false);
                }

                await SayGoodbyeAsync(ws).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed?.Invoke(ex);
        }
        finally
        {
            receiveCts?.Cancel();
            if (receiveLoop is not null)
            {
                try { await receiveLoop.ConfigureAwait(false); } catch { /* shutdown */ }
            }

            receiveCts?.Dispose();
            receiveCts = null;
            receiveLoop = null;
            ws.Dispose();
        }
    }

    private static async Task<bool> ArrivesAsync(Task words, TimeSpan within, CancellationToken cancellationToken)
    {
        try
        {
            await words.WaitAsync(within, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Says that this is the end and does not wait for the reply. It takes as long as the way there and back,
    /// and now and then the server just hangs up, which made a failure of a take that was complete.
    /// </summary>
    private async Task SayGoodbyeAsync(ClientWebSocket ws)
    {
        saidGoodbye = true;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", limit.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Then the line is gone already.
        }
    }

    private async Task SendChunkAsync(ClientWebSocket ws, ReadOnlyMemory<byte> pcm16, bool commit, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            message_type = "input_audio_chunk",
            audio_base_64 = Convert.ToBase64String(pcm16.Span),
            commit,
            sample_rate = Audio.PcmFormat.SampleRate,
        });

        await sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (ws.State != WebSocketState.Open)
                return;

            await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var message = new MemoryStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var result = await ws.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;

                var json = Encoding.UTF8.GetString(message.ToArray());
                message.SetLength(0);
                Handle(json);
            }
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            if (!saidGoodbye)
                Failed?.Invoke(ex);
        }
        finally
        {
            lastWords?.NoMore();
        }
    }

    private void Handle(string json)
    {
        ServerMessage message;
        try
        {
            message = ParseMessage(json);
        }
        catch (JsonException)
        {
            return;
        }

        switch (message.Type)
        {
            case "partial_transcript":
                if (message.Text is { Length: > 0 })
                    PartialTranscript?.Invoke(message.Text);
                break;

            case "committed_transcript":
            case "committed_transcript_with_timestamps":
                if (!string.IsNullOrWhiteSpace(message.Text))
                    SegmentCommitted?.Invoke(message.Text.Trim());
                lastWords?.Heard(message.Text);
                break;

            case "session_started":
                break;

            default:
                if (message.Error is { Length: > 0 })
                    Failed?.Invoke(new InvalidOperationException($"ElevenLabs realtime error ({message.Type}): {message.Error}"));
                break;
        }
    }

    /// <summary>
    /// The server answers the commit at the stop with a segment, an empty one when there was nothing left to
    /// say. A pause just before the stop makes it commit on its own as well, and that one arrives first: taken
    /// for the answer, it would cut off what was said after the pause.
    /// </summary>
    private sealed class LastWords
    {
        private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource all = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task First => first.Task;

        /// <summary>Only when it is certain. One segment with words in it can be either of the two.</summary>
        public Task All => all.Task;

        public void Heard(string? text)
        {
            if (string.IsNullOrWhiteSpace(text) || !first.TrySetResult())
                NoMore();
        }

        public void NoMore()
        {
            all.TrySetResult();
            first.TrySetResult();
        }
    }

    internal readonly record struct ServerMessage(string Type, string? Text, string? Error);

    internal static ServerMessage ParseMessage(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var type = root.TryGetProperty("message_type", out var typeElement) ? typeElement.GetString() ?? string.Empty : string.Empty;
        var text = root.TryGetProperty("text", out var textElement) ? textElement.GetString() : null;
        var error = root.TryGetProperty("error", out var errorElement)
            ? errorElement.ValueKind == JsonValueKind.String ? errorElement.GetString() : errorElement.GetRawText()
            : null;

        return new ServerMessage(type, text, error);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        sendLock.Dispose();
        pending.Dispose();
    }
}
