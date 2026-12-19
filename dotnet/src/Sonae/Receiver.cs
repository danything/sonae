using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// 受信 (docs/design.md の 2 章)。1 つのプロセスで受信も配信もする (Wolfx の「不要な重複接続を避ける」と
/// P2P の「IP ごとに 2 接続まで」を守るため、レプリカは 1 つ)
/// </summary>
public sealed class Receiver(Store store, Broker broker, Settings settings, IHttpClientFactory http) : ISourceContext
{
    public static readonly IReadOnlyDictionary<string, string> SourceLabel = new Dictionary<string, string>
    {
        ["jma"] = "気象庁 防災情報 XML",
        ["jma-weather"] = "気象庁 防災情報 XML (気象)",
        ["p2p"] = "P2P地震情報",
        ["wolfx"] = "Wolfx Project",
        ["axis"] = "AXIS (プリオリス)",
        ["usgs"] = "USGS (米国地質調査所)",
        ["emsc"] = "EMSC (欧州地中海地震センター)",
        ["geonet"] = "GeoNet (ニュージーランド)",
        ["cwa"] = "中央氣象署 (台湾)",
        ["ptwc"] = "PTWC (米国 太平洋津波警報センター)",
        ["jma-bosai"] = "気象庁ホームページ (国際津波)",
        ["jma-bosai-eqvol"] = "気象庁ホームページ (津波と噴火警報・噴火速報。地震火山 XML の予備)",
        ["jma-bosai-weather"] = "気象庁ホームページ (警報・注意報と気象防災速報。気象 XML の予備)",
        ["trem"] = "ExpTech TREM (台湾の観測点の揺れ・非公式)",
        ["seisjs"] = "Wolfx SeisJS (有志の観測点の揺れ・非公式)",
        ["msil"] = "海しる (海上保安庁。海底地殻変動観測点・海域火山・海上保安部署・潮汐推算)",
        ["roads"] = "国土交通省 (災害時の通行止め)",
        ["youtube"] = "YouTube Data API (ライブカメラの配信の確かめ)",
    };

    readonly List<ISource> sources = [];
    readonly List<SourceStatus> off = [];
    CancellationTokenSource? running;

    public void Emit(Incoming m)
    {
        foreach (var e in store.Ingest(m)) broker.Publish(e);
    }

    public bool Seen(string source, string key) => store.Seen(source, key);

    public void OnStatus(SourceStatus s)
    {
        var why = s.State == "retrying" && s.LastError is { Length: > 0 } err ? $" ({err})" : "";
        Console.WriteLine($"[{s.Id}] {s.State}{why}");
    }

    public List<SourceStatus> Statuses()
    {
        lock (sources) return [.. sources.Select(s => s.Status()), .. off];
    }

    bool IsOff(string name) => settings.Env(name)?.Trim().ToLowerInvariant() == "off";

    /// <summary>情報源を起こすか、切ってあれば状態 off を並べてログに出す</summary>
    void Add(ISource? s, string id, string reason, string log)
    {
        if (s is not null)
        {
            sources.Add(s);
            return;
        }
        off.Add(new SourceStatus { Id = id, State = "off", Reason = reason, Since = Time.NowIso() });
        Console.WriteLine($"[{id}] {log}");
    }

    public void Start()
    {
        if (running is not null) return;
        running = new CancellationTokenSource();
        var client = http.CreateClient("source");
        var jma = Jma.JmaSource(this, new JmaOptions { Http = client });
        var weather = Jma.JmaWeatherSource(this, new JmaOptions { Http = client });
        lock (sources)
        {
            sources.AddRange([
                jma,
                weather,
                new P2pSource(this, new P2pOptions { Http = client }),
                new WolfxSource(this),
                Usgs.Source(this, client),
                Ptwc.Source(this, client),
                new EmscSource(this),
                BosaiTsunami.Source(this, client),
                Geonet.Source(this, client),
            ]);
            // 台湾の中央氣象署は授権碼が要る。無ければ作らない (docs/cwa.md)
            Add(Cwa.Source(this, client, settings.Env("CWA_API_KEY")), "cwa", "授権碼がありません",
                "授権碼 (CWA_API_KEY) が無いので、中央氣象署の受信は切ってあります");
        }
        var stop = running.Token;
        foreach (var s in sources)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await s.RunAsync(stop);
                }
                catch (Exception err) when (!stop.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"[{s.Id}] 受信が止まりました: {err.Message}");
                }
            }, CancellationToken.None);
        }
        // 古い原文を捨てる (1 時間ごと)
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            try
            {
                while (await timer.WaitForNextTickAsync(stop))
                {
                    try
                    {
                        store.Prune();
                    }
                    catch (Exception err)
                    {
                        Console.WriteLine($"[store] 古い原文を捨てられませんでした: {err.Message}");
                    }
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
        // 並べるのは実際に起こした情報源 (切ってあるものは上で別に出している)
        Console.WriteLine($"[receiver] {string.Join('・', sources.Select(s => SourceLabel.GetValueOrDefault(s.Id, s.Id)))} の受信を始めました");
    }

    /// <summary>受信のループを止める (止めないと入れ替えが遅れる)</summary>
    public void Stop()
    {
        running?.Cancel();
        running = null;
    }
}
