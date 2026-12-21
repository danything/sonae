using Microsoft.AspNetCore.Html;

namespace Sonae.Slices;

/// <summary>
/// アイコン 1 つ (src/web/icon.ts と同じ形: `&lt;svg viewBox width height style aria-hidden&gt;` の並び)。表は Icons.gen.cs
/// (`bun src/web/gen-icons.ts` が書き出す。足すときは gen-icons.ts の NAMES)
/// </summary>
public static partial class Icons
{
    /// <summary>`size` は大きさ (rem)</summary>
    public static HtmlString Svg(string name, double size = 1.25)
    {
        var (viewBox, body) = All[name];
        var rem = Model.Json.NumberText(size);
        return new($"<svg viewBox=\"{viewBox}\" width=\"{rem}rem\" height=\"{rem}rem\" style=\"flex-shrink: 0\" aria-hidden=\"true\">{body}</svg>");
    }
}
