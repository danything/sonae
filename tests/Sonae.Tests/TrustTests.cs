namespace Sonae.Tests;

/// <summary>アドレス・信頼するネットワーク・前の URL の読み替え・URL の道具 (tests/address・trust・view の意図)</summary>
[TestClass]
public sealed class TrustTests
{
    const string Lan = "127.0.0.0/8,::1/128,192.168.0.0/16,10.0.0.0/8";

    static TrustConfig Config(params (string, string)[] env) => TrustConfig.From(k => env.FirstOrDefault(e => e.Item1 == k).Item2);

    static Func<string, string?> H(params (string, string)[] h) => name => h.FirstOrDefault(x => x.Item1 == name).Item2;

    [TestMethod]
    public void アドレスがネットワークの中か()
    {
        Assert.IsTrue(Address.InNetwork("192.168.1.5", "192.168.0.0/16"));
        Assert.IsFalse(Address.InNetwork("192.169.1.5", "192.168.0.0/16"));
        Assert.IsTrue(Address.InNetwork("10.0.0.1", "0.0.0.0/0"));
        Assert.IsTrue(Address.InNetwork("10.0.0.1", "10.0.0.1"));
        Assert.IsFalse(Address.InNetwork("10.0.0.2", "10.0.0.1"));
        Assert.IsTrue(Address.InNetwork("::ffff:10.0.0.1", "10.0.0.0/8"));
        Assert.IsTrue(Address.InNetwork("fd00::5", "fd00::/8"));
        Assert.IsTrue(Address.InNetwork("2001:db8::1", "::/0"));
        Assert.IsFalse(Address.InNetwork("fd00::5", "10.0.0.0/8"));
        Assert.IsFalse(Address.InNetwork("10.0.0.1", "10.0.0.0/33"));
        Assert.IsFalse(Address.InNetwork("10.0.0.1", "10.0.0/8"));
        Assert.IsTrue(Address.InNetwork("010.0.0.1", "10.0.0.0/8"), "JS と同じく 0 で始まる段も 10 進で読む");
        Assert.IsFalse(Address.InNetwork("10.0.0.1", "10.0.0.0/８"), "全角の数字は読まない");
    }

    [TestMethod]
    public void アドレスをそろえる()
    {
        Assert.AreEqual("10.0.0.1", Address.Normalize("10.0.0.1"));
        Assert.AreEqual("10.0.0.1", Address.Normalize("::ffff:10.0.0.1"));
        Assert.AreEqual("0:0:0:0:0:0:0:1", Address.Normalize("::1"));
        Assert.AreEqual("fd00:0:0:0:0:0:0:5", Address.Normalize("FD00::5"));
        foreach (var bad in new[] { "", "10.0.0", "10.0.0.256", "1::2::3", "x", "10.0.0.1\n", "1:2:3:4:5:6:7:8:9" })
            Assert.IsNull(Address.Normalize(bad), bad);
        Assert.AreSequenceEqual(new[] { "192.168.0/16" }, Address.Unreadable(["192.168.0/16", "10.0.0.0/8"]).ToArray());
    }

    [TestMethod]
    public void 本当の接続元を決める()
    {
        string[] proxies = ["172.20.0.0/16"];
        Assert.AreEqual("203.0.113.9", Address.ResolveClient("203.0.113.9", "192.168.1.20", []));
        Assert.AreEqual("192.168.1.20", Address.ResolveClient("172.20.0.5", "192.168.1.20", proxies));
        Assert.AreEqual("203.0.113.9", Address.ResolveClient("172.20.0.5", "192.168.1.20, 203.0.113.9", proxies));
        Assert.AreEqual("172.20.0.1", Address.ResolveClient("172.20.0.5", "172.20.0.1", proxies), "全部が前段なら左端");
        Assert.AreEqual("172.20.0.5", Address.ResolveClient("172.20.0.5", null, proxies));
        Assert.AreEqual("172.20.0.9", Address.ResolveClient("172.20.0.5", "192.168.1.20, junk, 172.20.0.9", proxies), "読めない項目の先は信じない");
        Assert.AreEqual("", Address.ResolveClient("nope", null, proxies));
    }

