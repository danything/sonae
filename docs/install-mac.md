# Mac に入れる

**sonae 本体も VOICEVOX のエンジンも、Mac の上でそのまま動かします** (コンテナも Docker も使わない)。Apple Silicon と Intel の両方で動きます。

```sh
curl -fsSL https://raw.githubusercontent.com/danything/sonae/main/install.sh | sudo bash
```

管理者のパスワードを聞かれます。誰もログインしていなくても動くように **LaunchDaemon** に載せ、動かす専用のユーザー `_sonae` を作るためです。
終わると <http://localhost:3030> が開きます。もう一度流せば最新のリリースに上げ直し、`sudo bash -s -- --uninstall` で外します (DB と設定は残す)。
共通のこと (ログイン・環境変数・VAPID の鍵・VOICEVOX の規約) は [install.md](install.md)。

## していること

1. 最新のリリースの `sonae-<バージョン>-darwin-<arm64|x64>.tar.gz` と `.sha256` を取って照らす (中身は下の表の `server/`)
2. `voicevox.txt` のバージョンの VOICEVOX のエンジン (Mac 用の vvpp。分けて置いてあるものはつなぐ) を
   [VOICEVOX/voicevox_engine のリリース](https://github.com/VOICEVOX/voicevox_engine/releases) から取り、sha256 を照らして展開する (2 GB ほど。入っているバージョンと同じなら取らない)
3. **揃ってから止める** (取ってこられなかったら、動いているものに触らない)。`server/` (と、取り直したときは `voicevox/`) を入れ替える
4. 動かすユーザー `_sonae` (ログインできない隠しユーザー。番号は 300〜499 の空き) が無ければ作る。`data/sonae.env` が無ければ雛形を作り、VAPID の鍵が無ければ配布物の本体 (`--vapid-key`) で作る
5. LaunchDaemon を載せて、`/health` が答えるまで待つ。ログインしている人のブラウザで開く

| 場所                                                              | 中身                                                                                                           |
| ----------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------- |
| `/Library/Application Support/sonae/server/`                      | `bin/sonae` (Native AOT の本体。.NET の実行環境は要らない)・`share/sonae/` (画面)・`voicevox.txt`・`licenses/` |
| `/Library/Application Support/sonae/voicevox/`                    | VOICEVOX のエンジン (`run` と model/ など)・入れたバージョン (`VERSION`)                                       |
| `/Library/Application Support/sonae/sonae.sh`                     | 本体を起こすスクリプト。root のもので、`_sonae` は書き換えられない                                             |
| `/Library/Application Support/sonae/data/`                        | `sonae.db`・`sonae.env`。`_sonae` だけが読み書きできる (700)                                                   |
| `/Library/Application Support/sonae/home/`                        | `_sonae` のホーム。VOICEVOX のエンジンのユーザーデータ (辞書)。消えても困らない (700)                          |
| `/Library/LaunchDaemons/io.github.danything.sonae.plist`          | sonae 本体 (`sonae.sh`)。起動したら起こし、落ちたら起こし直す                                                  |
| `/Library/LaunchDaemons/io.github.danything.sonae-voicevox.plist` | VOICEVOX のエンジン (`run --host 127.0.0.1 --port 50121`)                                                      |
| `/Library/Logs/sonae/`                                            | `sonae.log`・`voicevox.log`                                                                                    |

- 本体と VOICEVOX は `_sonae` で動きます (root では動かさない)。本体・VOICEVOX・`sonae.sh` は root のもので、`_sonae` が書けるのは `data/`・`home/`・ログだけ。外しても `_sonae` は残します (DB の持ち主のため)
- 本体は `0.0.0.0:3030` で待ち受けます (LAN のほかの機器からは `http://<名前>.local:3030`)。Linux と違って genkan は使いません。VOICEVOX はループバックの 50121 だけ
- curl で取ったファイルには「インターネットから来た」印が付かないので、Gatekeeper に止められません

## 環境変数を足す (`sonae.env`)

```sh
sudo nano "/Library/Application Support/sonae/data/sonae.env"
# 書いたら流し直す (または sudo launchctl kickstart -k system/io.github.danything.sonae)
```

置き場 (`SONAE_DATA`)・ポート・VOICEVOX の宛先などは `sonae.sh` が上書きします。書き方は [install.md](install.md#環境変数を足す-sonaeenv)。

## 確かめたこと

CI (`.github/workflows/installers.yml` の `install-macos`。GitHub の macOS のランナー、Apple Silicon) で、リリースと同じ組み方の配布物を渡して流し、
`/health` が答える・ループバックからはログインなしで開け、知らない名前では 403・VAPID の鍵ができて Web Push が有効になる・VOICEVOX のエンジンが既定の声 (剣崎雌雄) で合成できる・
sonae がエンジンにつながる・上げ直しても鍵が替わらない・外しても DB と `sonae.env` が残る、までを見ています。
Intel の Mac と、実機の Mac ではまだ流していません。
