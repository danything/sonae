/**
 * 画面の試験の DOM (happy-dom)。ほかの試験 (window が無い前提のもの) と混ざらないよう、使う試験のファイルの中だけで生やし、
 * そのファイルが終わったら外す
 */
import { GlobalRegistrator } from "@happy-dom/global-registrator";
import { afterAll } from "bun:test";

export function useDom(url = "http://localhost/"): void {
  if (!GlobalRegistrator.isRegistered) GlobalRegistrator.register({ url });
  afterAll(async () => {
    if (GlobalRegistrator.isRegistered) await GlobalRegistrator.unregister();
  });
}
