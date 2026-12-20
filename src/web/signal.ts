/**
 * 小さな自前のリアクティブ (Svelte の `$state`・`$derived`・`$effect` の代わり)。
 *
 * - `signal(v)` は読み書きできる値。`.value` で読むと、いま走っている `computed`・`effect` の依存になる。`.peek()` は依存にしない
 * - `computed(fn)` は読まれたときに、依存が替わっていれば計算し直す (値が同じなら、それを読む側は走り直さない)
 * - `effect(fn)` はすぐ走り、依存が替わるたびに走り直す。`fn` が返す関数は、走り直す前と止めるときに呼ぶ
 * - `batch(fn)` の中で書いた値は、抜けるときにまとめて知らせる。外で書けば、書いたその場で走る (同期)
 * - `root(fn)` は持ち主の枠。中で作った effect は、返す dispose でまとめて止まる。effect の中で作った effect は、走り直すたびに止まる
 */

type Cleanup = () => void;

/** 片付けを持つもの (root と effect と computed) */
class Owner {
  cleanups: Cleanup[] = [];
  dispose(): void {
    const list = this.cleanups.splice(0);
    for (let i = list.length - 1; i >= 0; i--) list[i]?.();
  }
}

/** 依存を読む計算 (computed と effect) */
abstract class Computation extends Owner {
  deps = new Map<Source, number>();
  abstract notify(): void;
  /** 依存を読み直しながら走らせる */
  track<T>(fn: () => T): T {
    for (const d of this.deps.keys()) d.observers.delete(this);
    this.deps.clear();
    this.dispose();
    return within(this, fn);
  }
  /** 前に読んだときから、どれかの依存の値が替わったか */
  changed(): boolean {
    for (const [d, v] of this.deps) {
      if (d instanceof ComputedNode) d.refresh();
      if (d.version !== v) return true;
    }
    return false;
  }
}

class Source {
  version = 0;
  observers = new Set<Computation>();
  read(): void {
    if (tracking && !tracking.deps.has(this)) {
      tracking.deps.set(this, this.version);
      this.observers.add(tracking);
    }
  }
}

let tracking: Computation | null = null;
/** `c` を、読んだ値の依存を集める先と持ち主にして走らせる */
function within<T>(c: Computation, fn: () => T): T {
  const [t, o] = [tracking, owner];
  tracking = c;
  owner = c;
  try {
    return fn();
  } finally {
    tracking = t;
    owner = o;
  }
}
let owner: Owner | null = null;
let depth = 0;
let flushing = false;
const pending = new Set<EffectNode>();

function flush(): void {
  if (flushing) return;
  flushing = true;
  try {
    for (let e = first(); e; e = first()) {
      pending.delete(e);
      e.run();
    }
  } finally {
    flushing = false;
  }
}
const first = () => pending.values().next().value;

export interface ReadSignal<T> {
  readonly value: T;
  /** 依存にせずに読む */
  peek(): T;
}
export interface Signal<T> extends ReadSignal<T> {
  value: T;
}

class SignalNode<T> extends Source implements Signal<T> {
  constructor(private v: T) {
    super();
  }
  get value(): T {
    this.read();
    return this.v;
  }
  set value(next: T) {
    if (Object.is(next, this.v)) return;
    this.v = next;
    this.version++;
    depth++;
    try {
      for (const o of [...this.observers]) o.notify();
    } finally {
      depth--;
    }
    if (depth === 0) flush();
  }
  peek(): T {
    return this.v;
  }
}

class ComputedNode<T> extends Source implements ReadSignal<T> {
  private v: T | undefined;
  private dirty = true;
  private ready = false;
  private calc = new (class extends Computation {
    constructor(private node: ComputedNode<T>) {
      super();
    }
    notify(): void {
      this.node.stale();
    }
  })(this);
  constructor(private fn: () => T) {
    super();
  }
  stale(): void {
    if (this.dirty) return;
    this.dirty = true;
    for (const o of [...this.observers]) o.notify();
  }
  refresh(): void {
    if (!this.dirty) return;
    this.dirty = false;
    if (this.ready && !this.calc.changed()) return;
    const next = this.calc.track(this.fn);
    if (!this.ready || !Object.is(next, this.v)) {
      this.v = next;
      this.version++;
    }
    this.ready = true;
  }
  get value(): T {
    this.refresh();
    this.read();
    return this.v as T;
  }
  peek(): T {
    this.refresh();
    return this.v as T;
  }
}

class EffectNode extends Computation {
  private ran = false;
  private done = false;
  constructor(private fn: () => void | Cleanup) {
    super();
  }
  notify(): void {
    if (!this.done) pending.add(this);
  }
  run(): void {
    if (this.done || (this.ran && !this.changed())) return;
    this.ran = true;
    const out = this.track(this.fn);
    if (typeof out === "function") this.cleanups.push(out);
  }
  stop(): void {
    this.done = true;
    pending.delete(this);
    for (const d of this.deps.keys()) d.observers.delete(this);
    this.deps.clear();
    this.dispose();
  }
}

export const signal = <T>(v: T): Signal<T> => new SignalNode(v);

export const computed = <T>(fn: () => T): ReadSignal<T> => new ComputedNode(fn);

/** すぐ走らせ、依存が替わるたびに走り直す。止める関数を返す (持ち主が止まるときにも止まる) */
export function effect(fn: () => void | Cleanup): Cleanup {
  const e = new EffectNode(fn);
  const stop = () => e.stop();
  owner?.cleanups.push(stop);
  e.run();
  return stop;
}

/** 中で書いた値を、抜けるときにまとめて知らせる */
export function batch<T>(fn: () => T): T {
  depth++;
  try {
    return fn();
  } finally {
    depth--;
    if (depth === 0) flush();
  }
}

/** 依存にせずに走らせる */
export function untrack<T>(fn: () => T): T {
  const t = tracking;
  tracking = null;
  try {
    return fn();
  } finally {
    tracking = t;
  }
}

/** 持ち主の枠を作る。中で作った effect と onCleanup は、`fn` に渡す dispose でまとめて止まる */
export function root<T>(fn: (dispose: Cleanup) => T): T {
  const o = new Owner();
  const [t, prev] = [tracking, owner];
  tracking = null;
  owner = o;
  try {
    return fn(() => o.dispose());
  } finally {
    tracking = t;
    owner = prev;
  }
}

/** いまの持ち主 (root・effect) が止まるときに呼ぶ */
export function onCleanup(fn: Cleanup): void {
  owner?.cleanups.push(fn);
}

/**
 * `target` に、読むと依存になり書くと知らせる値を生やす (Svelte の `$state` のクラスのフィールドの代わり)。
 * クラスでは `declare quakes: Quake[];` と型だけ書き、コンストラクタで `fields(this, { quakes: [] })` と呼ぶ
 */
export function fields<T extends object>(target: object, init: T): void {
  for (const [name, v] of Object.entries(init)) {
    const s = signal<unknown>(v);
    Object.defineProperty(target, name, {
      get: () => s.value,
      set: (next: unknown) => {
        s.value = next;
      },
      enumerable: true,
      configurable: true,
    });
  }
}
