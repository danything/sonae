namespace Sonae;

/// <summary>公開モードの利用規約 (/terms) とプライバシーポリシー (/privacy)。このアプリと、置き場の構成 (Cloudflare の後ろ) の事実だけを書く</summary>
public static class PublicPages
{
    const string Updated = "2026 年 12 月 25 日";

    static string Page(string title, string body) => $$"""
<!doctype html>
<html lang="ja">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="color-scheme" content="light dark">
<title>sonae の{{title}}</title>
<style>
  body { margin: 0 auto; max-width: 40rem; padding: 1.5rem 1rem 3rem; font: 16px/1.8 system-ui, sans-serif; }
  h1 { font-size: 1.4rem; } h2 { font-size: 1.1rem; margin-top: 2rem; }
  a { color: LinkText; }
</style>
</head>
<body>
<h1>sonae の{{title}}</h1>
{{body}}
<h2>問い合わせ</h2>
<p><a href="https://github.com/danything/sonae/issues">GitHub の Issues</a> で受けます。誰でも読める場所なので、個人の情報は書かないでください。</p>
<p>{{Updated}}</p>
<p><a href="/">sonae を開く</a></p>
</body>
</html>

""";

    public static readonly string Terms = Page("利用規約", $"""
<p>{PublicMode.About}</p>
<p>{PublicMode.Advice}</p>
<p>{PublicMode.Purpose}</p>

<h2>約束できないこと</h2>
<ul>
<li>情報が正しいこと、すべて届くこと、遅れないこと。緊急地震速報の予測震度には、±1 程度の誤差があります。通知 (Web Push) も同じで、端末や配信サービスの都合でも、届かないことや遅れることがあります。</li>
<li>いつでも使えること。予告なく止める・変える・終えることがあります。</li>
</ul>
<p>このサービスを使ったことや、使えなかったことで起きた損害について、運営者は責任を負いません。ただし、運営者の故意や重い過失による場合と、法律で責任を免れない場合は除きます。</p>

<h2>しないでほしいこと</h2>
<ul>
<li>自動で続けて読むなど、サーバーや情報の配信元に負担をかけること。多すぎる接続は断ることがあります。</li>
<li>画面のための口 (/api・/relay) からデータを取り出して、ほかのサービスで配ること。緊急地震速報のデータの再配信は、配信元の規約で許可が要ります。</li>
</ul>

<h2>情報の出典</h2>
<p>情報と地図には、それぞれの配信元の利用条件があります。出典は、画面の「<a href="/?about=1">出典と注意</a>」にあります。</p>

<h2>自分で動かす</h2>
<p>sonae は<a href="https://github.com/danything/sonae">コードを公開しています</a> (AGPL-3.0)。自分のサーバーで動かすこともできます。</p>
""");

    public static readonly string Privacy = Page("プライバシーポリシー", $"""
<p>このサービスは個人が動かしています。見る人のログインは無く、名前やメールアドレスは集めません。サーバーに預かるのは、通知を登録した人の、下の「通知」に書いたものだけです。広告も、見る人の動きを追う仕組みも入れていません。</p>

<h2>このサーバーに届くもの</h2>
<ul>
<li><b>IP アドレス</b>。アプリは使わず、記録 (ログ) にも残しません。</li>
<li><b>住んでいる地域・ほかの地域・お出かけ先</b> (選んだ人だけ)。市町村のコードを、画面を作るために受け取ります。通知を登録しなければ、サーバーには保存しません。付けた名前 (「実家」など) は端末の中だけに置き、送りません。</li>
<li><b>検索で打った字</b>。住所や地名は、このサーバーから国土地理院へ問い合わせます。国土地理院には端末の IP アドレスは届きません。同じ問い合わせを減らすため、字と答えを 1 時間ほどメモリに覚えます。</li>
</ul>
<p>端末の位置 (緯度・経度) は端末の中でだけ使い、サーバーには送りません。画面の設定は端末のブラウザに保存します。見る人には Cookie を使いません (管理する人のログインにだけ使います)。</p>

<h2>数だけの統計</h2>
<p>サーバーの混み具合と通知の様子を見るため、つながっている画面の数 (1 分ごとの最大) と、通知を送れた数・送れなかった数・かかった時間を 30 日残します。誰がつないだか、誰に送ったかは残しません。</p>

<h2>通知 (Web Push)</h2>
<p>「このブラウザで受ける」を押した人だけ、次のものをサーバーに保存します。</p>
<ul>
<li>ブラウザが作った通知の宛先 (URL) と暗号の鍵、登録した時刻。</li>
<li>選んだ市町村と通知の条件。</li>
<li>お出かけ先を足したときの、いまいる市町村と、消す時刻。次の朝 5 時を過ぎると使わず、1 時間以内に消します。「通知」から早く消せます。</li>
<li>送った通知の控え (種類と時刻。30 日)。同じ通知を二度鳴らさないために使います。</li>
<li>配信サービスに断られ始めた時刻と回数。届いたら消します。</li>
</ul>
<p>通知を送ることだけに使い、「解除」を押したとき、宛先が無くなったと分かったとき、30 日の間に送ったものがどれも届かなかったときに消します。</p>
<p>復旧のために、毎日 1 回、暗号にした写し (バックアップ) を Cloudflare の保管場所に取ります。消した登録やお出かけ先も、写しには最長で半年ほど残ります。</p>
<p>通知は、ブラウザの会社の配信サービス (Google・Mozilla・Apple・Microsoft) を通って届きます。中身は暗号にして渡します。</p>

<h2>外へつながるもの</h2>
<ul>
<li>通信は Cloudflare を通ります。Cloudflare は、配信と攻撃を防ぐために IP アドレスやブラウザの情報を扱います: <a href="https://www.cloudflare.com/ja-jp/privacypolicy/">Cloudflare のプライバシーポリシー</a></li>
<li>地図のタイルや災害の情報は、このサーバーが配信元から取ります。配信元には見る人の情報は届きません。</li>
<li>「強震モニタ」の窓や地図の小さな枠を開いている間は、端末のブラウザが防災科学技術研究所の長周期地震動モニタから画像を直接読みます。そのとき、IP アドレスとブラウザの情報が届きます。</li>
</ul>

<h2>YouTube のライブカメラ</h2>
<p>ライブカメラの表示に YouTube API Services を使っています。再生を押すと、端末のブラウザが YouTube (Google) のプレーヤーを読み込み、IP アドレスなどが届きます。YouTube (Google) は、Cookie などで端末に情報を置いたり、読んだりすることがあります。押すまでは読み込みません。</p>
<ul>
<li>見る人は YouTube の利用規約に従います: <a href="{Sonae.Privacy.YoutubeTerms}">{Sonae.Privacy.YoutubeTerms}</a></li>
<li>情報の扱いは Google のプライバシーポリシーに従います: <a href="{Sonae.Privacy.GooglePrivacy}">{Sonae.Privacy.GooglePrivacy}</a></li>
<li>このサーバーが YouTube へ送るのは、配信中かを確かめるチャンネルと動画の ID だけです。Google アカウントへの許可は求めません。</li>
</ul>
""");
}
