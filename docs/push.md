# Web Push と Webhook の運用

作りと決めごとは [design.md の 2.4](design.md#24-web-push)。ここには VAPID の鍵の作り方・入れ方と確かめ方、Discord・Slack などへ送る [Webhook](#webhook) の足し方を書く。

## 鍵が無いとき

VAPID の鍵 (`VAPID_PRIVATE_JWK`) が無ければ、**Web Push だけを切って普通に動く**。
「通知」の窓の Web Push の節に「サーバーに VAPID の鍵が入っていないので、Web Push は切ってあります。」と出て、登録は受けない。受信・画面・SSE・Webhook は変わらない。
起動のログに `[push] VAPID の鍵 (VAPID_PRIVATE_JWK) が無いので、Web Push は切ってあります` と出る。

## 環境変数

| 名前                | 中身                                                                                                    | 既定         |
| ------------------- | ------------------------------------------------------------------------------------------------------- | ------------ |
| `VAPID_PRIVATE_JWK` | VAPID の秘密鍵 (P-256 の ECDSA の秘密鍵を JWK にした JSON)。公開鍵はここの x・y から作る                | 無し (切る)  |
| `VAPID_SUBJECT`     | 配信サービス (FCM・Mozilla・Apple・WNS) の運営者が問い合わせに使う連絡先。`https://...` か `mailto:...` | `PUBLIC_URL` |

鍵が読めない (JSON でない・P-256 でない)、または連絡先が https でも mailto でもないときも、理由をログに出して切る。

## 鍵を作って入れる (Helm chart)

1 行で入れたとき (install.sh・install.ps1) は、インストーラが同じ作り方で鍵を作って `sonae.env` に書く ([install.md の「Web Push の鍵」](install.md#web-push-の鍵))。ここに書くのは Helm chart で立てたときの手順。

chart は `secrets.name` の Secret の `vapid-private-jwk` (`secrets.keys.vapidPrivateJwk`) を `optional: true` で読むので、Secret に鍵を足すだけでよい ([README](../README.md#kubernetes-に立てる-helm-chart))。
下の 2・3 は、このリポジトリ自身の本番 (SOPS で暗号化した `deploy/secrets.sops.yaml` の `sonae-secrets`) の手順。鍵はリポジトリに平文で置かない。

1. 鍵を作る。ホストに何も入れず、sonae のイメージで作る (インストーラと同じ作り方)。出た 1 行が秘密鍵。

   ```sh
   docker run --rm ghcr.io/danything/sonae --vapid-key
   ```

   `{"crv":"P-256","d":"...","ext":true,"key_ops":["sign"],"kty":"EC","x":"...","y":"..."}` のような 1 行が出る。

2. 管理者の鍵で `deploy/secrets.sops.yaml` を開き、`sonae-secrets` の `stringData` に足す。

   ```sh
   sops edit deploy/secrets.sops.yaml
   ```

   ```yaml
   - name: sonae-secrets
     stringData:
       oidc-client-secret: ...
       vapid-private-jwk: '{"crv":"P-256","d":"...","ext":true,"key_ops":["sign"],"kty":"EC","x":"...","y":"..."}'
   ```

3. ブランチで commit して PR を作り、マージする。Argo CD が同期し、sops-secrets-operator が Secret を直し、
   Reloader が Pod を入れ替える。ログに `[push] Web Push を送ります` が出れば入っている。

   ```sh
   kubectl -n sonae logs deploy/sonae | grep '\[push\]'
   ```

4. sonae を開き (家の本番は <https://s.doany.io>)、ヘッダーの「通知」(スマホの形は下のタブの「通知」)→「このブラウザで受ける」→「試しに送る」で届くか見る。
   iPhone・iPad は、Safari の共有ボタンから「ホーム画面に追加」した sonae (iOS 16.4 以降) で開いてからにする。

### 公開モードの鍵

家族用の鍵は使い回さず、上の 1 で新しく作る。`deploy/public-secrets.sops.yaml` を `sops edit` で開き、`sonae-public-secrets` に `vapid-private-jwk` を足す。
鍵を替えると、画面を開き直した端末から順に作り直すので、それまで届かない。バックアップと一緒に失くさないようにする。

手元で試すときは、`compose.override.yml` に `VAPID_PRIVATE_JWK` と `VAPID_SUBJECT` (`mailto:...`。手元の
`PUBLIC_URL` は https でないことが多い) を書く。

## 住んでいる地域

「通知」の「住んでいる地域」で、市町村を 1 つ選ぶ。どの種類の範囲「住んでいる地域と現在地のものだけ」にも使う。
どの区域で照らすか、選んでいないときと現在地の扱い、範囲ごとに何を知らせるかは [design.md の 2.4](design.md#24-web-push) にある。

- 選び方は 3 つある。都道府県と市町村を選ぶ、「現在地から選ぶ」(端末の位置を 1 回だけ取り、端末の中で入る市町村を探す)、地図を右クリック (スマホは長押し) して「ここを住んでいる地域にする」([map.md](map.md) の「地図のメニュー」)。緯度・経度はサーバーに送らない
- Web Push と Webhook はタブを閉じていても届くので、サーバーが購読の条件として市町村を覚える。覚えるのは市町村等のコードと名前と、そこから引いた区域だけ
- 登録した地域とお出かけ先は、地図で水色の破線で縁取る
- 市町村の表と面は気象庁のデータから作る (`tools/areas/build-weather.sh`、[map.md](map.md))。沿岸の津波予報区は気象庁の「津波予報区に対応する沿岸の市町村対応表」を書き写したもの (`tools/areas/tsunami-cities.tsv`)。気象庁が区域や対応表を変えたら作り直す

### ほかの地域とお出かけ先

- **ほかの地域:** 「地域を足す」で、職場や実家などを 4 つまで足せる。名前は無くてもよい。住んでいる地域と同じに知らせ、Webhook にも効く
- **お出かけ先:** 「現在地を今日だけ追加」を押すと、いまいる市町村の情報も次の朝 5 時までこの端末で受け取る。ほかの端末と Webhook には効かない。「消す」で早く消せる
- 登録した地域と違う市町村で sonae を開くと、一覧に「今日は〇〇の情報も受け取りますか？」と出る (現在地がオンで、Web Push に登録した端末だけ。同じ所では 1 日 1 回)
- 緯度・経度は送らない。お出かけ先は、市町村のコードと名前と、そこから引いた区域だけを送り、期限が来たらサーバーからも端末からも消す

決めごとは [design.md の 2.4](design.md#24-web-push) の「幾つかの地域とお出かけ先」。

## 開いているときの通知と二重に鳴らさないこと

sonae を開いている間は、画面も SSE で受けて OS の通知を出す (「開いているとき」の「OS の通知を出す」。通知の許可があれば既定でオン)。
Web Push にも登録してあるブラウザでは、同じ事象の通知を後から出すほうが、同じ中身の通知がもう出ていれば鳴らさない。作りと、2 度鳴ることが残る場合は [design.md の 2.4](design.md#24-web-push) の「Web Push と二重に鳴らさない」。

## Webhook

Discord や Slack の Incoming Webhook へも、Web Push と同じ報を同じ見出しと本文で送る。作りと決めごとは [design.md の 2.4](design.md#24-web-push) の「Webhook」。
VAPID の鍵は要らない (鍵が無くて Web Push を切っているときも送る)。環境変数も要らないが、`PUBLIC_URL` があれば本文の末尾に、押すとその報を開く URL を付ける。

1. 送り先で URL を作る。
   - Discord: チャンネルの設定 →「連携サービス」→「ウェブフック」→「新しいウェブフック」→「ウェブフック URL をコピー」(`https://discord.com/api/webhooks/...`)
   - Slack: Slack のアプリを作り、「Incoming Webhooks」をオンにして、送るチャンネルを選ぶ (`https://hooks.slack.com/services/...`)
   - ほか (Home Assistant など): JSON の POST を受ける URL。http でもよい (家の中の送り先のため)
2. sonae の「通知」を開き、「Webhook (Discord・Slack など)」に URL を入れて「追加」を押す。
3. 「試しに送る」で届くか見る。「直近の結果」に、最後に送った結果 (「成功」か、HTTP の状態や「時間切れです」) が出る。

- 条件は「通知」の条件を使う。その後に条件を変える (地図のメニューで住んでいる地域を変えるのも同じ) と、その人の Webhook 全部にも使う。端末で条件が違うときは、最後に変えた端末の条件になる
- URL は見返せない (画面にもログにも送り先のホストだけを出す)。替えるときは足し直して前のものを「解除」する
- 送り先は 1 人 10 まで。「試しに送る」は 1 人 10 分に 5 回まで
- 送り直しはしない。送れなかったら、次の続報を初めての通知として送る (Web Push と同じ)
- 気象の注意報だけの通知は、Webhook ごと・地域ごとに日本時間の 1 日 1 回まで ([design.md の 2.4](design.md#24-web-push) の気象の項)。前に送った注意報の続報 (種類が増えた・見出しが変わった) は、新しい投稿になって 1 日 1 回を超えるので送らない。警報以上に上がったものと解除は送る

| 送り先                                 | 送る本文                                                                                                                                                                                              |
| -------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Discord (`/api/webhooks/{id}/{token}`) | `content` に見出し・本文・URL の 3 行。URL は `<...>` で囲んでリンクのプレビュー (embed) を出さない。2,000 字で切り詰め、`@everyone` などのメンションは飛ばさない (`allowed_mentions`)                |
| Slack (`hooks.slack.com`)              | 下の「ほか」と同じ項目。`text` の `&` `<` `>` は Slack の書き方でエスケープし、URL は `<...>` のリンクにする                                                                                          |
| ほか                                   | `text` (同じ 3 行) と、機械が読む `title`・`body`・`tag` (同じ事象の続報は同じ値)・`url`・`timestamp` (事象の時刻)・`sentAt`・`event` (下)。Discord の末尾が `/slack` の URL もこちら (`text` を読む) |

`event` は機械が読むイベントの中身で、`{ "type": "eew", "kind": "warning", "cancelled": false, "matched": true }` の形。denpa はこれを読んで、緊急地震速報 (警報) のときに観ている局を NHK総合に切り替える。

- `type` は sonae のイベントの種類 (`eew`・`quake`・`tsunami` ほか)。どの種類にも付ける
- `kind` (`warning` か `forecast`) と `cancelled` は、緊急地震速報 (`eew`) のときだけ付ける。予報のあとの取消は `kind` が `forecast` のまま届くので、取消かは `cancelled` で見る。見出しの文言は画面の都合で変わるので、警報か予報かは見出しでなく `kind` で見分ける
- `matched` は、その報がその Webhook の条件に合うか。前に送った tag の続報は条件に合わなくても送るので、そのときは `false` になる (地域の無い予報を送ったあとに、住んでいる地域の外が対象の警報が来たときなど)。取消と解除はいつも `false`
- 「試しに送る」には付けない

届かないときは、ログの `[webhook] 送れませんでした (<ホスト>): <理由>` を見る。3xx は追わない (送り先の URL が転送されていないか確かめる)。404 は URL が消された (Discord のウェブフックを消した) ので、足し直す。

## 鍵を替えるとき

鍵を替えると、前の鍵で作った購読には送れなくなる (配信サービスが 401・403 を返す。消すのは 404・410 だけ
なので、購読は残る)。それぞれのブラウザで「通知」を開き直すと、画面が購読の公開鍵 (`applicationServerKey`) とサーバーの公開鍵を比べ、
違えば購読を消して新しい鍵で作り直し、前と同じ条件でサーバーに登録し直す (`#lib/push-renew.ts`)。サーバーにある前の購読は、登録し直す前に消す。

- 開き直さないブラウザには、開き直すまで届かない。地図のメニューで住んでいる地域を変えたときも、同じように作り直す
- サーバーに前の購読が無い (「ほかのブラウザ」から解除した) ブラウザは、購読を消すだけで作り直さない。解除したブラウザに、また届くようにしないため
- サーバーの前の購読を消せなかったときは、何も変えずに理由を出し、次に開いたときにもう一度作り直す
- 作り直した購読を登録できなかったとき (断られた・つながらない) は、「通知」の窓に、理由と、「このブラウザで受ける」を押すことを出す。地図のメニューで変えたときは、結果の文に添える。押したときは端末に覚えた条件 (サーバーに送ったものと同じ) で登録するので、条件は前のまま

使わなくなった購読は、「通知」の「ほかのブラウザ」から解除する。

## 使えないブラウザ

Web Push を使えないブラウザでは、「通知」の Web Push の節に、何ができないかと代わりの方法を出す (`#lib/push-support.ts`)。
「このブラウザで受ける」を黙って押せないままにしない。決めるのはできるだけ機能の有無と、ブラウザが返した購読の宛先で、ブラウザの名前は文に添える一言にだけ使う。

- 機能 (Service Worker・`PushManager`・`Notification` のどれか) が無いときは、無いものの名前と、Chrome・Firefox・Safari・パソコンの Edge で開くことを出す。ボタンは出さない
- iPhone・iPad の Safari で、ホーム画面に追加せずに開いている (`navigator.standalone` が false) ときは、「ホーム画面に追加」を案内する
- 登録はできたが、届かない宛先 (受け付ける配信サービスの https でない) を返したときは、サーバーに送らず、購読を消し、宛先の名前と、Chrome で開くことを出す。ページを開いている間は覚え、窓を開き直してもボタンを出さない。前に作った購読が届かない宛先だったときも、窓を開いたときに同じように消して出す
  - Android の Edge は、許可は `granted` になり `pushManager.subscribe()` も成功するのに、届かない宛先 (`https://permanently-removed.invalid/...`) を返すことがある ([Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/5686199/edge-on-android-and-push-subscription)。2026-11-15 に確かめた)。2026-11-18 には Android のタブレットの Edge で受けられたので、どの Edge でも起きるわけではない
  - 文は「このブラウザ (Android の Edge) は…」と名前を添え、Android の Chrome で開く (アプリとして入れるときも Chrome から) ことを案内する。Edge が正しい宛先を返せば、そのまま登録できる
- 登録が例外で止まった (配信サービスにつながらない など) ときは、例外の名前と、ほかのブラウザで試すことを出す。sonae のサーバーにつながらなかったとき (`fetch` の `TypeError`) は、ブラウザの英語 (「Failed to fetch」) を出さず、「登録できませんでした (つながりません)」と、つながってから押し直すことを出す
- どれでも、開いている間の OS の通知・音・読み上げ (「開いているとき」) は Web Push と別なので使える、と添える。
- Android の Edge は、許可の窓を出さずに通知を断ることがある (2026-11-15、Android 10・Edge 157 の実機)。そのときは開いている間の OS の通知も出ない。「通知」の窓の下の「ブラウザの通知の状態」で、ブラウザが返す値をそのまま見られる
  - 2026-11-18 に Android のタブレットの Edge で、Settings → Privacy and security → Clear browsing data で「Site settings」だけを消すと許可の窓が出て、許可すると Web Push を受けられた。「Cookies and site data」は消さないので、ログインと端末に覚えた設定は残る。Microsoft アカウントで同期していると、同期しているほかの端末でもサイトの設定が消える
  - 許可が無いときの文 (`permissionDeniedText`) は、Android の Edge ではこの手順と、窓が出ないままなら Android の Chrome で開くことを出す。項目の名前は英語の表示を基本にし、日本語の表示 (「プライバシーとセキュリティ」「サイトの設定」) を括弧で添える。「Clear browsing data」の日本語の表示は確かめていないので、英語だけにする

## 届かないとき

- ログの `[push] 送れませんでした (<配信サービス>, <状態>)` を見る。404・410 は購読が切れたので、サーバーが購読を消す。
- 受け付ける配信サービスは FCM (Chrome・Edge)・Mozilla (Firefox)・Apple (Safari)・WNS (旧 Edge) だけ (`src/lib/push.ts` の `PUSH_HOSTS`。画面も登録の前に同じ決まりで見る)。
  ほかのブラウザで「<ブラウザ>は Web Push の登録はできても、届かない宛先 (<ホスト>) を返しました」と出て、その宛先が配信サービスなら、ここに足す。
- 端末の側で通知が止められていないか (OS の集中モード・ブラウザのサイトの設定)。
