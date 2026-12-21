using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>AXIS と bosai の試験の道具 (読み手の出力を golden と同じ形の JSON にする)</summary>
static class AxisKit
{
    public static JsonElement Element(JsonNode? node)
    {
        using var doc = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return doc.RootElement.Clone();
    }

    public static JsonNode? Node<T>(T value) => JsonNode.Parse(Json.Write(value));

    public static JsonObject Of(JmxMessage m)
    {
        var o = new JsonObject { ["type"] = m.Type };
        if (m.Type == "jmx")
        {
            o["source"] = m.Source;
            o["key"] = m.Key;
            o["code"] = m.Code;
            o["xml"] = m.Xml;
        }
        else
        {
            o["why"] = m.Why;
            if (m.Quiet) o["quiet"] = true;
        }
        return o;
    }

    public static JsonObject Of(AxisMessage m)
    {
        var o = new JsonObject { ["type"] = m.Type };
        switch (m.Type)
        {
            case "error":
                o["text"] = m.Text;
                break;
            case "eew":
                o["report"] = Node(m.Report);
                o["key"] = m.Key;
                break;
            case "jmx":
                o["channel"] = m.Channel;
                o["message"] = Of(m.Message!);
                break;
            case "other":
                o["channel"] = m.Channel;
                break;
            case "unknown":
                o["why"] = m.Why;
                break;
        }
        return o;
    }

    /// <summary>golden の <c>run()</c> と同じ: 例外なら { error: String(e) }</summary>
    public static string Run(Func<string> f)
    {
        try
        {
            return f();
        }
        catch (Exception e)
        {
            return new JsonObject { ["error"] = Fetching.Describe(e) }.ToJsonString(Json.NodeOptions);
        }
    }
}
