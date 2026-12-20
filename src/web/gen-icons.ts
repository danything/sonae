/**
 * 画面で使う Lucide のアイコンだけを `icons.gen.ts` に書き出す (`bun src/web/gen-icons.ts`。build.ts も組む前に走らせ、
 * 書き出した中身が替わっていれば止まる)。中身は unplugin-icons (`~icons/lucide/*`) が描くものと同じ字にする
 * (自分で閉じる `<path/>` は `<path></path>` に開く)。アイコンを足すときは `NAMES` に足す
 */
import lucide from "@iconify-json/lucide/icons.json" with { type: "json" };

export const NAMES = [
  "activity",
  "bell",
  "calendar-days",
  "chevron-left",
  "chevron-right",
  "ellipsis",
  "external-link",
  "info",
  "list",
  "locate",
  "locate-fixed",
  "map",
  "pause",
  "play",
  "search",
  "square",
  "triangle-alert",
  "volume-x",
  "x",
] as const;

interface IconSet {
  icons: Record<string, { body: string; width?: number; height?: number }>;
  aliases?: Record<string, { parent: string }>;
  width?: number;
  height?: number;
}

/** アイコンの中身と viewBox */
export function iconOf(
  set: IconSet,
  name: string,
): { body: string; viewBox: string } {
  const own = set.icons[name] ?? set.icons[set.aliases?.[name]?.parent ?? ""];
  if (!own) throw new Error(`lucide に ${name} がありません`);
  const body = own.body.replace(/<([a-z]+)([^<>]*?)\s*\/>/g, "<$1$2></$1>");
  return {
    body,
    viewBox: `0 0 ${own.width ?? set.width ?? 24} ${own.height ?? set.height ?? 24}`,
  };
}

export function generate(set: IconSet = lucide as IconSet): string {
  const rows = NAMES.map((n) => {
    const { body, viewBox } = iconOf(set, n);
    return `  ${JSON.stringify(n)}: [${JSON.stringify(viewBox)}, ${JSON.stringify(body)}],`;
  });
  return `// bun src/web/gen-icons.ts が書き出したもの。手で直さない\nexport const ICONS = {\n${rows.join("\n")}\n} as const;\n\nexport type IconName = keyof typeof ICONS;\n`;
}

/** 同じ表の C# 版 (Razor の slice が描くアイコン。dotnet/src/Sonae/Slices/Icons.gen.cs) */
export function generateCs(set: IconSet = lucide as IconSet): string {
  // C# の逐語的文字列 (@"…") は " を "" と書く
  const cs = (s: string) => `@"${s.replaceAll('"', '""')}"`;
  const rows = NAMES.map((n) => {
    const { body, viewBox } = iconOf(set, n);
    return `        [${cs(n)}] = (${cs(viewBox)}, ${cs(body)}),`;
  });
  return `// bun src/web/gen-icons.ts が書き出したもの。手で直さない\nnamespace Sonae.Slices;\n\npublic static class Icons\n{\n    public static readonly Dictionary<string, (string ViewBox, string Body)> All = new()\n    {\n${rows.join("\n")}\n    };\n}\n`;
}

if (import.meta.main) {
  const out = new URL("./icons.gen.ts", import.meta.url);
  await Bun.write(out, generate());
  await Bun.write(
    new URL("../../dotnet/src/Sonae/Slices/Icons.gen.cs", import.meta.url),
    generateCs(),
  );
  console.log(`書き出しました: ${NAMES.length} 個`);
}
