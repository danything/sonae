using System.Net;
using Sonae.Model;
using static Sonae.Tests.PushKit;

namespace Sonae.Tests;

/// <summary>Web Push の送り手と判定 (判定の細かい所は NotifyGoldenTests が golden と比べる)</summary>
[TestClass]
public sealed class PushTests
{
    public TestContext TestContext { get; set; } = null!;

    static PushPrefs Prefs(PushPrefs? p = null) => p ?? PushPrefs.Default;

    static Plan PlanOf(Notice n, PushPrefs p, Sent? prev) => Notify.Decide(n, p, prev, SentLog.DigestOf(n));

    static Sent SentOf(Notice n) => new(n.Level, SentLog.DigestOf(n));

    static Notice NoticeOf(SonaeEvent e) => Notify.NoticeOf(e, Now) ?? throw new InvalidOperationException("通知が無い");

    static List<Sent> Log(TempDb kit) =>
        kit.Db.Use(c => Sql.Rows(c, "SELECT level, digest FROM push_log", r => new Sent(r.GetInt64(0), r.GetString(1))));

    [TestMethod]
    public void 初めては鳴らし同じ中身は送らず重さが上がれば鳴らし直しほかは黙って置き換える()
    {
        var p = Prefs();
        var first = NoticeOf(Quake());
        Assert.AreEqual(new Plan(true, true), PlanOf(first, p, null));
        Assert.AreEqual(Plan.No, PlanOf(first, p, SentOf(first)));
        var up = NoticeOf(Quake(q => q with { MaxInt = "5+" }));
        Assert.AreEqual(new Plan(true, true), PlanOf(up, p, SentOf(first)));
        var same = NoticeOf(Quake(q => q with { Magnitude = 5.3 }));
        Assert.AreEqual(new Plan(true, false), PlanOf(same, p, SentOf(first)));
    }

    [TestMethod]
    public void 緊急地震速報は報ごとにMが変わっても送り直さず警報の地域が増えたら置き換える()
    {
        var p = Prefs();
        var first = NoticeOf(Eew());
        var sent = SentOf(first);
        Assert.AreEqual(Plan.No, PlanOf(NoticeOf(Eew(e => e with { Serial = 2, Magnitude = 5.2 })), p, sent));
        var warn = NoticeOf(Eew(e => e with { Serial = 3, Kind = "warning", WarnAreas = ["茨城県南部"] }));
        Assert.AreEqual(new Plan(true, true), PlanOf(warn, p, sent));
        var warned = SentOf(warn);
        var more = NoticeOf(Eew(e => e with { Serial = 4, Kind = "warning", WarnAreas = ["茨城県南部", "千葉県北西部"] }));
        Assert.AreEqual(new Plan(true, false), PlanOf(more, p, warned));
        var cancel = NoticeOf(Eew(e => e with { Serial = 5, Cancelled = true }));
        Assert.AreEqual(new Plan(true, false), PlanOf(cancel, p, warned));
    }

    [TestMethod]
    public void 訓練試験遠地地震古いものは知らせない()
    {
        Assert.IsNull(Notify.NoticeOf(Quake(q => q with { Status = "training" }), Now));
        Assert.IsNull(Notify.NoticeOf(Quake(q => q with { Foreign = true }), Now));
        Assert.IsNull(Notify.NoticeOf(Quake(), Now + 2 * 60 * 60_000));
        Assert.IsNull(Notify.NoticeOf(Eew(), Now + 10 * 60_000));
        Assert.IsNotNull(Notify.NoticeOf(Tsunami(), Now));
    }

    [TestMethod]
    public void 震源が決まった続報は同じtagで鳴らさずに置き換える()
    {
        var p = Prefs();
        var first = NoticeOf(Quake(q => q with { Hypocenter = null, Magnitude = null, OriginTime = null }));
        Assert.AreEqual("最大震度4 千葉県北西部 など", first.Title);
        var next = NoticeOf(Quake());
        Assert.AreEqual(first.Tag, next.Tag);
        Assert.AreEqual("最大震度4 千葉県北西部", next.Title);
        Assert.AreEqual("11/14 09:05 頃 M5.1", next.Body);
        Assert.AreEqual(new Plan(true, false), PlanOf(next, p, SentOf(first)));
    }

