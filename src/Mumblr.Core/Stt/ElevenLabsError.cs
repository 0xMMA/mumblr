using System.Text.Json;

namespace Mumblr.Core.Stt;

/// <summary>What ElevenLabs answers when it does not transcribe, in words for the person who was talking.</summary>
internal static class ElevenLabsError
{
    /// <summary>The one everybody meets sooner or later, and the one with an obvious way out.</summary>
    public const string CreditsUsedUp = "Your ElevenLabs credits are used up";

    private const string QuotaExceeded = "quota_exceeded";

    /// <summary>An error message in a realtime session.</summary>
    public static string FromSession(string type, string error) =>
        type == QuotaExceeded ? CreditsUsedUp : $"ElevenLabs realtime error ({type}): {error}";

    /// <summary>An answer to a request that is not a success.</summary>
    public static string FromResponse(int status, string body) =>
        body.Contains(QuotaExceeded, StringComparison.Ordinal)
            ? CreditsUsedUp
            : $"ElevenLabs speech-to-text failed ({status}): {Truncate(Message(body) ?? body)}";

    /// <summary>The sentence out of the JSON around it, where there is one.</summary>
    private static string? Message(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("detail", out var detail)
                ? detail.ValueKind == JsonValueKind.String ? detail.GetString()
                    : detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                        ? message.GetString()
                        : null
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string value) => value.Length <= 400 ? value : value[..400] + "...";
}