    [TestMethod]
    public void 家の中の名前は通しほかはALLOWED_HOSTSだけ()
    {
        foreach (var host in new[] { "192.168.1.5:3030", "[fd00::5]:3030", "[::1]:3030", "localhost:3030", "nas:3030", "sonae.localhost", "pi.local", "server.lan", "box.home.arpa", "sonae.internal" })
            Assert.IsTrue(Trust.KnownHost(host, []), host);
        Assert.IsFalse(Trust.KnownHost("evil.example.com", []));
        Assert.IsTrue(Trust.KnownHost("sonae.example.com", ["sonae.example.com"]));
        Assert.IsTrue(Trust.KnownHost("a.tail1234.ts.net", [".tail1234.ts.net"]));
        Assert.IsTrue(Trust.KnownHost("tail1234.ts.net", [".tail1234.ts.net"]));
        Assert.IsFalse(Trust.KnownHost("x.other.ts.net", [".tail1234.ts.net"]));
        Assert.IsFalse(Trust.KnownHost("evilsonae.example.com", ["sonae.example.com"]));
        Assert.IsFalse(Trust.KnownHost(".local", []));
        Assert.IsFalse(Trust.KnownHost("", []));
        Assert.IsFalse(Trust.KnownHost("a b.local", []));
    }

    [TestMethod]
    public void 信頼するネットワークの判定()
    {
        var c = Config(("TRUSTED_NETWORKS", Lan));
        Assert.AreEqual(new TrustResult(true, "192.168.1.20"), Trust.Check("192.168.1.20", H(("host", "192.168.1.10:3030")), c));
        Assert.IsTrue(Trust.Check("::ffff:127.0.0.1", H(("host", "localhost:3030")), c).Ok);
        Assert.AreEqual(new TrustResult(false, "203.0.113.9", "network"), Trust.Check("203.0.113.9", H(("host", "192.168.1.10:3030")), c));
        Assert.IsFalse(Trust.Check("127.0.0.1", H(("host", "localhost")), Config()).Ok);
        Assert.AreEqual(new TrustResult(false, "192.168.1.20", "host", "evil.example.com"), Trust.Check("192.168.1.20", H(("host", "evil.example.com")), c));
        Assert.IsFalse(Trust.Check("192.168.1.20", H(), c).Ok);

        var fwd = Config(("TRUSTED_NETWORKS", Lan), ("HOST_HEADER", "X-Forwarded-Host"));
        Assert.IsFalse(Trust.Check("192.168.1.20", H(("host", "192.168.1.10"), ("x-forwarded-host", "evil.example.com")), fwd).Ok);
        Assert.IsTrue(Trust.Check("192.168.1.20", H(("host", "192.168.1.10"), ("x-forwarded-host", "sonae.localhost")), fwd).Ok);

        var genkan = Config(("TRUSTED_NETWORKS", "192.168.0.0/16,10.0.0.0/8,172.20.0.1"), ("TRUSTED_PROXIES", "172.20.0.0/16"));
        Assert.IsFalse(Trust.Check("203.0.113.9", H(("host", "sonae.localhost"), ("x-forwarded-for", "192.168.1.20")), c).Ok);
        Assert.AreEqual(new TrustResult(true, "192.168.1.20"), Trust.Check("172.20.0.5", H(("host", "sonae.localhost"), ("x-forwarded-for", "192.168.1.20")), genkan));
        Assert.IsFalse(Trust.Check("172.20.0.5", H(("host", "sonae.localhost"), ("x-forwarded-for", "192.168.1.20, 203.0.113.9")), genkan).Ok);
        Assert.IsTrue(Trust.Check("172.20.0.5", H(("host", "sonae.localhost"), ("x-forwarded-for", "172.20.0.1")), genkan).Ok);

        var c2 = Config(("TRUSTED_NETWORKS", Lan), ("ADDRESS_HEADER", "x-forwarded-for"));
        Assert.IsFalse(Trust.Check("192.168.1.20", H(("host", "192.168.1.10")), c2).Ok);
        Assert.Contains(w => w.Contains("ADDRESS_HEADER", StringComparison.Ordinal), Trust.Warnings(c2));
        Assert.AreSequenceEqual(new[] { "TRUSTED_NETWORKS の「192.168.0/16」は読めないので無視します" },
            Trust.Warnings(Config(("TRUSTED_NETWORKS", "192.168.0/16,10.0.0.0/8"))).ToArray());
    }

