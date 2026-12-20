using Sonae.Model;
using static Sonae.Model.Format;

namespace Sonae;

// 画面の値のうち、ヘッダー・dock・下のタブ・「出典と注意」の受信の状態の分 (+page.svelte の tab・trouble・receiveGap と
// StatusList.svelte)。「出典と注意」のリンク (AboutHref) と dock に貼るもの (DockPin) は一覧の分 (Views.List.cs)。
// 画面への配信 (SSE) がつながっているかはブラウザだけが知るので、TS が足す
public static partial class Views
{
    static PageView WithHeader(PageView v, ViewInput d, bool selected)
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
            Trouble = trouble ? true : null,
            ReceiveGapLine = ReceiveGapText(d.Statuses, d.Now) is { } gap ? $"{gap}。この源の情報は、そのときまでに受けたものです。" : null,
            StatusRows = [.. sources, .. relays],
            AxisOn = d.Statuses.Any(s => s.Id == "axis" && s.State != "off") ? true : null,
        };
    }
}

