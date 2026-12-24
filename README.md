# sonae

地震・津波・火山・気象の情報を家のサーバーで受けて、ブラウザで見たり、Web Push や Discord・Slack の Webhook で通知を受けたりするアプリ。
自分と家族のために、自分のサーバーに 1 つ立てて使う (セルフホスト)。家の LAN からはログインなしで、外からは OIDC のログインで開く。立てなくても、誰でも無料で使える公開のサービス https://sn.doany.io/ がある (広告や課金は付けない。[docs/design.md の 1 章](docs/design.md#1-目的と範囲))。

<p align="center">
  <img src="docs/images/demo-anim.avif" alt="緊急地震速報 (警報) を受けると、右の列が詳しい内容に替わって先頭に最大予測震度と地域ごとの予測震度の赤い箱が出て、地図が震源と警報の地域を示し、OS の通知が出る。読み上げている間は地図の左下に「読み上げ中断」が出る。続いてその地震の情報を読み上げ始めると、詳しい内容が替わって地図が各地の震度で塗られる" width="720">
</p>

**音声つきの動画** (55 秒・1.9 MB): 試験用のデータで、緊急地震速報 → 地震の情報 → 津波注意報を受けたところ。チャイム → OS の通知 → 読み上げの流れと、読み上げ始めた報の詳しい内容が自動で開くようす、読み上げ中断のボタン、地図・一覧・吹き出しの動きが分かる。

https://github.com/user-attachments/assets/18562868-c1cd-46c3-adf2-664088f2ea77

