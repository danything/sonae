using Microsoft.AspNetCore.Html;

namespace Sonae.Slices;

/// <summary>
/// アイコン 1 つ (src/web/icon.ts と Svelte 版の Icon.svelte と同じ字)。形は Lucide (Icons.gen.cs。足すときは src/web/gen-icons.ts の NAMES)。
/// 読み上げはボタンの aria-label か隣の字に任せるので、アイコンそのものは隠す
/// </summary>
public static partial class Icons
{
    /// <summary>size は大きさ (rem)</summary>
    public static HtmlString Svg(string name, double size = 1.25)
    {
        var (viewBox, body) = Table[name];
        var rem = Model.Json.NumberText(size);
        return new($"<svg viewBox=\"{viewBox}\" width=\"{rem}rem\" height=\"{rem}rem\" style=\"flex-shrink: 0\" aria-hidden=\"true\">{body}</svg>");
    }
}
