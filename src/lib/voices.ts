/**
 * 読み上げの声 (VOICEVOX の話者) の決まり (docs/design.md の 2.4)。画面とサーバー (src/Sonae/Voicevox.cs) の両方が持つ (変えるときは両方)。
 *
 * 選べるのは、キャラクターの利用規約を読んで、クレジット (「VOICEVOX:<名前>」) を出すだけで
 * この使い方 (アプリ・会社が公開するソフトウェアの中での読み上げ) ができると確かめたものだけ
 * (2026-11-14 に、エンジン 0.26.1 の 44 人の規約を読んだ)。名前とスタイルはエンジンの `/speakers` から取り、
 * ここには話者の uuid だけを持つ。エンジンが新しく足したキャラクターは、規約を読んでここに足すまで出さない。
 *
 * 外したもの (企業が関わる利用・商用利用に事前の確認や申請が要る、または法人の利用を許していない):
 * 青山龍星・もち子さん・後鬼・No.7・Voidoll・ぞん子・ユーレイちゃん・猫使アル・猫使ビィ・夜語トバリ・
 * 暁記ミタマ・里石ユカ。琴詠ニアは詳しい規約の本文が見つからず、確かめられないので外した。
 */

/** 既定の声: 剣崎雌雄 (ノーマル)。公式の紹介は「安心感のある落ち着いた声」 */
export const DEFAULT_SPEAKER = 21;

/** 選べるキャラクター (話者の uuid) */
export const ALLOWED_SPEAKERS: ReadonlySet<string> = new Set([
  "7ffcb7ce-00ec-4bdc-82cd-45a8889e43ff", // 四国めたん
  "388f246b-8c41-4ac1-8e2d-5d79f3ff56d9", // ずんだもん
  "35b2c544-660e-401e-b503-0e14c635303a", // 春日部つむぎ
  "3474ee95-c274-47f9-aa1a-8322163d96f1", // 雨晴はう
  "b1a81618-b27b-40d2-b0ea-27a9ad408c4b", // 波音リツ
  "c30dc15a-0992-4f8d-8bb8-ad3b314e6a6f", // 玄野武宏
  "e5020595-5c5d-4e87-b849-270a518d0dcf", // 白上虎太郎
  "8eaad775-3119-417e-8cf4-2a10bfd592c8", // 冥鳴ひまり
  "481fb609-6446-4870-9f46-90c4dd623403", // 九州そら
  "1a17ca16-7ee5-4ea5-b191-2f02ace24d21", // 剣崎雌雄
  "67d5d8da-acd7-4207-bb10-b5542d3a663b", // WhiteCUL
  "468b8e94-9da4-4f7a-8715-a22a48844f9e", // ちび式じい
  "0693554c-338e-4790-8982-b9c6d476dc69", // 櫻歌ミコ
  "a8cc6d22-aad0-4ab8-bf1e-2f843924164a", // 小夜/SAYO
  "882a636f-3bac-431a-966d-c5e6bba9f949", // ナースロボ＿タイプＴ
  "471e39d2-fb11-4c8c-8d89-4b322d2498e0", // †聖騎士 紅桜†
  "0acebdee-a4a5-4e12-a695-e19609728e30", // 雀松朱司
  "7d1e7ba7-f957-40e5-a3fc-da49f769ab65", // 麒ヶ島宗麟
  "ba5d2428-f7e0-4c20-ac41-9dd56e9178b4", // 春歌ナナ
  "1f18ffc3-47ea-4ce0-9829-0576d03a7ec8", // 中国うさぎ
  "04dbd989-32d0-40b4-9e71-17c920f2a8a9", // 栗田まろん
  "dda44ade-5f9c-4a3a-9d2c-2a976c7476d9", // あいえるたん
  "287aa49f-e56b-4530-a469-855776c84a8d", // 満別花丸
  "4614a7de-9829-465d-9791-97eb8a5f9b86", // 中部つるぎ
  "3b91e034-e028-4acb-a08d-fbdcd207ea63", // 離途
  "0b466290-f9b6-4718-8d37-6c0c81e824ac", // 黒沢冴白
  "80802b2d-8c75-4429-978b-515105017010", // 東北ずん子
  "1bd6b32b-d650-4072-bbe5-1d0ef4aaa28b", // 東北きりたん
  "ab4c31a3-8769-422a-b412-708f5ae637e8", // 東北イタコ
  "3be49e15-34bb-48a0-9e2f-9b80c96e9905", // あんこもん
  "0d1745d9-ba28-4bf1-b792-3e670ee980ee", // ブイブイ・コバコ
]);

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
  /** まだ選んでいないときの声 (剣崎雌雄、`DEFAULT_SPEAKER`) */
  defaultSpeaker: number;
  /** この家で読む声 (サーバーに 1 つ。全部の端末で同じ) */
  voice: number;
  voices: Voice[];
}

/** クレジット (「VOICEVOX:剣崎雌雄」)。出典と注意の窓に、読む声を出す */
export const creditOf = (v: Pick<Voice, "name">) => `VOICEVOX:${v.name}`;

/** 選択肢の表示 (「剣崎雌雄 (ノーマル)」) */
export const voiceLabel = (v: Voice) => `${v.name} (${v.style})`;