[docs/images/demo.mp4](https://raw.githubusercontent.com/danything/sonae/main/docs/images/demo.mp4) (落として開く)

<table>
  <tr>
    <td align="center"><img src="docs/images/map.webp" alt="地図と一覧" width="380"><br><sub><b>地図と一覧</b> — 津波注意報の海岸と気象の警報・注意報を地図に、全部の種類を新しい順に 1 本の一覧に。地図の左下に小さな強震モニタ</sub></td>
    <td align="center"><img src="docs/images/detail.webp" alt="詳しい内容" width="380"><br><sub><b>詳しい内容</b> — 行を押すと、震源・M・各地域の震度。地図も各地の震度で塗り、観測点ごとの震度を丸で置く</sub></td>
    <td align="center"><img src="docs/images/notify.webp" alt="通知の窓の先頭。住んでいる地域 (千葉県千葉市)・ほかの地域・お出かけ先と、緊急地震速報・地震・津波・火山の 3 択と、それぞれ何を知らせるかの 1 文" width="380"><br><sub><b>通知</b> — 種類ごとに全国・住んでいる地域と現在地・知らせないを選ぶ。音と読み上げ・Web Push・Webhook も</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="docs/images/phone-map.webp" alt="スマホの地図" width="190"><br><sub><b>スマホ</b> — 地図が画面いっぱいに。下に選んだものの 1 行と 5 つのタブ</sub></td>
    <td align="center"><img src="docs/images/phone-list.webp" alt="スマホの一覧" width="190"><br><sub><b>スマホの一覧</b> — 地図を上に残し、その下で一覧を巻く。種類のチップは下に</sub></td>
    <td></td>
  </tr>
</table>

動画と画面は、試験用のデータ (気象庁のサンプル電文を書き換えた作り物と、手で組んだ緊急地震速報) を入れて撮った。実際の地震ではない。画面の地図の左下の小さな強震モニタだけは、撮ったときの防災科研の画像 (出典: 防災科学技術研究所 強震モニタ・長周期地震動モニタ)。
読み上げの声は「VOICEVOX:剣崎雌雄」([利用規約](https://frontier.creatia.cc/fanclubs/413/posts/4507))。
動画の OS の通知は、撮ったブラウザ (ヘッドレス) に出す場所が無いので、sonae が出そうとした通知と同じ見出しと本文を、画面の右下に通知の形で描いている。

作りは [docs/design.md](docs/design.md)、画面は [docs/ui.md](docs/ui.md)、地図の層と出典は [docs/map.md](docs/map.md) に書いてある。

- 名前は「備え」から。地震を待つのではなく、来たときに慌てないためのもの。
- [Zero Quake](https://github.com/0Quake/Zero-Quake) の機能を参考にした。コードは読んでも写してもいない (一から書いている)。
- 地震・津波・火山 (噴火速報・噴火警報)・気象 (警報・注意報など) の情報は気象庁 (防災情報 XML) から受ける。XML が取れない間は、警報・注意報と気象防災速報・津波・噴火警報・噴火速報を気象庁ホームページから受ける。
  地震・津波と緊急地震速報は P2P地震情報・Wolfx Project からも、海外の地震は USGS・EMSC・GeoNet・中央氣象署 (台湾、授権碼があるとき) から、太平洋の津波の参考情報は PTWC (米国) と気象庁ホームページ (国際津波関連情報) から受ける。画面には必ず出典と「公式の情報を優先してください」という注意文を出す。緊急地震速報と地震情報の一部は、家庭で AXIS に登録してトークンを入れれば AXIS からも受ける。気象庁の情報は加工して出しているので、その旨も書く。
- 地図には、台湾の観測点のいまの揺れ (ExpTech の [TREM](https://exptech.dev) の RTS。非公式) と、有志の観測点のいまの揺れ (Wolfx Project の [SeisJS](https://seis.wolfx.jp/)。非公式) を点の色で出す。地図に出すだけで、一覧・音・読み上げ・通知では知らせない。
- 地図には、気象庁の火山の監視カメラ (49 火山の 95 台) の印も置く。押すと、気象庁ホームページのいちばん新しい画像を出す (画像は sonae のサーバーが気象庁から取って中継する)。
- 防災科研のリアルタイム震度 (長周期地震動モニタの画像) を、地図の左下の小さな強震モニタ (既定で出す。× で隠せる。緊急地震速報の間は出す) と「強震モニタ」の窓で見られる。画像は見る人のブラウザが防災科研から直接読み、sonae のサーバーは取得も中継もしない (防災科研の利用条件に沿う形。[docs/design.md の「入れない」](docs/design.md#情報源の判断))。
- 国や自治体が YouTube で流しているライブカメラ (九州地方整備局・杉並区・東京都港湾局の 7 台) の印も置き、押すと YouTube の埋め込みのプレーヤーで見られる。配信中かはサーバーが YouTube Data API で確かめるので、キー (`YOUTUBE_API_KEY`) が無ければリンクだけを出す。プライバシーポリシーは `/privacy` (ログインなしで開ける)。
- 地図の右下の「重ねる」で、気象庁の雨雲 (いま。いまと 3 時間先までの予測を自動で順に見せる形も)・今後の雨 (降水短時間予報)・雷・竜巻・今後の雪 (積雪の深さ・降雪量)・キキクル (土砂・大雨・浸水・洪水の危険度) か、国土地理院のハザードマップポータルサイトのハザードマップ (洪水・内水・高潮・津波・土砂災害)・活断層・防災科研の J-SHIS (揺れの確率・地盤の揺れやすさ) を 1 つ重ねられる。線状降水帯の雨域と台風の予報円・暴風警戒域は、出ている間いつも描く。海上保安庁の海しるの海底地殻変動観測点・海域火山・海上保安部署と潮汐推算 (API のキーがあるとき) と、国土交通省の「通れるマップ」の災害時の通行止めと通れた道 (目安。寄せると薄くし、大きく寄せると隠す) も地図に出す。通行止めと通れた道は、道路局のページから自動で見つけたときか、URL を登録したときに出す。

知らせる条件は、緊急地震速報・地震・津波・火山・気象のそれぞれで「全国のものを知らせる」「住んでいる地域と現在地のものだけ」「知らせない」から選ぶ。地震は、知らせる震度も選ぶ。
地域は、職場や実家なども足せる (合わせて 5 つまで)。ログインしていれば、選んだものは自分の端末どうしでそろう。
ほかの段 (注意報も知らせるかなど) は決めてあり、選んだもので何を知らせるかを画面に 1 文で出す ([docs/design.md の 2.4](docs/design.md#24-web-push) の表)。
特別警報にあたるもの (気象の特別警報・大津波警報・噴火警報 (レベル 4・5)) と、南海トラフ地震臨時情報・南海トラフ地震関連解説情報 (定例外)・後発地震注意情報は、「知らせない」を選んでもいつも知らせる。

開いている画面では、条件に合う情報を短い音と読み上げで知らせる (「オフ」「通知音だけ」「読み上げも」から選ぶ)。読み上げの声は [VOICEVOX](https://voicevox.hiroshiba.jp/) (CORE) で作る (声は「VOICEVOX:剣崎雌雄」)。
使うものは sonae のイメージと配布物に入っていて、合成は sonae が起こす子プロセスでする ([docs/design.md の 2.4 の「読み上げ」](docs/design.md#読み上げ-voicevox))。
使えないときは、ブラウザの読み上げで同じ文を読む。

タブを閉じていても、条件に合う情報を Web Push でブラウザに届ける。Discord や Slack の Incoming Webhook の URL を「通知」に足せば、同じ情報を同じ見出しと本文でチャンネルにも送る (Home Assistant のような、JSON を受ける送り先にも送れる。[docs/push.md の「Webhook」](docs/push.md#webhook))。

## 1 行で入れる

**1 行で sonae が立ち上がり、ブラウザが開く。** clone は要らない。

```sh
# Linux (x86_64。Docker は先に入れておく)
curl -fsSL https://raw.githubusercontent.com/danything/sonae/main/install.sh | bash
# Mac (Apple Silicon・Intel。管理者のパスワードを聞かれる)
curl -fsSL https://raw.githubusercontent.com/danything/sonae/main/install.sh | sudo bash
```

```powershell
# Windows (x64。管理者の PowerShell で)
irm https://raw.githubusercontent.com/danything/sonae/main/install.ps1 | iex
```

- Linux は Docker Compose で動かす。Mac と Windows はコンテナを使わず、配布物の本体 (Native AOT の実行ファイル) をそのまま動かす (Mac は専用のユーザー `_sonae` の LaunchDaemon、Windows は LOCAL SERVICE のタスク)
- 開くのは、Mac・Windows は <http://localhost:3030>、Linux は <http://sonae.localhost> (genkan。genkan を入れられないときと、LAN のほかの機器からは `http://<IP>:3030`)。もう一度流せば最新に上げ直し、`--uninstall` (Windows は `-Uninstall`) で止めて外す (DB と設定は残す。Linux はコンテナを止めて消すだけ)
- **家の LAN (とそのマシンのブラウザ) からは、ログインなしで開ける** (`sonae.env` の `TRUSTED_NETWORKS`)。その中の誰でも設定を変えられるので、家の外からも開くならログイン (OIDC) を足す。http の LAN の IP で開いた端末では Web Push は使えない
- https の前段 (リバースプロキシ) の後ろに置くなら、`sonae.env` に `PUBLIC_URL` と `ORIGIN` を同じ値で書く ([docs/install.md の「https の前段を置く」](docs/install.md#https-の前段を置く))
- 置き場・環境変数・ログイン・誰でも見られる公開モード・VOICEVOX の規約は [docs/install.md](docs/install.md) ([Mac](docs/install-mac.md)・[Windows](docs/install-windows.md))

## Kubernetes に立てる (Helm chart)

Kubernetes には Helm chart で入れる (セルフホストの考え方は [docs/design.md の 1 章](docs/design.md#1-目的と範囲))。
chart はリリースのたびに `oci://ghcr.io/danything/charts/sonae` に出る。中身は sonae・Service・HTTPRoute か Ingress・PVC・NetworkPolicy と、更新の前にイメージを取っておく Job で、値の意味は [charts/sonae/values.yaml](charts/sonae/values.yaml) のコメントに書いてある。

1. OIDC の IdP にクライアントを作り、リダイレクト URI `https://<ホスト名>/auth/callback` を登録する (Entra ID なら [docs/entra.md](docs/entra.md))。ロール `admin` (`sonae.oidc.role` で替えられる) を持つ人だけが開ける。
2. 秘密を Secret に入れる。chart は Secret を作らない。

   ```sh
   kubectl create namespace sonae
   kubectl -n sonae create secret generic sonae-secrets \
     --from-literal=oidc-client-secret=<クライアントシークレット>
   # 任意: Web Push の VAPID の秘密鍵 (docs/push.md)・台湾の中央氣象署の授権碼 (docs/cwa.md)・海しるの API のキー (docs/design.md の 2.11)・YouTube Data API のキー (2.13)・AXIS のトークン (docs/install.md)
   #   --from-file=vapid-private-jwk=vapid.jwk --from-literal=cwa-api-key=<授権碼> --from-literal=msil-api-key=<キー> --from-literal=youtube-api-key=<キー> --from-literal=axis-token=<トークン>
   ```

3. 値を書いて入れる。

   ```yaml
   # my-values.yaml
   sonae:
     oidc:
       issuer: https://login.microsoftonline.com/<テナントの ID>/v2.0
       clientId: <クライアントの ID>
   secrets:
     name: sonae-secrets
   httpRoute:
     enabled: true
     parentRefs:
       - name: <Gateway の名前>
         namespace: <Gateway の名前空間>
     hostnames:
       - sonae.example.com
   ```

   ```sh
   helm install sonae oci://ghcr.io/danything/charts/sonae -n sonae -f my-values.yaml
   ```

- 公開の URL (`PUBLIC_URL`・`ORIGIN`) は、書かなければ `httpRoute.hostnames` か `ingress.hosts` の先頭に `https://` を付けたもの。違うときは `sonae.publicUrl` に書く。
- OIDC の 3 つ (issuer・client id・Secret の `oidc-client-secret`) が揃わないと、画面は開かず `/health` だけ答える。ただし `secrets.name` の Secret に `oidc-client-secret` が無いと、Pod が起動しない。chart は `TRUSTED_NETWORKS` を書かない (書くなら `sonae.extraEnv`。[docs/install.md の「ログイン」](docs/install.md#ログイン))。
- VAPID の鍵が無ければ Web Push を切って動く。授権碼が無ければ中央氣象署の受信だけを、海しるのキーが無ければ海しるの点だけを、YouTube のキーが無ければライブカメラの再生だけを、AXIS のトークンが無ければ AXIS の受信だけを切って動く。災害時の通行止めは、国土交通省 道路局のページから通れるマップを自動で見つけて出す。`sonae.roadGeojson` は見つからない災害のための予備で、自動の発見を切るなら `sonae.extraEnv` に `SONAE_ROAD_DISCOVER=off` を書く (docs/design.md の 2.12)。
- 既定の `image.tag` は `latest` (main に中身の変更が入るたびに動く)。固定するなら `ghcr.io/danything/sonae` のバージョンのタグ (`0.9.0` など) か、コミットの sha のタグを書く。
- Ingress を使うなら `ingress.enabled: true` と `ingress.hosts`。SSE (`/api/stream`) が切れないよう、前段の読み込みのタイムアウトを長くする。
- PVC は既定で Argo CD に消させない注釈が付く (`persistence.protectFromPruning`)。
- 外向きを絞る NetworkPolicy (`networkPolicy.egress.enabled`) は既定で出さない。DNS の Pod のラベルがクラスタで違うため。出すとプライベートのアドレスを閉じるので、家の LAN の Webhook の送り先 (Home Assistant など) は `networkPolicy.egress.extraTo` に足す。

このリポジトリの持ち主の本番 (`s.doany.io`。家の Talos のクラスタ) も同じ chart で出している。値は [deploy/application.yaml](deploy/application.yaml) の `helm.valuesObject`。

## 開発

依存はホストに入れず、コンテナの中で動かす。サーバーは .NET (Native AOT、`src/Sonae`)、画面は RazorSlices と TypeScript (`src/web`)。

```sh
docker compose up --build    # https://sonae.localhost (genkan 経由)
# サーバーの整形・ビルド・試験
docker run --rm -v "$PWD:/w" -w /w mcr.microsoft.com/dotnet/sdk:11.0 sh -c 'dotnet format Sonae.slnx --verify-no-changes && dotnet build Sonae.slnx && dotnet run --project tests/Sonae.Tests --no-build'
# 画面の TS: lint と整形の確認・型 (bun check)・試験・組む
docker run --rm -v "$PWD:/w" -w /w oven/bun:1.5.0 sh -c 'bun i && bun run lint && bun run check && bun test tests && bun run build'
```

docker の代わりに `wslc` と `wslc-compose` でもよい。

手元ではログインを飛ばす (`AUTH_DISABLED=1`、compose.yml)。本番のログインの設定は [docs/entra.md](docs/entra.md)。
Web Push は VAPID の鍵が無ければ切って動く。鍵の作り方と入れ方は [docs/push.md](docs/push.md)。

起動すると気象庁・P2P地震情報・Wolfx・USGS・PTWC・EMSC・気象庁ホームページ (国際津波)・GeoNet・ExpTech TREM・Wolfx SeisJS (と、授権碼があれば中央氣象署、キーがあれば海しると YouTube Data API、トークンがあれば AXIS) と、国土交通省 (道路局のページと、見つけた通れるマップ) に実際につなぐ。台湾の中央氣象署の授権碼の取り方は [docs/cwa.md](docs/cwa.md)。画面だけ触りたいときは `SONAE_RECEIVE=off` で止める。緊急地震速報の訓練・試験も一覧と地図に出すときは `SONAE_TRAINING=on` (知らせはしない)。

## ライセンス

[AGPL-3.0](LICENSE)。下の VOICEVOX ONNX Runtime・声のモデルと組み合わせて配ることは、追加で許可している (AGPL 第 7 条。LICENSE の末尾)。

イメージと配布物には、読み上げの声のために、AGPL ではないものも入っている。[VOICEVOX ONNX Runtime](https://github.com/VOICEVOX/voicevox_resource/blob/main/onnxruntime/README.md) と[声のモデル](https://github.com/VOICEVOX/voicevox_vvm/blob/main/TERMS.txt) (VVM) は独自の規約 (組み込んで配れるが、逆コンパイルとリバースエンジニアリングは禁止) で、VOICEVOX CORE は MIT、Open JTalk の辞書は BSD。
それぞれの全文は `lib/voicevox/licenses/` にある。これらを `lib/voicevox/` ごと外しても sonae は動き、端末の読み上げで読む ([docs/install.md の「VOICEVOX」](docs/install.md#voicevox))。

使っている情報源の条件は、それぞれの規約に従う ([docs/design.md の「情報源の判断」](docs/design.md#情報源の判断))。
台湾の観測点の揺れ (ExpTech の TREM-RTS) は、ExpTech の[授權頁](https://exptech.dev/docs/api/start/license/)で「註明來源・不可商用」(出典を書けば非商用で使える) のデータ。
**商用で立てる (有料のサービス・広告や課金のあるアプリ・サイトで使う) なら、ExpTech の同意が要る。無料でも、誰でも使える公開のサービスで使うなら、先に ExpTech に相談する。** 家庭で家族が使うだけなら要らない。同意が無ければ、環境変数 `SONAE_TREM=off` で受信を切る。
Wolfx Project の緊急地震速報などは、家庭で家族が使うだけなら許諾は要らない。**公開のサービスで使うなら、立てる人が Wolfx の許諾を得る** ([利用規約](https://wolfx.jp/legal/terms)の二条)。有志の観測点の揺れ (SeisJS) は、公開のサービスでも許諾は要らない (`SONAE_SEISJS=off` で受信を切れる)。
AXIS (合同会社プリオリス) の緊急地震速報と地震情報 (気象庁の電文) は、使う家庭がそれぞれ AXIS に登録して、自分のトークンを入れたときだけ受ける。受けたものを使えるのは私的な利用か実験・研究の目的だけなので、同居の家族の外 (公開のサービスなど) には配らない ([docs/install.md の「AXIS のトークン」](docs/install.md#axis-のトークン))。
公開モード (`SONAE_PUBLIC=on`) では、TREM-RTS・AXIS・J-SHIS の図は設定によらず出さない ([docs/design.md の 2.15](docs/design.md#215-公開モード))。
