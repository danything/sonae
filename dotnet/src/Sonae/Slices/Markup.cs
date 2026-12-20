using Microsoft.AspNetCore.Html;
using RazorSlices;

namespace Sonae.Slices;

/// <summary>slice の中で使う小さな道具 (bind の印・値のあるときだけの属性・文字列に描く)</summary>
public static class Markup
{
    /// <summary>
    /// 値があるときだけの属性 (頭に空白を付ける)。Razor は data-* の属性を値が null でも書く (data-x="") ので、
    /// 無いことを伝えたいもの (行の data-key など) はこれで書く
    /// </summary>
    public static HtmlString Attr(string name, string? value) =>
        value is null ? HtmlString.Empty : new($" {name}=\"{PageRoutes.Html.Encode(value)}\"");

    /// <summary>`&lt;template data-if&gt;` の中身を直後に置いた印 (bind.ts の data-on)</summary>
    public static HtmlString On(bool on) => on ? new(" data-on") : HtmlString.Empty;

    /// <summary>slice を HTML の文字列にする (`/api/page?view=1` の detail と、試験)</summary>
    public static async Task<string> Render(RazorSlice slice)
    {
        await using var w = new StringWriter();
        await slice.RenderAsync(w, PageRoutes.Html);
        return w.ToString();
    }
}
