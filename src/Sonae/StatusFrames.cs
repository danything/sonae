using Sonae.Model;

namespace Sonae;

/// <summary>SSE で送る状況。All は 30 秒ごと (情報源と中継の源)、Relay は中継の源だけ、Site は公開モードの切り替えと情報源</summary>
public sealed record StatusSet(string All, string Relay, string Site);

/// <summary>
/// どの接続にも同じ状況を送るので、作った文字を使い回す。作り直すのは、管理画面で切り替えたとき・中継の源の様子が変わったときと、
/// 1 秒たったとき (接続ごとに 30 秒の区切りがずれるため)
/// </summary>
public sealed class StatusFrames(Receiver receiver, Relay relay, SiteControls controls, TimeProvider time)
{
    readonly Lock gate = new();
    (long At, long Site, int Relay, StatusSet Frames)? last;

    public StatusSet Now
    {
        get
        {
            lock (gate)
            {
                // 中身より先に番号を読む (作る間に変わったら、次に作り直すだけ)
                var (site, rev) = (controls.Now.Rev, relay.Rev);
                if (last is { } l && l.Site == site && l.Relay == rev && time.GetElapsedTime(l.At) < TimeSpan.FromSeconds(1)) return l.Frames;
                var status = Sse.Frame(Json.Write(receiver.Statuses()), "status");
                var relays = Sse.Frame(Json.Write(relay.Statuses()), "relay");
                var made = new StatusSet(status + relays, relays, Sse.Frame(controls.ViewJson, "site") + status);
                last = (time.GetTimestamp(), site, rev, made);
                return made;
            }
        }
    }
}