    [TestMethod]
    public void VAPIDの鍵が無ければ機能を切り読めなければ理由を付けて切る()
    {
        Assert.AreEqual((null, null), WebPush.FromEnv(_ => null));
        var jwk = Sonae.Vapid.NewPrivateJwk();
        var (vapid, _) = WebPush.FromEnv(n => n switch { "VAPID_PRIVATE_JWK" => jwk, "PUBLIC_URL" => "https://s.example/", _ => null });
        Assert.IsNotNull(vapid);
        Assert.AreEqual("https://s.example", vapid.Subject);
        var pub = WebPush.FromB64Url(vapid.PublicKey);
        Assert.HasCount(65, pub);
        Assert.AreEqual(4, pub[0]);
        Assert.Contains("JSON", WebPush.FromEnv(n => n == "VAPID_PRIVATE_JWK" ? "{" : "https://s.example").Problem!);
        Assert.Contains("P-256", WebPush.FromEnv(n => n == "VAPID_PRIVATE_JWK" ? """{"kty":"RSA"}""" : "https://s.example").Problem!);
        Assert.Contains("VAPID_SUBJECT", WebPush.FromEnv(n => n == "VAPID_PRIVATE_JWK" ? jwk : null).Problem!);
    }

    static (TempDb Kit, Pusher Pusher, FakeHttp Http) Setup(Func<string, HttpStatusCode> status)
    {
        var kit = new TempDb();
        var fake = new FakeHttp(status);
        return (kit, new Pusher(kit.Db, PushKit.Vapid(), new HttpClient(fake), () => Now), fake);
    }

    [TestMethod]
    public async Task 条件に合う購読にだけ送り続報は控えで鳴らし直さない()
    {
        var (kit, pusher, http) = Setup(_ => HttpStatusCode.Created);
        using var _ = kit;
        var a = Subscription("https://fcm.googleapis.com/fcm/send/a");
        var b = Subscription("https://updates.push.services.mozilla.com/wpush/v2/b");
        pusher.Save("me", a, Prefs(), "Chrome");
        // 住んでいる地域 (東京都２３区) で震度 3 以上のときだけ
        pusher.Save("me", b, PushPrefs.Default with { Quake = "nearby", Home = Tokyo }, "Firefox");
        var first = Quake(q => q with { Areas = [new AreaIntensity { Code = "341", Name = "千葉県北西部", Int = "4" }] });

        Assert.AreSequenceEqual(new[] { "ok" }, await pusher.HandleAsync(first));
        Assert.HasCount(1, http.Calls);
        Assert.AreEqual(a.Endpoint, http.Calls[0].Url);
        var h = http.Calls[0].Headers;
        Assert.AreEqual("3600", h["ttl"]);
        Assert.AreEqual("normal", h["urgency"]);
        Assert.MatchesRegex("^[0-9a-f]{32}$", h["topic"]);
        Assert.AreEqual("aes128gcm", h["content-encoding"]);
        Assert.StartsWith("vapid t=", h["authorization"]);

        // 同じ中身の続報は送らない
        Assert.IsEmpty(await pusher.HandleAsync(first));
        // 震度 5 強に上がり、東京都２３区も震度 3 になったら、両方に送る
        Assert.AreSequenceEqual(new[] { "ok", "ok" }, await pusher.HandleAsync(Quake(q => q with { MaxInt = "5+" })));
    }

