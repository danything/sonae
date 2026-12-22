/** 公開モード (サーバーの SONAE_PUBLIC=on) で開いているか。サーバーが `<html data-public>` を付ける (docs/design.md の 2.15) */
export const isPublic = (): boolean =>
  globalThis.document?.documentElement.hasAttribute("data-public") === true;
