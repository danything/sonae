using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sonae.Model;

/// <summary>正規化した 1 件を JSON にする。形は golden (Bun 版の出力) と同じで、試験が golden と比べるのに使う</summary>
public static class NormalizedJson
{
    static JsonNode? Node<T>(T value) => JsonNode.Parse(Json.Write(value));

    public static JsonObject Of(Normalized n)
    {
        var o = new JsonObject { ["type"] = n.Type };
        switch (n)
        {
            case EewItem e:
                o["report"] = Node(e.Report);
                break;
            case QuakeItem q:
                if (q.EventId is not null) o["eventId"] = q.EventId;
                o["status"] = q.Status;
                o["report"] = Node(q.Report);
                break;
            case TsunamiItem t:
                o["report"] = Node(t.Report);
                break;
            case AdvisoryItem a:
                o["advisory"] = Without(Node(a.Advisory), "updatedAt", "cancelled");
                break;
            case VolcanoItem v:
                o["volcano"] = Without(Node(v.Volcano), "updatedAt", "cancelled");
                if (v.Ash is not null) o["ash"] = Node(v.Ash);
                break;
            case ForeignItem f:
                o["report"] = Node(f.Report);
                break;
            case LongPeriodItem l:
                o["report"] = Node(l.Report);
                break;
            case WarningItem w:
                o["warning"] = Without(Node(w.Warning), "updatedAt");
                break;
            case WeatherItem w:
                o["info"] = Without(Node(w.Info), "updatedAt", "cancelled");
                break;
            case OutlookItem w:
                o["outlook"] = Without(Node(w.Outlook), "updatedAt");
                break;
            case TyphoonProbItem p:
                o["infoType"] = p.InfoType;
                o["probability"] = Node(p.Probability);
                break;
            case OtherItem x:
                o["code"] = x.Code;
                break;
        }
        return o;
    }

    public static string Of(IEnumerable<Normalized> items) =>
        new JsonArray([.. items.Select(i => (JsonNode)Of(i))]).ToJsonString(Json.NodeOptions);

    /// <summary>Store が埋める欄 (受けた形には無い) を外す</summary>
    static JsonNode? Without(JsonNode? node, params string[] keys)
    {
        if (node is JsonObject o)
            foreach (var k in keys) o.Remove(k);
        return node;
    }
}