    [TestMethod]
    public async Task 購読が切れた404と410は消しほかの失敗は控えを消して次に送り直す()
    {
        var (kit, pusher, _) = Setup(url => url.EndsWith("/gone", StringComparison.Ordinal) ? HttpStatusCode.Gone
            : url.EndsWith("/missing", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.InternalServerError);
        using var _k = kit;
        foreach (var tail in new[] { "gone", "missing", "flaky" })
            pusher.Save("me", Subscription($"https://fcm.googleapis.com/fcm/send/{tail}"), Prefs(), tail);
        Assert.AreSequenceEqual(new[] { "error", "gone", "gone" }, (await pusher.HandleAsync(Quake())).Order().ToArray());
        Assert.AreSequenceEqual(new[] { "flaky" }, pusher.List("me").Select(s => s.Label).ToArray());
        Assert.IsEmpty(Log(kit));
    }

    [TestMethod]
    public void 登録は1人20まで解除は自分のものだけ()
    {
        var (kit, pusher, _) = Setup(_ => HttpStatusCode.Created);
        using var _k = kit;
        var s = Subscription("https://fcm.googleapis.com/fcm/send/0");
        for (var i = 0; i < 20; i++)
            Assert.AreEqual("ok", pusher.Save("me", s with { Endpoint = $"https://fcm.googleapis.com/fcm/send/{i}" }, Prefs(), ""));
        Assert.AreEqual("full", pusher.Save("me", s with { Endpoint = "https://fcm.googleapis.com/fcm/send/x" }, Prefs(), ""));
        // 持っているものの更新はできる
        Assert.AreEqual("ok", pusher.Save("me", s, Prefs(), "新しい名前"));
        Assert.IsFalse(pusher.Remove("you", "https://fcm.googleapis.com/fcm/send/0"));
        Assert.IsTrue(pusher.Remove("me", "https://fcm.googleapis.com/fcm/send/0"));
    }

    [TestMethod]
    public async Task 前に届いた事象の続報が送れなかったら控えを戻し持ち主が替わったら控えを捨てる()
    {
        var status = HttpStatusCode.Created;
        var (kit, pusher, _) = Setup(_ => status);
        using var _k = kit;
        var sub = Subscription("https://fcm.googleapis.com/fcm/send/z");
        pusher.Save("me", sub, Prefs(), "");
        Assert.AreSequenceEqual(new[] { "ok" }, await pusher.HandleAsync(Quake()));
        var before = Log(kit);
        Assert.HasCount(1, before);

        status = HttpStatusCode.InternalServerError;
        Assert.AreSequenceEqual(new[] { "error" }, await pusher.HandleAsync(Quake(q => q with { Magnitude = 5.4 })));
        Assert.AreSequenceEqual(before.ToArray(), Log(kit).ToArray());
        // 転送 (3xx) は追わず、失敗として扱う
        status = HttpStatusCode.TemporaryRedirect;
        Assert.AreSequenceEqual(new[] { "error" }, await pusher.HandleAsync(Quake(q => q with { Magnitude = 5.5 })));

        pusher.Save("you", sub, Prefs(), "");
        Assert.IsEmpty(Log(kit));
    }

    /// <summary>手で進める時計。待ち (Task.Delay) は進めたときだけ終わる</summary>
    sealed class Manual : TimeProvider
    {
        readonly Lock gate = new();
        readonly List<Timer> timers = [];
        long at;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref at);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new Timer(this, () => callback(state), GetTimestamp() + dueTime.Ticks);
            lock (gate) timers.Add(t);
            return t;
        }

        /// <summary>待っているものが n 個になるまで待つ</summary>
        public async Task Waiting(int n, CancellationToken ct)
        {
            for (var i = 0; i < 400; i++)
            {
                lock (gate) if (timers.Count == n) return;
                await Task.Delay(5, ct);
            }
            throw new InvalidOperationException($"待っているものが {n} 個にならない");
        }

        public void Advance(double ms)
        {
            var now = Interlocked.Add(ref at, TimeSpan.FromMilliseconds(ms).Ticks);
            List<Timer> due;
            lock (gate) due = timers.FindAll(t => t.Due <= now);
            due.ForEach(t => t.Fire());
        }

        sealed record Timer(Manual Owner, Action Fire, long Due) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose()
            {
                lock (Owner.gate) Owner.timers.Remove(this);
            }
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>返事を後から決められる HTTP。呼ばれた順に返事の口を持つ</summary>
    sealed class Held
    {
        readonly List<TaskCompletionSource<HttpStatusCode>> waiting = [];

        public FakeHttp Http { get; }

        public Held() => Http = new FakeHttp(async _ =>
        {
            var t = new TaskCompletionSource<HttpStatusCode>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (waiting) waiting.Add(t);
            return new HttpResponseMessage(await t.Task);
        });