    [TestMethod]
    public void ほかのサイトから送らせた書き込み()
    {
        const string origin = "http://192.168.1.10:3030";
        Assert.IsFalse(Trust.CrossSiteWrite("GET", H(("sec-fetch-site", "cross-site")), origin));
        Assert.IsFalse(Trust.CrossSiteWrite("POST", H(("sec-fetch-site", "same-origin")), origin));
        Assert.IsFalse(Trust.CrossSiteWrite("POST", H(("sec-fetch-site", "none")), origin));
        Assert.IsFalse(Trust.CrossSiteWrite("POST", H(("origin", origin)), origin));
        Assert.IsFalse(Trust.CrossSiteWrite("POST", H(), origin));
        Assert.IsTrue(Trust.CrossSiteWrite("POST", H(("sec-fetch-site", "cross-site")), origin));
        Assert.IsTrue(Trust.CrossSiteWrite("DELETE", H(("sec-fetch-site", "same-site"), ("origin", origin)), origin));
        Assert.IsTrue(Trust.CrossSiteWrite("POST", H(("origin", "https://evil.example")), origin));
    }

    [TestMethod]
    [DataRow("/quakes/20261113123456", "", "/?q=20261113123456")]
    [DataRow("/quakes/a%20b%2Fc/", "", "/?q=a+b%2Fc")]
    [DataRow("/quakes/%E3%81%82", "", "/?q=%E3%81%82")]
    [DataRow("/quakes/%E3%81", "", null)]
    [DataRow("/quakes/a/b", "", null)]
    [DataRow("/tsunami/x*y~", "", "/?t=x*y%7E")]
    [DataRow("/map", "?quake=abc", "/?q=abc")]
    [DataRow("/map/", "?quake=", "/")]
    [DataRow("/tsunami", "", "/")]
    [DataRow("/eew", "", "/")]
    [DataRow("/about", "", "/?about=1")]
    [DataRow("/", "", null)]
    [DataRow("/health", "", null)]
    public void 前の画面のURLを読み替える(string path, string query, string? expected) =>
        Assert.AreEqual(expected, LegacyRedirect.Of(path, WebUrl.ParseQuery(query)));

    [TestMethod]
    public void URLSearchParamsと同じ読み方()
    {
        var q = WebUrl.ParseQuery("?a=1&&b=x+y&a=2&c&d=%E5%8E%9A&e=%zz&f=%E5");
        Assert.AreSequenceEqual(new[] { "a", "b", "a", "c", "d", "e", "f" }, q.Select(x => x.Key).ToArray());
        Assert.AreSequenceEqual(new[] { "1", "x y", "2", "", "厚", "%zz", "\ufffd" }, q.Select(x => x.Value).ToArray());
        Assert.AreEqual("a+b%2B%E5%8E%9A*-._%7E", WebUrl.FormEncode("a b+厚*-._~"));
        Assert.AreEqual("a%20b%2B%E5%8E%9A*-._~!'()", WebUrl.EncodeUriComponent("a b+厚*-._~!'()"));
        Assert.AreEqual("https://s.example", WebUrl.Origin(" https://S.example:443/x "));
        Assert.AreEqual("http://s.example:3030", WebUrl.Origin("http://s.example:3030"));
        Assert.IsNull(WebUrl.Origin("s.example"));
    }

    [TestMethod]
    [DataRow("64", 64d)]
    [DataRow(" 1.5 ", 1.5)]
    [DataRow("1e3", 1000d)]
    [DataRow("0x10", 16d)]
    [DataRow("", 0d)]
    public void JSのNumberと同じ読み方(string raw, double expected)
    {
        Assert.IsTrue(JsNumber.TryParse(raw, out var v));
        Assert.AreEqual(expected, v);
    }

    [TestMethod]
    public void 読めない数は既定を使って知らせる()
    {
        var s = Settings.FromEnvironment(k => k switch { "SONAE_RELAY_CACHE_MB" => "abc", "SONAE_RELAY_MAX_TTL" => "-1", _ => null });
        Assert.AreEqual(64L * 1024 * 1024, s.RelayCacheBytes);
        Assert.AreEqual(86_400d, s.RelayMaxTtl);
        Assert.HasCount(2, s.Warnings);
        Assert.AreEqual("http://0.0.0.0:3000", s.Urls);
    }
}
