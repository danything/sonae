import type {
  Advisory,
  AshWindow,
  Eew,
  ForeignReport,
  LongPeriod,
  QuakeReport,
  SourceId,
  SourceStatus,
  Status,
  TsunamiArea,
  TsunamiObservation,
  TyphoonProbability,
  Volcano,
  WarningOutlook,
  WeatherInfo,
  WeatherWarning,
} from "#lib/model.ts";

/** 1 つの情報源の、1 つの報。まとめ方 (新旧の判定) は merge.ts がする */
export type EewReport = Omit<Eew, "sources" | "updatedAt"> & {
  source: "wolfx" | "p2p" | "axis";
  /**
   * 警報の電文 (AXIS)。報数が警報だけの数え方で、予報の報数と比べられない。merge.ts は報数で新旧を決めず、
   * 警報になったことと地域だけを足す
   */
  warningTelegram?: true;
};

export interface QuakeIncoming {
  type: "quake";
  eventId?: string;
  status: Status;
  report: QuakeReport;
}

export interface TsunamiReport {
  code: "VTSE41" | "VTSE51" | "VTSE52" | "P2P552";
  source: "jma" | "jma-bosai-eqvol" | "p2p" | "wolfx";
  eventIds: string[];
  status: Status;
  infoType: "発表" | "訂正" | "取消";
  reportedAt: string;
  headline?: string;
  /** 予報区の状態。VTSE52 には無い (undefined)。P2P の解除と Wolfx の取消は空の並び */
  areas?: TsunamiArea[];
  observations: TsunamiObservation[];
}

export type Normalized =
  | { type: "eew"; report: EewReport }
  | QuakeIncoming
  | { type: "tsunami"; report: TsunamiReport }
  | { type: "advisory"; advisory: Omit<Advisory, "updatedAt" | "cancelled"> }
  | {
      type: "volcano";
      volcano: Omit<Volcano, "updatedAt" | "cancelled">;
      /** 降灰予報の範囲 (地図に描く)。一覧の報とは別の表に置く (`Store.volcanoAsh`) */
      ash?: AshWindow[];
    }
  | { type: "foreign"; report: ForeignReport }
  | { type: "longperiod"; report: LongPeriodReport }
  | { type: "warning"; warning: Omit<WeatherWarning, "updatedAt"> }
  | { type: "weather"; info: Omit<WeatherInfo, "updatedAt" | "cancelled"> }
  | { type: "outlook"; outlook: Omit<WarningOutlook, "updatedAt"> }
  /** 台風の暴風域に入る確率 (台風ごとに、いちばん新しい報だけを持つ) */
  | {
      type: "typhoonprob";
      infoType: "発表" | "訂正" | "取消";
      probability: TyphoonProbability;
    }
  /** 原文を保存するだけで、読まない電文 (取る種別のうち、中身を使わないもの) */
  | { type: "other"; code: string };

/** 長周期地震動に関する観測情報の 1 つの報。まとめ方は merge.ts */
export type LongPeriodReport = Omit<
  LongPeriod,
  "id" | "cancelled" | "updatedAt"
>;

/** 情報源から受けたもの。body は原文 (Wolfx は原文を残さないので body が無い) */
export interface Incoming {
  source: SourceId;
  /** 情報源の中での重複の除去の鍵 (気象庁は Atom の id、P2P は id。Wolfx は種類ごとに wolfx-json.ts で、AXIS は axis-json.ts・axis-jmx.ts で作る) */
  key: string;
  code: string;
  body?: string;
  items: Normalized[];
  /** 読めなかったときの理由 (原文だけ残す) */
  error?: string;
}

export interface Source {
  id: SourceId;
  /** 止めるまで受け続ける。切れたら自分で張り直す */
  run(signal: AbortSignal): Promise<void>;
  status(): SourceStatus;
}

export interface SourceContext {
  emit(m: Incoming): void;
  /** もう受けた鍵か (取り直さないため) */
  seen(source: SourceId, key: string): boolean;
  onStatus?(s: SourceStatus): void;
}
