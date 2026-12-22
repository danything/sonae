/**
 * 読み上げの声 (VOICEVOX の話者) の型と字 (docs/design.md の 2.4)。選べるキャラクターと既定の声は、サーバー (src/Sonae/Voicevox.cs の `Voices`) が決める
 */

/** 選べる声 1 つ (キャラクターとスタイルの組。id は VOICEVOX のスタイルの id) */
export interface Voice {
  id: number;
  /** キャラクターの名前 (クレジットに使う) */
  name: string;
  style: string;
}

/** 声の情報 (`GET /api/speech`) */
export interface SpeechInfo {
  /** VOICEVOX のエンジンにつながっている */
  available: boolean;
  /** まだ選んでいないときの声 (剣崎雌雄) */
  defaultSpeaker: number;
  /** この家で読む声 (サーバーに 1 つ。全部の端末で同じ) */
  voice: number;
  voices: Voice[];
  /** 公開モードだけ。読みやエンジンが変わると変わる。音の URL に付けて、CDN とブラウザに覚えさせた古い音を使わないようにする */
  rev?: string;
}

/** クレジット (「VOICEVOX:剣崎雌雄」)。出典と注意の窓に、読む声を出す */
export const creditOf = (v: Pick<Voice, "name">) => `VOICEVOX:${v.name}`;

/** 選択肢の表示 (「剣崎雌雄 (ノーマル)」) */
export const voiceLabel = (v: Voice) => `${v.name} (${v.style})`;
