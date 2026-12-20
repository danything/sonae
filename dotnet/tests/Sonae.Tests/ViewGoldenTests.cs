using System.Text.Json.Nodes;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>golden の view の場合 (Store の golden の読み出し・query・時刻) から、Views.Of の材料を作る</summary>
public static class ViewKit
{
    static List<T> Items<T>(JsonNode reads, string key) =>
        [.. (reads[key]?.AsArray() ?? []).Select(n => Json.Read<T>(n!.ToJsonString()) ?? throw new InvalidOperationException(key))];

    public static ViewInput Input(string name)
    {
        var c = Golden.Expected("view", name)!["input"]!;
        var reads = Golden.Expected("store", (string)c["store"]!)!["reads"]!;
        var eews = Items<Eew>(reads, "eews");
        return new ViewInput
        {
            Quakes = Items<Quake>(reads, "quakes"),
            Tsunamis = Items<Tsunami>(reads, "tsunamis"),
            // 訓練・試験を出していない既定。履歴も Store の eews (view-lib.ts と同じ)
            Eews = eews,
            EewHistory = eews,
            Training = false,
            Volcanoes = Items<Volcano>(reads, "volcanoes"),
            Advisories = Items<Advisory>(reads, "advisories"),
            ForeignQuakes = Items<ForeignQuake>(reads, "foreignQuakes"),
            LongPeriods = Items<LongPeriod>(reads, "longPeriods"),
            Warnings = [.. Items<WeatherWarning>(reads, "currentWarnings").Where(w => w.Areas.Count > 0).Select(w => w with { Released = [] })],
            WeatherInfos = Items<WeatherInfo>(reads, "weatherInfos"),
            Query = WebUrl.ParseQuery((string)c["query"]!),
            Now = Sources.Time.Parse((string)c["now"]!),
            // 受信の状態は場合が持つ (Store の golden に無い。view-header-lib.ts の SAMPLE_STATUSES など)
            Statuses = c["statuses"] is { } s ? Json.Read<List<SourceStatus>>(s.ToJsonString()) ?? [] : [],
            Relay = c["relay"] is { } r ? Json.Read<List<RelayStatus>>(r.ToJsonString()) ?? [] : [],
        };
    }
}

/// <summary>
/// 画面の値 (Views.Of) を Bun 版と突き合わせる。golden (dotnet/compare/golden/view.ts) は Store の golden の読み出しを
/// TS の format・view・model に通した一覧の行と数
/// </summary>
[TestClass]
public sealed class ViewGoldenTests
{
    public static IEnumerable<object[]> Names => Golden.Names("view");

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void Bun版と同じ画面の値を作る(string name) =>
        Golden.AssertSame("view", name, new JsonObject { ["input"] = Golden.Expected("view", name)!["input"]!.DeepClone(), ["view"] = JsonNode.Parse(Views.Write(Views.Of(ViewKit.Input(name)))) }.ToJsonString());
}
