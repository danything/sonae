using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// 受信 (docs/design.md の 2 章)。1 つのプロセスで受信も配信もする (Wolfx の「不要な重複接続を避ける」と
/// P2P の「IP ごとに 2 接続まで」を守るため、レプリカは 1 つ)
/// </summary>
public sealed class Receiver(Database db, Store store, Broker broker, Settings settings, IHttpClientFactory http, Notifiers notifiers, Speech speech, UserSettings shared, SiteControls controls) : ISourceContext, IHostedService
{
    /// <summary>台湾の観測点のいまの揺れ (TREM-RTS)。メモリだけに持ち、開いている画面に配る (DB にも Broker にも入れない。docs/design.md の 2.9)</summary>
    public RtsBoard Rts { get; } = new();
    /// <summary>SeisJS の観測点のいまの揺れ。観測点ごとに約 1 秒ごとに来るので、見た目が変わらなければ 5 秒に 1 回だけ配る (2.10)</summary>
    public RtsBoard Seis { get; } = new(null, new RtsEvents("seis-stations", "seis"), 5_000);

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

    /// <summary>切ってある情報源 (feeds の鍵で守る)</summary>
    readonly List<SourceStatus> off = [];
    CancellationTokenSource? running;
    /// <summary>情報源ごとの受信。Stop は動かしている間だけある (管理画面で止めたら切り、再開したら前のループが終わってから起こす)</summary>
    sealed class Feed(ISource source)
    {
        public ISource Source { get; } = source;
        public CancellationTokenSource? Stop { get; set; }
        public Task Loop { get; set; } = Task.CompletedTask;
    }
    readonly List<Feed> feeds = [];
    /// <summary>受信のループ (情報源・潮位の遅れの測り・古いものを捨てる時計)。止めるときに終わりを待つ</summary>
    readonly List<Task> loops = [];
    /// <summary>Web Push・Webhook で知らせるのを止め、送っている途中のもの (控えを DB に書く) の終わりを待つ</summary>
    Func<Task>? unnotify;

    /// <summary>番号を振ってから配り終えるまで持つ。受ける側は送り終えるのを待たないので、遅い接続があってもほかの情報源は待たない</summary>
    readonly Lock emitting = new();

    public void Emit(Incoming m)
    {
        if (settings.Public) m = m with { Items = [.. m.Items.Where(PublicMode.Accepts)] };
        // 番号の順に配る (SSE は番号で重複を除くので、後の番号が先に届くと、前のものが落ちて埋め直しでも戻らない)
        lock (emitting)
            foreach (var e in store.Ingest(m))
                if (controls.Shows(e)) broker.Publish(settings.Public ? PublicMode.Slim(e) : e);
    }

    public bool Seen(string source, string key) => store.Seen(source, key);

    public void OnStatus(SourceStatus s)
    {
        var why = s.State == "retrying" && s.LastError is { Length: > 0 } err ? $" ({err})" : "";
        Console.WriteLine($"[{s.Id}] {s.State}{why}");
    }

    public List<SourceStatus> Statuses()
    {
        lock (feeds) return [.. feeds.Select(f => f.Source).Select(s => controls.Receives(s.Id) ? s.Status() : s.Status() with { State = "off", Reason = "運営者が止めています", LastError = null }), .. off];
    }

    /// <summary>情報源の受信を始め、管理画面で切り替えたら合わせる</summary>
    internal void Watch(IEnumerable<ISource> list, CancellationToken stop)
    {
        lock (feeds) feeds.AddRange(list.Select(s => new Feed(s)));
        controls.Changed += () => Apply(stop);
        Apply(stop);
    }

    /// <summary>情報源の受信を、管理画面の切り替えに合わせる (止めたものは切り、再開したものはつなぐ)</summary>
    void Apply(CancellationToken stop)
    {
        lock (feeds)
            foreach (var f in feeds)
            {
                var on = controls.Receives(f.Source.Id);
                if (on == f.Stop is not null || stop.IsCancellationRequested) continue;
                if (f.Stop is { } was)
                {
                    f.Stop = null;
                    was.Cancel();
                    continue;
                }
                f.Stop = CancellationTokenSource.CreateLinkedTokenSource(stop);
                f.Loop = Run(f.Loop, f.Source, f.Stop);
            }
    }

    /// <summary>情報源の受信が例外 (DB に書けないなど) で止まったとき、起こし直すまでの長さ</summary>
    internal double RestartMs { get; set; } = 60_000;

    Task Run(Task before, ISource s, CancellationTokenSource life) => Task.Run(async () =>
    {
        await before;
        while (true)
        {
            try
            {
                await s.RunAsync(life.Token);
                return;
            }
            catch (Exception err)
            {
                if (life.IsCancellationRequested) return;
                Console.Error.WriteLine($"[{s.Id}] 受信が止まったので、少し待って起こし直します: {err.Message}");
            }
            await Fetching.Sleep(RestartMs, life.Token);
        }
    }, CancellationToken.None);

