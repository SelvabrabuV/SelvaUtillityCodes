using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace TreeckoRemote.Agent.Server;

/// <summary>
/// Single writer for a WebSocket (SendAsync is not safe to call concurrently).
/// Control messages always go first. Video frames go through a tiny bounded slot: when the
/// link cannot keep up, frames are dropped (never queued) and a key frame is requested so
/// the decoder recovers without accumulating delay.
/// </summary>
public sealed class WsOutbox : IAsyncDisposable
{
    private const int MaxVideoQueued = 2;
    private readonly WebSocket _ws;
    private readonly ConcurrentQueue<string> _text = new();
    private readonly ConcurrentQueue<byte[]> _video = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private bool _waitingForKeyFrame;

    public WsOutbox(WebSocket ws)
    {
        _ws = ws;
        _loop = Task.Run(SendLoop);
    }

    public long DroppedVideoFrames { get; private set; }

    /// <summary>Raised when frames were dropped and the stream needs a key frame.</summary>
    public event Action? KeyFrameNeeded;

    public void SendText(string json)
    {
        if (_text.Count > 2000) return; // client is not reading; give up quietly
        _text.Enqueue(json);
        _signal.Release();
    }

    public void SendVideo(byte[] packet, bool isKeyFrame)
    {
        if (_waitingForKeyFrame && !isKeyFrame) { DroppedVideoFrames++; return; }
        if (_video.Count >= MaxVideoQueued)
        {
            // Throw away everything queued; send nothing until the next key frame.
            while (_video.TryDequeue(out _)) DroppedVideoFrames++;
            DroppedVideoFrames++;
            _waitingForKeyFrame = true;
            KeyFrameNeeded?.Invoke();
            return;
        }
        _waitingForKeyFrame = false;
        _video.Enqueue(packet);
        _signal.Release();
    }

    private async Task SendLoop()
    {
        var ct = _cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _signal.WaitAsync(ct).ConfigureAwait(false);
                while (_text.TryDequeue(out var t))
                    await _ws.SendAsync(Encoding.UTF8.GetBytes(t), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                if (_video.TryDequeue(out var v))
                    await _ws.SendAsync(v, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Gives queued control messages (e.g. "session-ended") a moment to go out.</summary>
    public async Task FlushAsync(TimeSpan max)
    {
        var deadline = DateTime.UtcNow + max;
        while (!_text.IsEmpty && DateTime.UtcNow < deadline && _ws.State == WebSocketState.Open) await Task.Delay(20).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { await _loop.ConfigureAwait(false); } catch { }
        _cts.Dispose();
        _signal.Dispose();
    }
}
