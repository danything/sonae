using Sonae.Model;
using static Sonae.Model.Format;

namespace Sonae;

// 画面の値のうち、ヘッダー・dock・下のタブ・「出典と注意」の受信の状態の分 (+page.svelte の trouble・receiveGap・aboutHref・dockPin と
// StatusList.svelte)。画面への配信 (SSE) がつながっているかはブラウザだけが知るので、TS が足す
public static partial class Views
{
    /// <summary>緊急地震速報を「いま出ている」とする時間 (eew.ts の EEW_SHOW_MS)</summary>
    const double EewShowMs = 3 * 60_000;

    static PageView WithHeader(PageView v, ViewInput d, bool selected, List<OfficeWarnings> offices)
    {
        var trouble = d.Statuses.Any(SourceInTrouble) || d.Relay.Any(RelayInTrouble);
        IEnumerable<StatusRow> sources = d.Statuses.Count == 0
            ? [new StatusRow { Key = "none", Tpl = "none" }]
            : d.Statuses.Select(s => new StatusRow
            {
                Key = s.Id,
                Label = SourceLabel.GetValueOrDefault(s.Id, s.Id),
                Via = s.State == "off" || TransportText(s.Transport) is not { Length: > 0 } via ? null : via,
                Text = SourceStateText(s),
                Class = SourceInTrouble(s) ? "side-sub num bad" : "side-sub num",
                Title = string.IsNullOrEmpty(s.LastError) ? null : s.LastError,
            });
        var relays = d.Relay.Where(r => r.State != "idle").Select(r => new StatusRow
        {
            // 情報源と同じ id の中継の源は無いが、行の鍵は分けておく
            Key = $"relay:{r.Id}",
            Tpl = "relay",
            Label = RelayLabel(r.Id),
            Text = RelayStateText(r),
            Class = RelayInTrouble(r) ? "side-sub num bad" : "side-sub num",
        });
        return v with
        {
            Tab = selected ? "list" : "map",
            AboutHref = ViewHref(d.Query, ("about", "1")),
            Trouble = trouble ? true : null,
            ReceiveGap = ReceiveGapText(d.Statuses, d.Now),
            DockPin = DockPin(d, offices),
            StatusRows = [.. sources, .. relays],
            AxisOn = d.Statuses.Any(s => s.Id == "axis" && s.State != "off") ? true : null,
        };
    }

    /// <summary>
    /// 何も選んでいないときに dock に出すもの (view.ts の pinFirst)。いま出ている緊急地震速報 (取消を除く)・大津波警報と津波警報・
    /// 特別警報の府県予報区の順に、いちばん上の 1 つ
    /// </summary>
    static PinView? DockPin(ViewInput d, List<OfficeWarnings> offices)
    {
        string Href(string kind, string id) => SelectHref(d.Query, kind, id);
        var e = d.Eews.FirstOrDefault(e => e.Status == "normal" && d.Now - Sources.Time.Parse(e.UpdatedAt) < EewShowMs && !e.Cancelled);
        if (e is not null)
        {
            var red = e.Kind == "warning";
            return new PinView(Href("eew", e.EventId),
                $"{(red ? "緊急地震速報 (警報) 強い揺れに警戒" : "緊急地震速報 (予報)")}・{PlaceName(e.Hypocenter)}",
                $"dock-quake dock-selected {(red ? "eew-warning" : "eew-forecast")}");
        }
        var t = d.Tsunamis.FirstOrDefault(t => Tsunamis.IsActive(t, d.Now) && Tsunamis.IsWarning(t));
        if (t is not null)
        {
            var top = Tsunamis.Top(t);
            var areas = string.Join("、", t.Areas.Where(a => a.Grade == top).Select(a => a.Name));
            return new PinView(Href("tsunami", t.Id),
                string.Join("・", new[] { Tsunamis.GradeLabel(top), areas }.Where(s => s.Length > 0)),
                "dock-quake dock-selected eew-forecast");
        }
        var o = offices.FirstOrDefault(o => o.Top == 5);
        return o is null
            ? null
            : new PinView(Href("weather", $"{OfficePrefix}{o.Office.Code}"), $"{o.Office.Name}に特別警報", "dock-quake dock-selected eew-forecast");
    }
}

/// <summary>Slices/Chips.cshtml に渡すもの。Where は置く所のクラス (dock は "scroll")</summary>
public sealed record ChipsSlot(PageView View, string Where);

/// <summary>Slices/StatusList.cshtml の 1 行。Row が null なら data-list の &lt;template&gt; に入れる型 (Tpl で形を選ぶ)</summary>
public sealed record StatusSlot(StatusRow? Row, string? Tpl = null);