    bool IsOff(string name) => settings.Env(name)?.Trim().ToLowerInvariant() == "off";

    /// <summary>情報源を起こすか、切ってあれば状態 off を並べてログに出す</summary>
    void Add(List<ISource> sources, ISource? s, string id, string reason, string log)
    {
        if (settings.Public && PublicMode.Skips(id)) return;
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
        // 転送を追わない (海しる・国土交通省は転送を自分で扱う)
        var manual = http.CreateClient("feed");
        var jma = Jma.JmaSource(this, new JmaOptions { Http = client });
        var weather = Jma.JmaWeatherSource(this, new JmaOptions { Http = client });
        List<ISource> sources;
        lock (feeds)
        {
            sources = [
                jma,
                // 地震火山の XML が取れない間だけ、気象庁ホームページの津波と火山の JSON を取る予備 (docs/design.md の 2.1)
                BosaiEqvol.Source(this, new BosaiOptions { Primary = jma.Status, Http = client }),
                weather,
                // 気象 XML が取れない間だけ、気象庁ホームページの JSON を取る予備 (docs/design.md の 2.8)
                BosaiWeather.Source(this, new BosaiOptions { Primary = weather.Status, Http = client }),
                // 同じ IP の公開用に席を譲る。家族用は、断られ続けたら 2 分半〜5 分空ける (つながらない間は Wolfx と気象庁の XML で足りる)
                new P2pSource(this, new P2pOptions { Http = client, Backoff = new Backoff(max: settings.Public ? 30_000 : 300_000, spread: 0.5) }),
                new WolfxSource(this),
                Usgs.Source(this, client),
                Ptwc.Source(this, client),
                new EmscSource(this),
                BosaiTsunami.Source(this, client),
                Geonet.Source(this, client),
            ];
            // 台湾の観測点の揺れ。受けたものは Rts に入れるだけ (通知には届かない)。公開モードでは受けない (PublicMode)。
            // 非商用の条件のデータなので、同意の無いまま商用で立てるときは SONAE_TREM=off で切る (docs/design.md の 2.9)
            Add(sources, IsOff("SONAE_TREM") ? null : new TremSource(Rts, new TremOptions { Http = client, OnStatus = OnStatus }),
                "trem", "SONAE_TREM=off で切ってあります", "SONAE_TREM=off なので、TREM の受信は切ってあります");
            // 有志の観測点の揺れ (Wolfx SeisJS)。帯域を多く使う (観測点 1 か所あたり 1 日 110 MB ほど) ので切れるようにしておく
            Add(sources, IsOff("SONAE_SEISJS") ? null : new SeisSource(Seis, new SeisOptions { OnStatus = OnStatus }),
                "seisjs", "SONAE_SEISJS=off で切ってあります", "SONAE_SEISJS=off なので、SeisJS の受信は切ってあります");
            // 台湾の中央氣象署は授権碼が要る。無ければ作らない (docs/cwa.md)
            Add(sources, Cwa.Source(this, client, settings.Env("CWA_API_KEY")), "cwa", "授権碼がありません",
                "授権碼 (CWA_API_KEY) が無いので、中央氣象署の受信は切ってあります");
            // AXIS は家庭ごとに登録したトークンが要る。月末に替わるトークンは DB の設定に覚える (docs/design.md の 2.1)
            Add(sources, Axis.Source(this, Axis.TokenFrom(settings.Env("AXIS_TOKEN")), new DbAxisTokenStore(db), new AxisOptions { Http = client }),
                "axis", "トークンがありません", "AXIS のトークン (AXIS_TOKEN) が無いので、AXIS の受信は切ってあります");
            // 海しるの点の層。キーが無ければ層を出さないだけ。取ったものは layer_cache に置くだけ (docs/design.md の 2.11)
            Add(sources, Msil.Source(db, Msil.Key(settings.Env), new MsilOptions { Http = manual, OnStatus = OnStatus }),
                "msil", "API のキーがありません", "海しるの API のキー (MSIL_API_KEY) が無いので、海しるの層は出しません");
            // YouTube のライブカメラのいまの配信を確かめる。キーが無ければ地図の中で再生しないだけ (docs/design.md の 2.13)
            Add(sources, YoutubeSource.Create(settings.Env("YOUTUBE_API_KEY")?.Trim() is { Length: > 0 } yk ? yk : null, new YoutubeOptions { Http = client, OnStatus = OnStatus }),
                "youtube", "API のキーがありません",
                "YouTube Data API のキー (YOUTUBE_API_KEY) が無いので、ライブカメラは地図の中で再生せず、リンクだけを出します");
            // 災害時の通行止め。URL は道路局のページから自動で見つけ、SONAE_ROAD_GEOJSON に登録したものと合わせる (docs/design.md の 2.12)
            var road = Roads.Urls(settings.Env("SONAE_ROAD_GEOJSON"));
            foreach (var r in road.Rejected) Console.WriteLine($"[roads] {r.Url} は使いません ({r.Why})");
            var discover = RoadDiscover.On(settings.Env("SONAE_ROAD_DISCOVER"));
            if (!discover) Console.WriteLine("[roads] SONAE_ROAD_DISCOVER=off なので、災害を自動では見つけません");
            if (RoadSource.Create(db, road.Urls, new RoadOptions { Http = manual, OnStatus = OnStatus, Discover = discover }) is { } roads)
                sources.Add(roads);
            else
                off.Add(new SourceStatus
                {
                    Id = "roads",
                    State = "off",
                    Reason = "SONAE_ROAD_DISCOVER=off で切ってあり、URL も登録されていません",
                    Since = Time.NowIso(),
                });
        }
        var stop = running.Token;
        // 潮位観測情報の遅れを、津波・大きな地震・波浪警報の間だけ測る。情報源ではないので受信の状態には並べない
        if (IsOff("SONAE_TIDE_PROBE"))
            Console.WriteLine("[tide-probe] SONAE_TIDE_PROBE=off なので、潮位観測情報の遅れは測りません");
        else
            loops.Add(Task.Run(async () =>
            {
                try
                {
                    await new TideProbe(db, new TideProbeOptions
                    {
                        Http = client,
                        State = () => new ProbeState(
                            store.Tsunamis(20),
                            store.QuakesSince(Time.Iso(Time.NowMs() - (long)TideProbe.QuakeWindowMs)),
                            store.CurrentWarnings()),
                    }).RunAsync(stop);
                }
                catch (Exception err) when (!stop.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"[tide-probe] 測るのが止まりました: {err.Message}");
                }
            }, CancellationToken.None));
        Watch(sources, stop);
        StartNotify();
        // 古い原文と、Web Push・Webhook の送った控えと、使わなくなった人の設定を捨てる (起動したときと 1 時間ごと)
        loops.Add(Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            try
            {
                // 起動したときにも 1 度 (止まっている間に期限の過ぎたお出かけ先を残さない)
                do
                {
                    try
                    {
                        store.Prune();
                        notifiers.Prune();
                        shared.Prune();
                    }
                    catch (Exception err)
                    {
                        Console.WriteLine($"[store] 古い原文を捨てられませんでした: {err.Message}");
                    }
                } while (await timer.WaitForNextTickAsync(stop));
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None));
        // 並べるのは実際に起こした情報源 (切ってあるものは上で別に出している)
        Console.WriteLine($"[receiver] {string.Join('・', sources.Select(s => SourceLabel.GetValueOrDefault(s.Id, s.Id)))} の受信を始めました");
    }

    /// <summary>受けたものを知らせ始める</summary>
    internal void StartNotify()
    {
        // Web Push (鍵が無ければ何もしない) と Webhook (Discord・Slack など。公開モードは登録の道が無い)
        var unpush = notifiers.Start(broker);
        // 読み上げの音を前もって作る (VOICEVOX が無ければ何もしない)
        var voice = speech.Voice;
        var unvoice = voice is null ? null : broker.Subscribe(voice.Handle);
        unnotify = () =>
        {
            unvoice?.Invoke();
            return unpush();
        };
    }

    /// <summary>起こすのは ApplicationStarted (App.cs)。ここでは何もしない</summary>
    Task IHostedService.StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>止める合図だけを出す (ApplicationStopping。止めないと入れ替えが遅れるので、すぐ出す)</summary>
    public void Stop() => running?.Cancel();

    /// <summary>
    /// 受信を止め終える。ホストは止めた後に DB を閉じるので、DB に書くものはここで書き終える:
    /// 1. 情報源のループに止める合図を出し、終わりを待つ (受けたものを書き終え、知らせる側に渡し終える)
    /// 2. 読み上げ・Web Push・Webhook で知らせるのを止め、送っている途中のものが控えを書き終えるのを待つ
    /// 待つのはホストの止める時間 (SHUTDOWN_TIMEOUT) まで
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (running is not { } r) return;
        running = null;
        await r.CancelAsync();
        // ループは止める合図で投げて終わることがあるので、投げたものは見ない
        Task[] ending;
        lock (feeds) ending = [.. loops, .. feeds.Select(f => f.Loop)];
        await Task.WhenAll(ending).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        loops.Clear();
        if (unnotify is { } unsubscribe)
        {
            unnotify = null;
            await unsubscribe().WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        // 待ちきれなかったときは、まだ動くループが合図を読むかもしれないので捨てない
        if (cancellationToken.IsCancellationRequested)
            Console.Error.WriteLine("[receiver] 止める時間のうちに、受信と通知が終わりきりませんでした");
        else r.Dispose();
    }
}
