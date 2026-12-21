// サーバー (Razor) が描いた HTML に、サーバーから来た値 (/api/page の view) を入れる。HTML は読まない (字はいつも text)。
// 印は data 属性。mado の web/bind.ts を写し、3 つ足した (data-key・data-tpl・data-if)。
//   data-text="キー"           字 (textContent)。値が無ければ空
//   data-set="属性:キー …"     属性 (空白で区切って複数)。null・undefined・false なら属性を外し、true なら空の値 (Svelte と同じ)
//   data-list="キー"           中の <template> の写しを、値の配列の数だけ template の直後に並べる。写しの中はその行の値で入れる
//     data-key: 行の要素にはいつも data-key を付ける (行の値の key、無ければ "#番号")。同じ key の行は使い回し、動かさない行は
//     DOM から外さない (フォーカス・巻いた位置・aria-current が残る)。サーバーが描いた行も data-key で拾う。
//     data-key の無い子 (入れ物の見出しや注意文) は行でないので、並べ直しても触らない。外の印として外の値で入れる
//   <template data-tpl="名前"> data-list の中で形違いの行の型。行の値の tpl で選ぶ (tpl が無ければ data-tpl の無い template)。
//     形違いの行には data-tpl を付ける (サーバーが描くときも)
//   <template data-if="キー">  値が真のときだけ、中身の写しを template の直後に置く (偽なら置かない。A の {#if} と同じ)。
//     置いているあいだは template に data-on を付ける。サーバーが真で描いたときも data-on を付けて、直後に中身を描く
//   data-html                  サーバーが HTML ごと描く箱 (詳しい内容)。中には入らない (中身は TS が HTML ごと差し替える)

export type Values = Record<string, unknown>;

/** data-list の行 (data-key があり、親が data-list) */
const isRow = (e: Element) =>
  e.hasAttribute("data-key") && !!e.parentElement?.hasAttribute("data-list");

/** e を含むいちばん近い行 (e 自身も含む)。無ければ null */
function rowOf(e: Element | null): Element | null {
  for (; e; e = e.parentElement) if (isRow(e)) return e;
  return null;
}

/** e が el の中の data-html の箱の中か */
const fenced = (el: Element, e: Element) => {
  const box = e.parentElement?.closest("[data-html]");
  return !!box && el.contains(box);
};

/** el と、el の中の印に値を入れる。並べた行 (data-list の行) と data-html の箱の中には入れない (行はその行の値で入れる) */
export function bind(el: HTMLElement, v: Values): void {
  const scope = rowOf(el);
  const mine = (sel: string) =>
    [el, ...el.querySelectorAll<HTMLElement>(sel)].filter(
      (e) =>
        e.matches(sel) && (e === el || (rowOf(e) === scope && !fenced(el, e))),
    );
  // data-if は先に (置いた中身にも印がある)。置いた中の data-if も見るよう、替わらなくなるまで回す
  for (let changed = true; changed;) {
    changed = false;
    for (const t of mine("template[data-if]") as HTMLTemplateElement[])
      if (when(t, !!v[t.dataset.if ?? ""])) changed = true;
  }
  // 同じ値なら触らない (字の節を作り直すと、選び直すたびに替わらない所まで描き直す)
  for (const e of mine("[data-text]")) {
    const text = String(v[e.dataset.text ?? ""] ?? "");
    if (e.textContent !== text) e.textContent = text;
  }
  for (const e of mine("[data-set]"))
    for (const pair of (e.dataset.set ?? "").split(/\s+/)) {
      if (!pair) continue;
      const i = pair.indexOf(":");
      if (i <= 0) continue;
      const name = pair.slice(0, i);
      const x = v[pair.slice(i + 1)];
      if (x === undefined || x === null || x === false) e.removeAttribute(name);
      else {
        const s = x === true ? "" : String(x);
        if (e.getAttribute(name) !== s) e.setAttribute(name, s);
      }
    }
  for (const e of mine("[data-list]")) list(e, v[e.dataset.list ?? ""]);
}

/** data-if の template の直後に中身を置く・外す。替えたら true */
function when(t: HTMLTemplateElement, on: boolean): boolean {
  const n = t.content.children.length;
  if (on === t.hasAttribute("data-on")) return false;
  if (on) {
    const nodes = [...t.content.children].map(
      (c) => c.cloneNode(true) as Element,
    );
    t.after(...nodes);
    t.setAttribute("data-on", "");
    // 写しの中の data-if は閉じた形から始める
    for (const c of nodes)
      for (const inner of c.querySelectorAll<HTMLTemplateElement>(
        "template[data-if]",
      ))
        inner.removeAttribute("data-on");
  } else {
    for (let i = 0; i < n; i++) t.nextElementSibling?.remove();
    t.removeAttribute("data-on");
  }
  return true;
}

/** data-list の行を並べる。key のある行は使い回し、動かさない行は DOM から外さない */
function list(e: HTMLElement, value: unknown): void {
  const templates = [
    ...e.querySelectorAll<HTMLTemplateElement>(":scope > template"),
  ];
  const plain = templates.find((t) => !t.dataset.tpl);
  const pick = (item: Values) =>
    (typeof item.tpl === "string"
      ? templates.find((t) => t.dataset.tpl === item.tpl)
      : plain
    )?.content.firstElementChild;
  const items = Array.isArray(value) ? (value as Values[]) : [];
  const old = [...e.children].filter(
    (c) => c.localName !== "template" && c.hasAttribute("data-key"),
  ) as HTMLElement[];
  const byKey = new Map<string, HTMLElement>();
  for (const c of old) byKey.set(c.dataset.key ?? "", c);
  const next: HTMLElement[] = [];
  for (const [i, item] of items.entries()) {
    const row = pick(item);
    if (!row) continue;
    const key = item.key === undefined ? `#${i}` : String(item.key);
    let r = byKey.get(key);
    // 形 (tpl) が替わった行は使い回さない
    if (
      r &&
      (r.dataset.tpl ?? "") !== (typeof item.tpl === "string" ? item.tpl : "")
    )
      r = undefined;
    if (r) byKey.delete(key);
    else {
      r = row.cloneNode(true) as HTMLElement;
      r.dataset.key = key;
      if (typeof item.tpl === "string") r.dataset.tpl = item.tpl;
    }
    bind(r, item);
    next.push(r);
  }
  const keep = new Set(next);
  for (const c of old) if (!keep.has(c)) c.remove();
  // 並びを合わせる (行は template の直後から続けて置く)。正しい位置にある行は動かさない
  let at: Node | null = templates.at(-1)?.nextSibling ?? e.firstChild;
  for (const r of next) {
    while (at && at.nodeType !== Node.ELEMENT_NODE) at = at.nextSibling;
    if (at === r) at = r.nextSibling;
    else e.insertBefore(r, at);
  }
}