        public async Task Called(int n, CancellationToken ct)
        {
            for (var i = 0; i < 400; i++)
            {
                lock (waiting) if (waiting.Count >= n) return;
                await Task.Delay(5, ct);
            }
            throw new InvalidOperationException($"{n} 回呼ばれていない");
        }

        public int Count
        {
            get
            {
                lock (waiting) return waiting.Count;
            }
        }

        public void Reply(int i, HttpStatusCode s)
        {
            lock (waiting) waiting[i].SetResult(s);
        }
    }

    /// <summary>時計を渡さなければ止まったまま (続報は返事が来るまで待つ)</summary>
    static (TempDb Kit, Pusher Pusher, Held Held) SetupHeld(Manual? clock = null)
    {
        var kit = new TempDb();
        var held = new Held();
        var pusher = new Pusher(kit.Db, PushKit.Vapid(), new HttpClient(held.Http), () => Now) { Clock = clock ?? new Manual() };
        pusher.Save("me", Subscription("https://fcm.googleapis.com/fcm/send/held"), Prefs(), "");
        return (kit, pusher, held);
    }

    [TestMethod]
    public async Task 送っている間に来た続報は終わるまで待って最新だけを送りほかの端末と事象は待たせない()
    {
        const string slow = "https://fcm.googleapis.com/fcm/send/slow", fast = "https://fcm.googleapis.com/fcm/send/fast";
        using var kit = new TempDb();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var http = new FakeHttp(async r =>
        {
            // 遅い端末への 1 つ目だけ返事を遅らせる
            if (r.RequestUri!.ToString() == slow && Interlocked.Increment(ref calls) == 1)
            {
                called.SetResult();
                await go.Task;
            }
            return new HttpResponseMessage(HttpStatusCode.Created);
        });
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var pusher = new Pusher(kit.Db, PushKit.Vapid(), new HttpClient(http), () => Now) { Delivered = (n, _) => sent.Enqueue(n.Body), Clock = new Manual() };
        pusher.Save("me", Subscription(slow), Prefs(), "");
        var first = pusher.HandleAsync(Quake());
        await called.Task;
        pusher.Save("me", Subscription(fast), Prefs(), "");
        var updates = new[] { 5.3, 5.4 }.Select(m => pusher.HandleAsync(Quake(q => q with { Magnitude = m }))).ToList();
        // ほかの事象は、遅い端末にもすぐ届く
        Assert.AreSequenceEqual(new[] { "ok", "ok" }, await pusher.HandleAsync(Quake(q => q with { Id = "other", EventId = "other", Magnitude = 6 })));
        await Task.Delay(100, TestContext.CancellationToken);
        Assert.AreEqual(2, Volatile.Read(ref calls));
        Assert.IsNotEmpty(http.Calls.Where(c => c.Url == fast).Skip(1));

        sent.Clear();
        go.SetResult();
        await Task.WhenAll([first, .. updates]);
        Assert.AreEqual(3, calls);
        Assert.AreSequenceEqual(new[] { "M5.1", "M5.4" }, sent.Select(b => b[b.IndexOf('M')..]).ToArray());
    }

    /// <summary>この報を送ると決めて控えるまで待つ</summary>
    static async Task Planned(TempDb kit, SonaeEvent e, CancellationToken ct)
    {
        for (var i = 0; i < 400 && !Log(kit).Contains(SentOf(NoticeOf(e))); i++) await Task.Delay(5, ct);
        // 控えてから並べ終えるまで
        await Task.Delay(100, ct);
    }

