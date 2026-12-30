namespace Mumblr.Core.Stt;

public enum SttMode
{
    /// <summary>One POST at stop. Up to 1000 keyterms.</summary>
    Batch,

    /// <summary>WebSocket streaming. Committed segments append as you speak, up to 100 keyterms.</summary>
    Realtime,
}
