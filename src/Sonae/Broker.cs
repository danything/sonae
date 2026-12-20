using Sonae.Model;

namespace Sonae;

/// <summary>受けて DB に入れたイベントを、購読しているもの (SSE・Web Push・Webhook・VOICEVOX) に配る (1 プロセスの中だけ)</summary>
public sealed class Broker(ILogger<Broker>? log = null)
{
    readonly Lock sync = new();
    Action<SonaeEvent>[] listeners = [];

    public Action Subscribe(Action<SonaeEvent> fn)
    {
        lock (sync) listeners = [.. listeners, fn];
        return () =>
        {
            lock (sync) listeners = [.. listeners.Where(l => l != fn)];
        };
    }

    public void Publish(SonaeEvent e)
    {
        foreach (var fn in listeners)
        {
            try
            {
                fn(e);
            }
            catch (Exception err)
            {
                log?.LogWarning("[broker] 配れませんでした: {Error}", err.Message);
            }
        }
    }

    public int Size => listeners.Length;
}
