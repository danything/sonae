import { describe, expect, test } from "bun:test";

import {
  batch,
  computed,
  effect,
  fields,
  onCleanup,
  root,
  signal,
  untrack,
} from "../../src/web/signal.ts";

describe("signal", () => {
  test("effect はすぐ走り、読んだ値が替わると走り直す", () => {
    const a = signal(1);
    const seen: number[] = [];
    const stop = effect(() => {
      seen.push(a.value);
    });
    a.value = 2;
    a.value = 2; // 同じ値では走らない
    stop();
    a.value = 3; // 止めた後は走らない
    expect(seen).toEqual([1, 2]);
  });

  test("computed は読まれたときに計算し、値が同じなら読む側を走らせない", () => {
    const a = signal(1);
    let runs = 0;
    const even = computed(() => {
      runs++;
      return a.value % 2 === 0;
    });
    const seen: boolean[] = [];
    effect(() => {
      seen.push(even.value);
    });
    a.value = 3;
    a.value = 4;
    expect(seen).toEqual([false, true]);
    expect(runs).toBe(3);
  });

  test("batch の中の書き込みは、抜けるときに 1 回だけ知らせる", () => {
    const a = signal(1);
    const b = signal(1);
    const seen: number[] = [];
    effect(() => {
      seen.push(a.value + b.value);
    });
    batch(() => {
      a.value = 2;
      b.value = 3;
    });
    expect(seen).toEqual([2, 5]);
  });

  test("ひし形の依存でも、途中の値を見ずに 1 回だけ走る", () => {
    const a = signal(1);
    const b = computed(() => a.value * 2);
    const c = computed(() => a.value * 3);
    const seen: number[] = [];
    effect(() => {
      seen.push(b.value + c.value);
    });
    a.value = 2;
    expect(seen).toEqual([5, 10]);
  });

  test("untrack と peek は依存にしない", () => {
    const a = signal(1);
    const b = signal(1);
    let runs = 0;
    effect(() => {
      runs++;
      void untrack(() => a.value);
      void b.peek();
    });
    a.value = 2;
    b.value = 2;
    expect(runs).toBe(1);
  });

  test("effect が返した関数は、走り直す前と止めるときに呼ぶ", () => {
    const a = signal(1);
    const log: string[] = [];
    const stop = effect(() => {
      const v = a.value;
      log.push(`run ${v}`);
      return () => log.push(`clean ${v}`);
    });
    a.value = 2;
    stop();
    expect(log).toEqual(["run 1", "clean 1", "run 2", "clean 2"]);
  });

  test("root の dispose は中の effect と onCleanup をまとめて止め、effect の中の effect は走り直すたびに止まる", () => {
    const a = signal(1);
    const b = signal(1);
    const log: string[] = [];
    const dispose = root((d) => {
      onCleanup(() => log.push("root"));
      effect(() => {
        const v = a.value;
        effect(() => {
          log.push(`inner ${v} ${b.value}`);
        });
      });
      return d;
    });
    b.value = 2;
    a.value = 2;
    b.value = 3;
    dispose();
    b.value = 4;
    expect(log).toEqual([
      "inner 1 1",
      "inner 1 2",
      "inner 2 2",
      "inner 2 3",
      "root",
    ]);
  });

  test("effect の中で書いた値も、続けて知らせる", () => {
    const a = signal(1);
    const b = signal(0);
    const seen: number[] = [];
    effect(() => {
      b.value = a.value * 10;
    });
    effect(() => {
      seen.push(b.value);
    });
    a.value = 2;
    expect(seen).toEqual([10, 20]);
  });

  test("fields はクラスのフィールドを読むと依存に、書くと知らせる値にする", () => {
    class Box {
      declare n: number;
      constructor() {
        fields(this, { n: 1 });
      }
    }
    const box = new Box();
    const seen: number[] = [];
    effect(() => {
      seen.push(box.n);
    });
    box.n = 5;
    expect(seen).toEqual([1, 5]);
    expect(Object.keys(box)).toEqual(["n"]);
  });
});
