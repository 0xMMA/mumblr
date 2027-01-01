using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Mumblr.Core.Tests;

/// <summary>
/// A local stand-in for the ElevenLabs endpoints. Lets the tests assert what actually goes over
/// the wire - form fields, query parameters and websocket frames - instead of only unit testing
/// the URL builder.
/// </summary>
public sealed class FakeElevenLabsServer : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly TaskCompletionSource closing = new();

    private FakeElevenLabsServer(WebApplication app, string baseUrl)
    {
        this.app = app;
        BaseUrl = baseUrl;
    }

    public string BaseUrl { get; }

    /// <summary>Every client message received on the websocket, in order.</summary>
    public List<JsonElement> RealtimeMessages { get; } = [];

    public string? RealtimeQuery { get; private set; }

    public string? ApiKeyHeader { get; private set; }

    /// <summary>Form fields of the last batch request; the audio arrives in <see cref="UploadedWav"/>.</summary>
    public Dictionary<string, List<string>> BatchForm { get; } = [];

    public byte[] UploadedWav { get; private set; } = [];

    /// <summary>What the batch endpoint answers with.</summary>
    public string BatchResponse { get; set; } = """{"language_code":"deu","text":"hallo aus dem Test"}""";

    public int BatchStatusCode { get; set; } = 200;

    /// <summary>Messages the websocket sends back once the first audio chunk arrives.</summary>
    public List<string> RealtimeReplies { get; set; } =
    [
        """{"message_type":"partial_transcript","text":"halb"}""",
        """{"message_type":"committed_transcript","text":"fertiger Satz"}""",
    ];

    /// <summary>
    /// Messages it sends once it is told to commit, each a moment after the one before. The real one always
    /// answers, with an empty segment when there is nothing left.
    /// </summary>
    public List<string> CommitReplies { get; set; } = ["""{"message_type":"committed_transcript","text":""}"""];

    /// <summary>Before the first of them, and between one and the next.</summary>
    public TimeSpan ThinksFor { get; set; }

    public TimeSpan CommitPause { get; set; } = TimeSpan.FromMilliseconds(10);

    /// <summary>Ends the session as soon as it has sent what it has to say to the commit.</summary>
    public bool EndsAtCommit { get; set; }

    /// <summary>Drops the line at the goodbye instead of returning it, as the real one does now and then.</summary>
    public bool HangsUp { get; set; }

    /// <summary>Takes the call and then neither reads nor answers: a line that has stalled.</summary>
    public bool Stalls { get; set; }

    public static async Task<FakeElevenLabsServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRouting();

        var app = builder.Build();
        FakeElevenLabsServer? server = null;

        app.UseWebSockets();

        app.MapPost("/v1/speech-to-text", async (HttpContext context) =>
        {
            var current = server!;
            current.ApiKeyHeader = context.Request.Headers["xi-api-key"];

            var form = await context.Request.ReadFormAsync();
            foreach (var field in form)
            {
                current.BatchForm[field.Key] = field.Value.Select(v => v ?? string.Empty).ToList();
            }

            var file = form.Files["file"];
            if (file is not null)
            {
                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer);
                current.UploadedWav = buffer.ToArray();
            }

            context.Response.StatusCode = current.BatchStatusCode;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(current.BatchResponse);
        });

        app.Map("/v1/speech-to-text/realtime", async (HttpContext context) =>
        {
            var current = server!;
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }

            current.RealtimeQuery = context.Request.QueryString.Value;
            current.ApiKeyHeader = context.Request.Headers["xi-api-key"];

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            await Send(socket, """{"message_type":"session_started","session_id":"test"}""");

            if (current.Stalls)
            {
                // Not until the client hangs up: with the line full of what nobody reads, that does not get here.
                await current.closing.Task;
                context.Abort();
                return;
            }

            var buffer = new byte[64 * 1024];
            var replied = false;
            var message = new MemoryStream();

            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (current.HangsUp)
                        context.Abort();
                    else
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    break;
                }

                // A list of ten thousand terms does not come in one piece.
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;

                var json = Encoding.UTF8.GetString(message.ToArray());
                message.SetLength(0);
                current.RealtimeMessages.Add(JsonDocument.Parse(json).RootElement.Clone());

                if (current.RealtimeMessages[^1].GetProperty("commit").GetBoolean())
                {
                    await Task.Delay(current.ThinksFor);
                    foreach (var reply in current.CommitReplies)
                    {
                        await Send(socket, reply);
                        if (!current.EndsAtCommit)
                            await Task.Delay(current.CommitPause);
                    }

                    if (current.EndsAtCommit)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "session_time_limit", CancellationToken.None);
                        break;
                    }
                }

                if (replied)
                    continue;

                replied = true;
                foreach (var reply in current.RealtimeReplies)
                    await Send(socket, reply);
            }
        });

        await app.StartAsync();

        var url = app.Urls.First();
        server = new FakeElevenLabsServer(app, url);
        return server;
    }

    private static Task Send(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        closing.TrySetResult();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
