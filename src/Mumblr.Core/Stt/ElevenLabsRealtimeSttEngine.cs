using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>Goes along with the first chunk and with no other: a later one ends the session.</summary>
    private IReadOnlyList<string>? library;

    /// <summary>One take per engine, so once stopped it stays stopped - also when it was still connecting.</summary>
    private readonly CancellationTokenSource stopped = new();

    private ClientWebSocket? socket;
    private CancellationTokenSource? receiveCts;
    private Task? receiveLoop;

    /// <summary>What the server still sends once it was told to commit. Null while the take is running.</summary>
    private LastWords? lastWords;

    /// <summary>All words are in and the line is being cut. What happens to it now is nobody's failure.</summary>
    private volatile bool saidGoodbye;

    private bool IsComplete => saidGoodbye || lastWords is { All.IsCompleted: true };

    /// <summary>The first failure is the one to report; that the line is dead afterwards only follows from it.</summary>
    private int failures;

    private TimeSpan connecting;

    /// <summary>A second of audio, in bytes. In less than that nobody pauses twice.</summary>
    private const int Backlog = Audio.PcmFormat.BytesPerSecond;

    /// <summary>
    /// What was said while connecting goes over in one piece, and the server takes its time with it. Never longer
    /// than it took to say: measured, 30 s of it are done in about one.
    /// </summary>
    private long caughtUpAt;

    /// <summary>The server answers the stop, if only with an error, so silence means that the end is missing.</summary>
    internal TimeSpan AnswerWithin { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>What was said just before the stop has to be gone by then, and what has piled up before it.</summary>
    internal TimeSpan SendWithin { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// With a backlog in front of the stop there are as many segments as pauses in it, and no telling which one is
    /// the last. Measured: something comes at least every 430 ms until they are through. On a slow line a pause
    /// for thought is one in the messages, too, only shorter.
    /// </summary>
    internal TimeSpan QuietMeansDone { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The same where nothing but a late answer speaks for a backlog. Mostly there is none, and somebody waits.</summary>
    internal TimeSpan QuietAfterALateAnswer { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Whatever keeps coming: a stop ends.</summary>
    internal TimeSpan ListenAtMost { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// An umlaut as it is and not as six characters: a long library goes out with every take, and on a slow line the
    /// end of a short one did not get through behind it.
    /// </summary>
    private static readonly JsonSerializerOptions AsSmallAsPossible = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private const string EndIsMissing = "The last words did not arrive";
    private const string LineIsGone = "The connection to ElevenLabs is gone";

    /// <summary>
    /// How long after the stop a second segment may still come. The answer takes the way there and back and up
    /// to 120 ms on top of it, and connecting took that way about four times. A slow name server must not make
    /// it endless.
    /// </summary>
    private TimeSpan ListenAfterTheStop =>
        TimeSpan.FromMilliseconds(Math.Min(1000, connecting.TotalMilliseconds / 4 + 200));

    /// <summary>And how long behind the first one, which may itself be late. Measured: 30 to 85 ms.</summary>
    private static readonly TimeSpan ListenBehindTheFirst = TimeSpan.FromMilliseconds(120);

    /// <summary>For the tests, in place of both.</summary>
    internal TimeSpan? ListenFor { get; set; }

    public ElevenLabsRealtimeSttEngine(Func<string>? apiKeyFactory = null, Func<ClientWebSocket>? socketFactory = null)
    {
        this.apiKeyFactory = apiKeyFactory ?? (() => ApiKeyProvider.Require());
        this.socketFactory = socketFactory ?? (() => CreateSocket(TimeSpan.FromSeconds(10)));
    }

    /// <summary>
    /// Asks the other end whether it is still there. A line that is dead and has not been closed looks like somebody
    /// who listens, and would go on doing so for minutes.
    /// </summary>
    internal static ClientWebSocket CreateSocket(TimeSpan askEvery) => new()
    {
        Options = { KeepAliveInterval = askEvery, KeepAliveTimeout = askEvery },
    };

    public SttMode Mode => SttMode.Realtime;
    public bool SupportsPartials => true;

    public event Action<string>? PartialTranscript;
    public event Action<string>? SegmentCommitted;
    public event Action<Exception>? Failed;

    public async Task StartAsync(SttSessionOptions options, CancellationToken cancellationToken = default)
    {
        var terms = KeytermPlanner.PlanRealtime(options.Keyterms, options.ModelId);
        var uri = ElevenLabsRequest.BuildRealtimeUri(options, terms.Keyterms);
        library = terms.Library.Count > 0 ? terms.Library : null;

        var ws = socketFactory();
        ws.Options.SetRequestHeader("xi-api-key", apiKeyFactory());

        try
        {
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopped.Token);
            var startedAt = Stopwatch.GetTimestamp();
            await ws.ConnectAsync(uri, cancelled.Token).ConfigureAwait(false);
            connecting = Stopwatch.GetElapsedTime(startedAt);
            lock (pendingGate)
                caughtUpAt = pending.Length < Backlog ? 0
                    : Stopwatch.GetTimestamp() + (pending.Length * Stopwatch.Frequency / Audio.PcmFormat.BytesPerSecond);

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

        receiveCts = new CancellationTokenSource();
        receiveLoop = Task.Run(() => ReceiveLoopAsync(ws, receiveCts.Token), CancellationToken.None);
    }

    public async ValueTask PushAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken cancellationToken = default)
    {
        var ws = socket;
        if (ws is null ? stopped.IsCancellationRequested : ws.State != WebSocketState.Open)
            return;

        lock (pendingGate)
        {
            // The capture thread fills this while the UI thread may be stopping the take. Before the line is up it
            // is all there is: somebody who presses Record talks at once.
            pending.Write(pcm16.Span);
            if (ws is null || pending.Length < ChunkBytes)
                return;
        }

        await sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendPendingAsync(ws, andCommit: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            sendLock.Release();
        }
    }

    /// <summary>
    /// With <see cref="sendLock"/> held, and for all of it: what has piled up while connecting is many chunks, and the
    /// next packet must not get in between them.
    /// </summary>
    private async Task SendPendingAsync(ClientWebSocket ws, bool andCommit, CancellationToken cancellationToken)
    {
        byte[] ready;
        int whole;
        lock (pendingGate)
        {
            ready = pending.ToArray();
            whole = ready.Length / ChunkBytes * ChunkBytes;

            pending.SetLength(0);
            if (!andCommit)
                pending.Write(ready, whole, ready.Length - whole);
        }

        for (var offset = 0; offset < whole; offset += ChunkBytes)
            await SendChunkAsync(ws, ready.AsMemory(offset, ChunkBytes), commit: false, cancellationToken).ConfigureAwait(false);

        if (!andCommit)
            return;

        lastWords?.AreAskedFor();
        await SendChunkAsync(ws, ready.AsMemory(whole), commit: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        stopped.Cancel();

        var ws = Interlocked.Exchange(ref socket, null);
        if (ws is null)
            return;

        bool isBehind;
        lock (pendingGate)
            isBehind = pending.Length >= Backlog || Stopwatch.GetTimestamp() < caughtUpAt;

        // An answer that takes longer than it should has something in front of it, too.
        var last = lastWords = new LastWords(isBehind, ListenAfterTheStop);

        try
        {
            if (ws.State == WebSocketState.Open)
            {
                // Flush the tail and ask the server to commit whatever is left. Not forever: on a line that has
                // stalled a packet from before may still hold the lock.
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    limit.CancelAfter(SendWithin);
                    try
                    {
                        await sendLock.WaitAsync(limit.Token).ConfigureAwait(false);
                        try
                        {
                            await SendPendingAsync(ws, andCommit: true, limit.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            sendLock.Release();
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new TimeoutException(EndIsMissing);
                    }
                }

                var stoppedAt = Stopwatch.GetTimestamp();

                if (await ArrivesAsync(last.First, AnswerWithin, cancellationToken).ConfigureAwait(false))
                {
                    var rest = ListenAfterTheStop - Stopwatch.GetElapsedTime(stoppedAt);
                    if (!last.IsBehind)
                        await ArrivesAsync(last.All, ListenFor ?? (rest > ListenBehindTheFirst ? rest : ListenBehindTheFirst), cancellationToken).ConfigureAwait(false);
                    else if (!await GoesQuietAsync(last, isBehind ? QuietMeansDone : QuietAfterALateAnswer, cancellationToken).ConfigureAwait(false))
                        Fail(new TimeoutException(EndIsMissing));
                }
                else if (!cancellationToken.IsCancellationRequested)
                {
                    // Everything committed before is in the buffer. Whoever sends it on has to know that it has no end.
                    Fail(new TimeoutException(EndIsMissing));
                }

                await SayGoodbyeAsync(ws).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex);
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

    private void Fail(Exception ex)
    {
        if (Interlocked.Exchange(ref failures, 1) == 0)
            Failed?.Invoke(ex);
    }

    /// <summary>False when it was still going on after the longest that anybody can be asked to wait.</summary>
    private async Task<bool> GoesQuietAsync(LastWords last, TimeSpan quiet, CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        while (!last.All.IsCompleted && !cancellationToken.IsCancellationRequested)
        {
            var left = quiet - last.Quiet;
            if (left <= TimeSpan.Zero)
                return true;
            var most = ListenAtMost - Stopwatch.GetElapsedTime(startedAt);
            if (most <= TimeSpan.Zero)
                return false;

            await ArrivesAsync(last.All, left < most ? left : most, cancellationToken).ConfigureAwait(false);
        }

        return true;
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
    /// Says that this is the end and does not wait for the reply. The server sends no more words after it, and
    /// now and then it just hangs up, which made a failure of a take that was complete.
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
        if (ws.State != WebSocketState.Open)
            return;

        // One chunk at a time gets here, see sendLock.
        var payload = Chunk(pcm16.Span, commit, library);
        library = null;

        try
        {
            await ws.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException(LineIsGone, ex);
        }
    }

    internal static byte[] Chunk(ReadOnlySpan<byte> pcm16, bool commit, IReadOnlyList<string>? library) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        message_type = "input_audio_chunk",
        audio_base_64 = Convert.ToBase64String(pcm16),
        commit,
        sample_rate = Audio.PcmFormat.SampleRate,
        keyterm_library = library,
    }, AsSmallAsPossible);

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
                {
                    if (!IsComplete)
                        Fail(new IOException("ElevenLabs ended the session"));
                    break;
                }

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;

                var json = Encoding.UTF8.GetString(message.ToArray());
                message.SetLength(0);
                Handle(json);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            // What .NET has to say about it is "Aborted".
            if (!IsComplete)
                Fail(new IOException(LineIsGone, ex));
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
                lastWords?.IsStillAtIt();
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
                    Fail(new InvalidOperationException(ElevenLabsError.FromSession(message.Type, message.Error)));
                break;
        }
    }

    /// <summary>
    /// The server answers the commit at the stop with a segment, an empty one when there was nothing left to
    /// say. A pause just before the stop makes it commit on its own as well, and that one arrives first: taken
    /// for the answer, it would cut off what was said after the pause.
    /// </summary>
    internal sealed class LastWords(bool isBehind, TimeSpan inTime)
    {
        private readonly long since = Stopwatch.GetTimestamp();
        private long heardAt = Stopwatch.GetTimestamp();
        private volatile bool isBehind = isBehind;
        private volatile bool askedFor;

        /// <summary>More than the two may come, so the second one is not the end. Certain once the first is there.</summary>
        public bool IsBehind => isBehind;

        public TimeSpan Quiet => Stopwatch.GetElapsedTime(Interlocked.Read(ref heardAt));

        public void IsStillAtIt() => Interlocked.Exchange(ref heardAt, Stopwatch.GetTimestamp());

        /// <summary>
        /// The commit goes out now. On a slow line that is long after the stop, and what came until then answers
        /// nothing.
        /// </summary>
        public void AreAskedFor()
        {
            IsStillAtIt();
            askedFor = true;
        }

        private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource all = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task First => first.Task;

        /// <summary>Only when it is certain. One segment with words in it can be either of the two.</summary>
        public Task All => all.Task;

        public void Heard(string? text)
        {
            IsStillAtIt();
            if (!askedFor)
                return;

            if (!first.Task.IsCompleted && Stopwatch.GetElapsedTime(since) > inTime)
                isBehind = true;

            // An empty one is the answer itself, whatever was in front of it.
            if (string.IsNullOrWhiteSpace(text) || (!first.TrySetResult() && !isBehind))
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
