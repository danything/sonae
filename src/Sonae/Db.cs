using Microsoft.Data.Sqlite;

namespace Sonae;

/// <summary>
/// SQLite。WAL で、<c>$SONAE_DATA/sonae.db</c>。ORM は使わず、素の SQL と <c>PRAGMA user_version</c> でスキーマのバージョンを上げる
/// (docs/design.md の 2.5)。DDL は前の版 (Bun 版) と同じ文字 (同じ DB をそのまま読み書きする)。
/// 足すときは末尾に足し、前のものは変えない
/// </summary>
public static class Db
{
    internal static readonly string[] Migrations =
    [
    """
  -- 受けた原文 (圧縮)。鍵は情報源の中での重複の除去に使う。Wolfx は原文を残さない (body が NULL)
  CREATE TABLE raw_messages (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    source TEXT NOT NULL,
    key TEXT NOT NULL,
    code TEXT NOT NULL,
    received_at TEXT NOT NULL,
    body BLOB,
    error TEXT,
    UNIQUE (source, key)
  );
  CREATE INDEX raw_messages_received ON raw_messages (received_at);

  -- 正規化したイベントの通し番号と、その時点の姿。SSE の id はこの番号
  CREATE TABLE events (
    seq INTEGER PRIMARY KEY AUTOINCREMENT,
    at TEXT NOT NULL,
    type TEXT NOT NULL,
    key TEXT NOT NULL,
    data TEXT NOT NULL
  );

  CREATE TABLE eews (
    event_id TEXT PRIMARY KEY,
    status TEXT NOT NULL,
    issued_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX eews_issued ON eews (issued_at);

  CREATE TABLE quakes (
    id TEXT PRIMARY KEY,
    event_id TEXT,
    status TEXT NOT NULL,
    origin_time TEXT,
    updated_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX quakes_event ON quakes (event_id);
  CREATE INDEX quakes_origin ON quakes (origin_time);

  CREATE TABLE tsunamis (
    id TEXT PRIMARY KEY,
    status TEXT NOT NULL,
    ended INTEGER NOT NULL,
    issued_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX tsunamis_issued ON tsunamis (issued_at);

  CREATE TABLE advisories (
    id TEXT PRIMARY KEY,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX advisories_reported ON advisories (reported_at);
""",
    """
  -- ログインの控え (2.6)。subject は IdP の sub、時刻はミリ秒
  CREATE TABLE sessions (
    id TEXT PRIMARY KEY,
    subject TEXT NOT NULL,
    name TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    expires_at INTEGER NOT NULL
  );
  CREATE INDEX sessions_expires ON sessions (expires_at);
""",
    """
  -- セッションの ID は DB に平文で持たず、SHA-256 (16 進) を持つ。前の控えは捨てる (ログインし直し)
  DROP TABLE sessions;
  CREATE TABLE sessions (
    id_hash TEXT PRIMARY KEY,
    subject TEXT NOT NULL,
    name TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    expires_at INTEGER NOT NULL
  );
  CREATE INDEX sessions_expires ON sessions (expires_at);
""",
    """
  -- Web Push の購読 (2.4)。ブラウザごとに 1 つ。subject はログインした人 (IdP の sub)、prefs は通知の条件 (JSON)。
  -- セッションとは結ばない (ログインが切れても届く)
  CREATE TABLE push_subscriptions (
    endpoint TEXT PRIMARY KEY,
    subject TEXT NOT NULL,
    p256dh TEXT NOT NULL,
    auth TEXT NOT NULL,
    prefs TEXT NOT NULL,
    label TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL
  );
  CREATE INDEX push_subscriptions_subject ON push_subscriptions (subject);

  -- 購読ごとに、事象 (tag) へ最後に送ったもの。同じ事象の続報で鳴らし直さないために使う
  CREATE TABLE push_log (
    endpoint TEXT NOT NULL REFERENCES push_subscriptions (endpoint) ON DELETE CASCADE,
    tag TEXT NOT NULL,
    level INTEGER NOT NULL,
    digest TEXT NOT NULL,
    sent_at INTEGER NOT NULL,
    PRIMARY KEY (endpoint, tag)
  );
  CREATE INDEX push_log_sent ON push_log (sent_at);
""",
    """
  -- 長周期地震動に関する観測情報 (VXSE62)。id は地震識別番号 (訓練・試験は後ろに -training・-test)
  CREATE TABLE long_periods (
    id TEXT PRIMARY KEY,
    event_id TEXT NOT NULL,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX long_periods_event ON long_periods (event_id);
  CREATE INDEX long_periods_reported ON long_periods (reported_at);
""",
    """
  -- 火山 (噴火警報・予報 VFVO50 と噴火速報 VFVO56)。報ごとに 1 行。series は種別と識別番号 (取消で引く)
  CREATE TABLE volcanoes (
    id TEXT PRIMARY KEY,
    series TEXT NOT NULL,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX volcanoes_series ON volcanoes (series, reported_at);
  CREATE INDEX volcanoes_reported ON volcanoes (reported_at);
""",
    """
  -- 海外の地震 (USGS・EMSC・GeoNet・CWA をまとめたもの)。sources は「 機関:id 」を並べたもの (同じ発表を引く)
  CREATE TABLE foreign_quakes (
    id TEXT PRIMARY KEY,
    origin_time TEXT NOT NULL,
    sources TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX foreign_quakes_origin ON foreign_quakes (origin_time);
""",
    """
  -- 気象警報・注意報 (R06)。府県予報区と種別 (現象) ごとに、いまの状態を 1 行。id は「種別-府県予報区のコード」
  CREATE TABLE weather_warnings (
    id TEXT PRIMARY KEY,
    code TEXT NOT NULL,
    office TEXT NOT NULL,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX weather_warnings_reported ON weather_warnings (reported_at);

  -- 気象の、報ごとの情報 (記録的短時間大雨・気象防災速報・竜巻注意・指定河川洪水予報・熱中症警戒アラート・台風)。
  -- series は一連の情報の鍵 (取消・訂正で前の報を引く)
  CREATE TABLE weather_infos (
    id TEXT PRIMARY KEY,
    series TEXT NOT NULL,
    kind TEXT NOT NULL,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX weather_infos_series ON weather_infos (series, reported_at);
  CREATE INDEX weather_infos_reported ON weather_infos (reported_at);
""",
    """
  -- この家 (1 つのサーバー) の設定。key ごとに JSON の値を 1 行。読み上げの声 (voice。2.4) と AXIS のトークン (2.1)。
  -- updated_by は変えた人 (IdP の sub。AXIS のトークンは axis)、時刻はミリ秒
  CREATE TABLE settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL,
    updated_by TEXT NOT NULL,
    updated_at INTEGER NOT NULL
  );
""",
    """
  -- Webhook の送り先 (2.4)。subject は登録した人 (IdP の sub)、prefs は通知の条件 (JSON)。
  -- url は秘密 (知っていれば誰でも投稿できる) なので、画面と記録にはホストだけを出す。
  -- last_status は最後に送った結果 (ok か、HTTP の状態・決まった言葉の理由)
  CREATE TABLE webhooks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    subject TEXT NOT NULL,
    url TEXT NOT NULL,
    prefs TEXT NOT NULL,
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL,
    last_status TEXT,
    last_sent_at INTEGER
  );
  CREATE INDEX webhooks_subject ON webhooks (subject);

  -- Webhook ごとに、事象 (tag) へ最後に送ったもの (push_log と同じ列)
  CREATE TABLE webhook_log (
    webhook_id INTEGER NOT NULL REFERENCES webhooks (id) ON DELETE CASCADE,
    tag TEXT NOT NULL,
    level INTEGER NOT NULL,
    digest TEXT NOT NULL,
    sent_at INTEGER NOT NULL,
    PRIMARY KEY (webhook_id, tag)
  );
  CREATE INDEX webhook_log_sent ON webhook_log (sent_at);
""",
    """
  -- 潮位観測情報 (tide_time.json) の更新ごとの遅れ (TideProbe.cs)。時刻は ISO 8601 の UTC、遅れは秒。
  -- triggers は測った理由 (tsunami・quake・wave をカンマで)。after_gap は前に取れた回から 90 秒より空いた回
  CREATE TABLE tide_latency (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    fetched_at TEXT NOT NULL,
    data_time TEXT NOT NULL,
    last_modified TEXT,
    fetch_delay_s INTEGER NOT NULL,
    modified_delay_s INTEGER,
    triggers TEXT NOT NULL,
    after_gap INTEGER NOT NULL
  );
  CREATE INDEX tide_latency_fetched ON tide_latency (fetched_at);
""",
    """
  -- 地図の層のために外から取って置いておくもの (LayerCache.cs)。id は層の名前 (msil-gnssa など)、data は JSON。
  -- 取り直すまで前のものを出すために置く。時刻は ISO 8601 の UTC
  CREATE TABLE layer_cache (
    id TEXT PRIMARY KEY,
    fetched_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
""",
    """
  -- 早期注意情報 (警報級の可能性。VPFD61・VPFW60)。府県予報区と種別ごとに、いまの 1 通を 1 行。
  -- id は「種別-府県予報区のコード」(訓練・試験は後ろに -training・-test)
  CREATE TABLE weather_outlooks (
    id TEXT PRIMARY KEY,
    code TEXT NOT NULL,
    office TEXT NOT NULL,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
""",
    """
  -- 台風の暴風域に入る確率 (VPTA50〜55)。series (typhoon-<TC 番号>) ごとに、いちばん新しい報だけを持つ。
  -- data は TyphoonProbability の JSON (どれも 0% の地域は持たない)
  CREATE TABLE typhoon_probs (
    series TEXT PRIMARY KEY,
    status TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
""",
    """
  -- 降灰予報 (VFVO53〜55) の範囲の多角形。火山の報 (volcanoes) の id ごとに 1 行。地図で選んだときだけ読む。
  -- 定時 (VFVO53) は series ごとにいちばん新しい報だけを残す。data は AshWindow[] の JSON
  CREATE TABLE volcano_ash (
    id TEXT PRIMARY KEY,
    series TEXT NOT NULL,
    reported_at TEXT NOT NULL,
    data TEXT NOT NULL
  );
  CREATE INDEX volcano_ash_series ON volcano_ash (series);
""",
    """
  -- ログインした人の端末どうしでそろえる設定 (UserSettings.cs)。subject は IdP の sub、prefs は通知の条件 (JSON)、
  -- list_only は一覧に出す種類 (NULL はすべて)。*_at は項目ごとの替えた時刻、used_at は最後に使った時刻 (ミリ秒)。
  -- rev は替わるたびに増える
  CREATE TABLE user_settings (
    subject TEXT PRIMARY KEY,
    prefs TEXT NOT NULL,
    list_only TEXT,
    home_at INTEGER NOT NULL,
    scopes_at INTEGER NOT NULL,
    only_at INTEGER NOT NULL,
    rev INTEGER NOT NULL,
    used_at INTEGER NOT NULL
  );
  CREATE INDEX user_settings_used ON user_settings (used_at);
""",
        // ほかの地域を替えた時刻と、購読ごとのお出かけ先・消す時刻 (docs/design.md の 2.4)
        """
        ALTER TABLE user_settings ADD COLUMN places_at INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE push_subscriptions ADD COLUMN away TEXT;
        ALTER TABLE push_subscriptions ADD COLUMN away_until INTEGER;
        """,
        // 配信サービスに断られ続けている購読の、断られ始めた時刻と回数 (届いたら戻す)
        """
        ALTER TABLE push_subscriptions ADD COLUMN refused_at INTEGER;
        ALTER TABLE push_subscriptions ADD COLUMN refused INTEGER NOT NULL DEFAULT 0;
        """,
        // 公開モードの管理画面 (docs/design.md の 2.16)。1 分ごとの接続の最大 (minute は 1970 年からの分)、発表ごとの Web Push の結果
        // (at は発表の時刻、ms は渡し終えるまで)、替えた記録 (消せない・直せない)
        """
        CREATE TABLE connection_stats (minute INTEGER PRIMARY KEY, peak INTEGER NOT NULL);
        CREATE TABLE push_stats (
          type TEXT NOT NULL,
          at INTEGER NOT NULL,
          ok INTEGER NOT NULL,
          gone INTEGER NOT NULL,
          error INTEGER NOT NULL,
          dropped INTEGER NOT NULL,
          ms INTEGER,
          PRIMARY KEY (type, at)
        ) WITHOUT ROWID;
        CREATE TABLE admin_log (
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          at INTEGER NOT NULL,
          who TEXT NOT NULL,
          what TEXT NOT NULL
        );
        CREATE TRIGGER admin_log_no_delete BEFORE DELETE ON admin_log BEGIN SELECT RAISE(ABORT, 'admin_log は消せません'); END;
        CREATE TRIGGER admin_log_no_update BEFORE UPDATE ON admin_log BEGIN SELECT RAISE(ABORT, 'admin_log は直せません'); END;
        """,
    ];

    /// <summary>開いて、WAL・busy_timeout・外部キーを効かせ、スキーマを上げる</summary>
    public static SqliteConnection Open(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        Sql.Run(c, "PRAGMA journal_mode = WAL");
        Sql.Run(c, "PRAGMA busy_timeout = 5000");
        Sql.Run(c, "PRAGMA foreign_keys = ON");
        Migrate(c);
        return c;
    }

    public static void Migrate(SqliteConnection c)
    {
        var version = Convert.ToInt32(Sql.Scalar(c, "PRAGMA user_version"), System.Globalization.CultureInfo.InvariantCulture);
        for (var v = version; v < Migrations.Length; v++)
        {
            using var tx = c.BeginTransaction();
            // 文の ? は Sql が値の置き場に読むので、移行の文には書かない
            Sql.Run(c, Migrations[v]);
            Sql.Run(c, $"PRAGMA user_version = {v + 1}");
            tx.Commit();
        }
    }
}
