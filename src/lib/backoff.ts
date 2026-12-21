/**
 * 張り直しの間隔。画面の SSE (`src/web/state/live.ts`) が使う (サーバーの情報源は src/Sonae/Sources/Core.cs の Backoff。同じ決まり)。
 * 指数のバックオフに揺らぎを足す (既定は 1 秒から倍々、上限 30 秒、full jitter)。
 */
export class Backoff {
  private attempt = 0;
  constructor(
    private readonly min = 1_000,
    private readonly max = 30_000,
    private readonly random: () => number = Math.random,
  ) {}
  /** 次に待つ時間 (ミリ秒) */
  next(): number {
    const cap = Math.min(this.max, this.min * 2 ** this.attempt);
    this.attempt = Math.min(this.attempt + 1, 30);
    return Math.round(this.random() * cap);
  }
  reset(): void {
    this.attempt = 0;
  }
}