    [TestMethod]
    public async Task 前の報の返事が1秒で来なければ待たずに続報を送る()
    {
        var ct = TestContext.CancellationToken;
        var clock = new Manual();
        var (kit, pusher, held) = SetupHeld(clock);
        using var _k = kit;
        SonaeEvent Warn(int serial, params string[] areas) => Eew(e => e with { Serial = serial, Kind = "warning", WarnAreas = [.. areas] });
        var forecast = pusher.HandleAsync(Eew());
        await held.Called(1, ct);
        clock.Advance(400);
        var warn = pusher.HandleAsync(Warn(2, "茨城県南部"));
        await clock.Waiting(1, ct);
        clock.Advance(599);
        await clock.Waiting(1, ct);
        Assert.AreEqual(1, held.Count);
        // 前の報を送り始めてから 1 秒
        clock.Advance(1);
        await held.Called(2, ct);
        // その次の続報は、後から送ったほうの返事を待つ
        var more = pusher.HandleAsync(Warn(3, "茨城県南部", "千葉県北西部"));
        await clock.Waiting(1, ct);
        // 遅れて失敗した前の報は、待っている続報を起こさない
        held.Reply(0, HttpStatusCode.GatewayTimeout);
        Assert.AreSequenceEqual(new[] { "error" }, await forecast);
        Assert.AreEqual(2, held.Count);
        held.Reply(1, HttpStatusCode.InternalServerError);
        Assert.AreSequenceEqual(new[] { "error" }, await warn);
        await held.Called(3, ct);
        held.Reply(2, HttpStatusCode.InternalServerError);
        Assert.AreSequenceEqual(new[] { "error" }, await more);
        // どれも届いていないので、控えは残らない
        Assert.IsEmpty(Log(kit));
        // 待つ時間が過ぎて起きても、2 度は送らない
        clock.Advance(1_000);
        await clock.Waiting(0, ct);
        Assert.AreEqual(3, held.Count);

        // 1 秒以上返事が無いところへ来た続報は、待たせない
        var slow = pusher.HandleAsync(Warn(4, "茨城県南部"));
        await held.Called(4, ct);
        clock.Advance(1_000);
        var next = pusher.HandleAsync(Warn(5, "茨城県南部", "千葉県北西部"));
        await held.Called(5, ct);
        held.Reply(4, HttpStatusCode.Created);
        Assert.AreSequenceEqual(new[] { "ok" }, await next);
        held.Reply(3, HttpStatusCode.GatewayTimeout);
        Assert.AreSequenceEqual(new[] { "error" }, await slow);
        Assert.AreSequenceEqual(new[] { SentOf(NoticeOf(Warn(5, "茨城県南部", "千葉県北西部"))) }, Log(kit).ToArray());
    }

    [TestMethod]
    public async Task 送っている間に取り消されたら前の報が時間切れなどでも取消を送る()
    {
        var ct = TestContext.CancellationToken;
        var (kit, pusher, held) = SetupHeld();
        using var _k = kit;
        var first = pusher.HandleAsync(Eew(e => e with { Kind = "warning", WarnAreas = ["茨城県南部"] }));
        await held.Called(1, ct);
        var cancel = Eew(e => e with { Serial = 2, Cancelled = true });
        var next = pusher.HandleAsync(cancel);
        await Planned(kit, cancel, ct);
        held.Reply(0, HttpStatusCode.GatewayTimeout);
        Assert.AreSequenceEqual(new[] { "error" }, await first);
        await held.Called(2, ct);
        held.Reply(1, HttpStatusCode.Created);
        Assert.AreSequenceEqual(new[] { "ok" }, await next);
    }

    [TestMethod]
    public void 届いていない報を差し替えたら鳴らし方と控えを引き継ぐ()
    {
        var (a, b, c) = (NoticeOf(Quake()) with { Tag = "a" }, NoticeOf(Quake()) with { Tag = "b" }, NoticeOf(Quake()) with { Tag = "c" });
        var (old, mid) = (new Sent(1, "old"), new Sent(2, "mid"));
        var was = new Job<int>(1, a, true, [new(a, null) { Quota = ("q", old, "今日") }, new(b, old)]);
        var next = new Job<int>(1, a with { Title = "続報" }, false, [new(a, mid), new(c, mid)]).InsteadOf(was);
        Assert.AreEqual("続報", next.Notice.Title);
        Assert.IsTrue(next.Renotify);
        Assert.AreSequenceEqual(new[] { ("a", null), ("c", mid), ("b", (Sent?)old) }, next.Members.Select(m => (m.Notice.Tag, m.Prev)).ToArray());
        Assert.AreEqual(("q", old, "今日"), next.Members[0].Quota);
        // 取消と解除は、鳴らすはずだった報の代わりでも鳴らさない
        Assert.IsFalse(new Job<int>(1, a with { Closing = true }, false, []).InsteadOf(was).Renotify);
    }

    [TestMethod]
    public async Task 初めての通知が失敗しても送っている間に来た続報の控えを消さない()
    {
        var ct = TestContext.CancellationToken;
        var (kit, pusher, held) = SetupHeld();
        using var _k = kit;
        var first = pusher.HandleAsync(Quake());
        await held.Called(1, ct);
        // 重さが上がった続報は、初めての通知が届く前でも鳴らし直す
        var next = pusher.HandleAsync(Quake(q => q with { MaxInt = "5-" }));
        await Planned(kit, Quake(q => q with { MaxInt = "5-" }), ct);
        held.Reply(0, HttpStatusCode.InternalServerError);
        await held.Called(2, ct);
        held.Reply(1, HttpStatusCode.Created);
        Assert.AreSequenceEqual(new[] { "error" }, await first);
        Assert.AreSequenceEqual(new[] { "ok" }, await next);
        Assert.AreSequenceEqual(new[] { SentOf(NoticeOf(Quake(q => q with { MaxInt = "5-" }))) }, Log(kit).ToArray());
        Assert.IsEmpty(await pusher.HandleAsync(Quake(q => q with { MaxInt = "5-" })));
    }

    [TestMethod]
    public async Task 前の続報が失敗しても次の続報の控えを前に戻さない()
    {
        var ct = TestContext.CancellationToken;
        var (kit, pusher, held) = SetupHeld();
        using var _k = kit;
        var first = pusher.HandleAsync(Quake());
        await held.Called(1, ct);
        held.Reply(0, HttpStatusCode.Created);
        Assert.AreSequenceEqual(new[] { "ok" }, await first);
        var update1 = pusher.HandleAsync(Quake(q => q with { Magnitude = 5.3 }));
        await held.Called(2, ct);
        var update2 = pusher.HandleAsync(Quake(q => q with { Magnitude = 5.4 }));
        await Planned(kit, Quake(q => q with { Magnitude = 5.4 }), ct);
        held.Reply(1, HttpStatusCode.InternalServerError);
        await held.Called(3, ct);
        held.Reply(2, HttpStatusCode.Created);
        Assert.AreSequenceEqual(new[] { "error" }, await update1);
        Assert.AreSequenceEqual(new[] { "ok" }, await update2);
        Assert.AreSequenceEqual(new[] { SentOf(NoticeOf(Quake(q => q with { Magnitude = 5.4 }))) }, Log(kit).ToArray());
    }

    [TestMethod]
    public async Task 初めての通知も続報も失敗したら控えを消して次の続報を初めてとして鳴らす()
    {
        var ct = TestContext.CancellationToken;
        var (kit, pusher, held) = SetupHeld();
        using var _k = kit;
        var first = pusher.HandleAsync(Quake());
        await held.Called(1, ct);
        var next = pusher.HandleAsync(Quake(q => q with { Magnitude = 5.3 }));
        await Planned(kit, Quake(q => q with { Magnitude = 5.3 }), ct);
        held.Reply(0, HttpStatusCode.InternalServerError);
        Assert.AreSequenceEqual(new[] { "error" }, await first);
        await held.Called(2, ct);
        held.Reply(1, HttpStatusCode.InternalServerError);
        Assert.AreSequenceEqual(new[] { "error" }, await next);
        Assert.IsEmpty(Log(kit));
        var again = pusher.HandleAsync(Quake(q => q with { Magnitude = 5.4 }));
        await held.Called(3, ct);
        held.Reply(2, HttpStatusCode.Created);
        Assert.AreSequenceEqual(new[] { "ok" }, await again);
        Assert.AreSequenceEqual(new[] { SentOf(NoticeOf(Quake(q => q with { Magnitude = 5.4 }))) }, Log(kit).ToArray());
    }

    [TestMethod]
    public async Task 混んでいるときは緊急地震速報を先に送り待っている報は続報に差し替え期限の過ぎたものは捨てる()
    {
        var ct = TestContext.CancellationToken;
        const int many = 300;
        using var kit = new TempDb();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = 0;
        var ttls = new List<string>();
        var http = new FakeHttp(async r =>
        {
            Interlocked.Increment(ref sent);
            if (r.Headers.GetValues("urgency").Single() == "high") lock (ttls) ttls.Add(r.Headers.GetValues("ttl").Single());
            await go.Task;
            return new HttpResponseMessage(HttpStatusCode.Created);
        });
        var now = Now;
        var pusher = new Pusher(kit.Db, PushKit.Vapid(), new HttpClient(http), () => now, PublicMode.ForPush);
        for (var i = 0; i < many; i++)
        {
            var url = $"https://fcm.googleapis.com/fcm/send/{i}";
            pusher.Save(url, Subscription(url), Prefs(), "");
        }
        async Task Until(int n)
        {
            for (var i = 0; i < 2000 && Volatile.Read(ref sent) < n; i++) await Task.Delay(5, ct);
        }
        var quake = pusher.HandleAsync(Quake());
        await Until(256);
        SonaeEvent Warn(int serial, params string[] areas) => Eew(e => e with { Serial = serial, Kind = "warning", WarnAreas = [.. areas] });
        var warn = pusher.HandleAsync(Warn(1, "茨城県南部"));
        var more = pusher.HandleAsync(Warn(2, "茨城県南部", "千葉県北西部"));
        // 全部の条件を見て、並び終えるのを待つ
        for (var i = 0; i < 2000 && Log(kit).Count < many * 2; i++) await Task.Delay(5, ct);
        await Task.Delay(100, ct);
        Assert.AreEqual(256, sent);
        go.SetResult();
        Assert.HasCount(many, (await quake).Where(r => r == "ok").ToArray());
        await Task.WhenAll(warn, more);
        // 地震 300 と、2 報をまとめた緊急地震速報 300。地震の残りより緊急地震速報が先
        Assert.AreEqual(many * 2, sent);
        var order = http.Calls.Select(c => c.Headers["urgency"]).Skip(256).ToList();
        Assert.IsGreaterThanOrEqualTo(many - 256, order.IndexOf("normal"));
        // 発表は 30 秒前なので、預かってもらうのは残りの 30 秒
        Assert.IsTrue(ttls.TrueForAll(t => t == "30"));

        // 期限が過ぎたら送らず、取り消されても、届けていないので取消も送らない
        now += 31_000;
        Assert.IsTrue((await pusher.HandleAsync(Eew(e => e with { EventId = "late", Kind = "warning" }))).All(r => r == "dropped"));
        Assert.IsEmpty(await pusher.HandleAsync(Eew(e => e with { EventId = "late", Cancelled = true })));
        // 届けた人には取消を送る
        Assert.IsTrue((await pusher.HandleAsync(Eew(e => e with { Serial = 3, Cancelled = true }))).All(r => r == "ok"));
        Assert.AreEqual(many * 3, sent);
    }

    [TestMethod]
    public void 試しの通知は窓の中でmax回まで超えたら待つ秒数を返し人ごとに数える()
    {
        long t = 0;
        var limit = new RateLimit(2, 60_000, () => t);
        Assert.AreEqual(0, limit.Take("me"));
        t = 10_000;
        Assert.AreEqual(0, limit.Take("me"));
        t = 20_000;
        Assert.AreEqual(40, limit.Take("me"));
        Assert.AreEqual(0, limit.Take("you"));
        t = 60_000;
        Assert.AreEqual(0, limit.Take("me"));
    }

    [TestMethod]
    public void 古い控えを30日で捨てる()
    {
        var now = Now;
        using var kit = new TempDb();
        var pusher = new Pusher(kit.Db, PushKit.Vapid(), new HttpClient(new FakeHttp(_ => HttpStatusCode.Created)), () => now);
        var sub = Subscription("https://fcm.googleapis.com/fcm/send/p");
        pusher.Save("me", sub, Prefs(), "");
        var log = new SentLog("push_log");
        kit.Db.Use(c => log.Mark(c, sub.Endpoint, "old", new Sent(1, "x"), now - 31L * 24 * 60 * 60_000));
        kit.Db.Use(c => log.Mark(c, sub.Endpoint, "new", new Sent(1, "x"), now - 29L * 24 * 60 * 60_000));
        Assert.AreEqual(1, pusher.Prune());
        Assert.HasCount(1, Log(kit));
    }
}
