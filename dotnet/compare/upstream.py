# 配信元のまね (mitmproxy のアドオン)。Bun 版と .NET 版はそれぞれ自分の mitmdump を HTTPS_PROXY に向け、
# 外へは 1 本もつながない。答えはパスで決まり、どちらにも同じものを返す。
# 受けた要求 (メソッド・URL・Range・条件のヘッダー・User-Agent) は数えておき、http://counts.test/ で JSON で返す
# (中継が配信元へ何回取りに行ったかを、A と B で突き合わせる)。
#
# 受信の突き合わせ (receive.ts) では、tests/fixtures (/fixtures に読み取り専用で置く) の電文を情報源の答えにする。
# WebSocket (P2P・Wolfx・EMSC) は行き先を SONAE_WS (ws.ts) に変える。B は HTTPS_PROXY で、
# A (Bun の WebSocket は HTTPS_PROXY を使わない) は /etc/hosts でこの mitmdump の reverse の口 (443) に来る。
#
# 3 本目の送り先のまねもここに置く (どれも HTTPS_PROXY で来る):
# - idp.test: OIDC の IdP (discovery・jwks・token)。code は「場合.nonce.code_challenge」で、場合ごとに ID トークンを変える
# - voicevox.test: VOICEVOX のエンジン
# - fcm.googleapis.com: Web Push の配信サービス。決まった購読の鍵 (SUB_KEY) で本文を復号し、中身を記録する
# - hook.test・discord.com・hooks.slack.com: Webhook の送り先。本文を記録する
# 記録では、今の時刻の入る値と毎回変わる値 (暗号文・署名・PKCE の verifier) を外す
import base64
import gzip
import hashlib
import hmac
import json
import os
import re
import struct
import time
from datetime import datetime
from pathlib import Path
from urllib.parse import parse_qsl

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, padding, rsa
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from mitmproxy import http

calls: list[dict] = []


def b64u(b: bytes) -> str:
    return base64.urlsafe_b64encode(b).rstrip(b"=").decode()


def unb64u(s: str) -> bytes:
    return base64.urlsafe_b64decode(s + "=" * (-len(s) % 4))


def norm_now(v):
    """今の前後 1 日の時刻 (ISO の文字・エポックのミリ秒) を <now> にする"""
    now = time.time()
    if isinstance(v, dict):
        return {k: norm_now(x) for k, x in v.items()}
    if isinstance(v, list):
        return [norm_now(x) for x in v]
    if isinstance(v, (int, float)) and not isinstance(v, bool) and v > 1e12:
        return "<now>" if abs(v / 1000 - now) < 86400 else v
    if isinstance(v, str) and re.match(r"^\d{4}-\d\d-\d\dT", v):
        try:
            t = datetime.fromisoformat(v.replace("Z", "+00:00")).timestamp()
            return "<now>" if abs(t - now) < 86400 else v
        except ValueError:
            return v
    return v


# Web Push の購読の鍵 (どちらのまねも同じ。compare は http://counts.test/subscription で読む)
SUB_KEY = ec.derive_private_key(int.from_bytes(hashlib.sha256(b"sonae-compare-push").digest(), "big") % (2**255), ec.SECP256R1())
SUB_PUB = SUB_KEY.public_key().public_bytes(serialization.Encoding.X962, serialization.PublicFormat.UncompressedPoint)
SUB_AUTH = hashlib.sha256(b"sonae-compare-auth").digest()[:16]


def hkdf_expand(prk: bytes, info: bytes, n: int) -> bytes:
    return hmac.new(prk, info + b"\x01", hashlib.sha256).digest()[:n]


def push_record(req: http.Request) -> dict:
    """RFC 8291 (aes128gcm) を開き、RFC 8292 (VAPID) の頭を読む。毎回変わる値 (塩・相手の鍵・署名) は形だけ残す"""
    body = req.raw_content or b""
    rec: dict = {"len": len(body)}
    for k in ("ttl", "urgency", "topic", "content-encoding", "content-type"):
        rec[k] = req.headers.get(k)
    m = re.match(r"^vapid t=([^,\s]+),\s*k=(\S+)$", req.headers.get("authorization", ""))
    if m:
        h, c, _ = m[1].split(".")
        claims = json.loads(unb64u(c))
        exp = claims.pop("exp", 0)
        claims["exp"] = "<24 時間の内>" if 0 < exp - time.time() <= 86400 else exp
        if abs(claims.get("iat", 0) - time.time()) < 86400:
            claims["iat"] = "<now>"
        rec["vapid"] = {"header": json.loads(unb64u(h)), "claims": claims, "k": m[2]}
    else:
        rec["authorization"] = req.headers.get("authorization")
    try:
        salt, rs, idlen = body[:16], struct.unpack(">I", body[16:20])[0], body[20]
        as_pub = body[21 : 21 + idlen]
        rec["rs"], rec["idlen"] = rs, idlen
        secret = SUB_KEY.exchange(ec.ECDH(), ec.EllipticCurvePublicKey.from_encoded_point(ec.SECP256R1(), as_pub))
        prk_key = hmac.new(SUB_AUTH, secret, hashlib.sha256).digest()
        ikm = hkdf_expand(prk_key, b"WebPush: info\x00" + SUB_PUB + as_pub, 32)
        prk = hmac.new(salt, ikm, hashlib.sha256).digest()
        cek = hkdf_expand(prk, b"Content-Encoding: aes128gcm\x00", 16)
        nonce = hkdf_expand(prk, b"Content-Encoding: nonce\x00", 12)
        plain = AESGCM(cek).decrypt(nonce, body[21 + idlen :], None).rstrip(b"\x00")
        if not plain.endswith(b"\x02"):
            raise ValueError("区切りがありません")
        rec["payload"] = norm_now(json.loads(plain[:-1]))
    except Exception as e:  # noqa: BLE001
        rec["decrypt"] = f"開けません: {e}"
    return rec


# IdP の鍵。badsig はもう 1 つの鍵で署名する
IDP = "https://idp.test"
IDP_KEY = rsa.generate_private_key(public_exponent=65537, key_size=2048)
OTHER_KEY = rsa.generate_private_key(public_exponent=65537, key_size=2048)


def jwk_of(k: rsa.RSAPrivateKey, kid: str) -> dict:
    n = k.public_key().public_numbers()
    return {"kty": "RSA", "kid": kid, "use": "sig", "alg": "RS256", "n": b64u(n.n.to_bytes(256, "big")), "e": b64u(n.e.to_bytes(3, "big"))}


def id_token(case: str, nonce: str) -> str:
    now = int(time.time())
    claims: dict = {"iss": IDP, "aud": "sonae", "sub": "user-1", "name": "試しの人", "exp": now + 600, "iat": now, "nonce": nonce, "roles": ["admin"]}
    header = {"alg": "RS256", "kid": "k1", "typ": "JWT"}
    key = IDP_KEY
    if case == "norole":
        del claims["roles"]
    elif case == "overflow":
        del claims["roles"]
        claims["_claim_names"] = {"groups": "src1"}
    elif case == "otherrole":
        claims["roles"] = ["family"]
    elif case == "groups":
        del claims["roles"], claims["name"]
        claims["groups"] = ["admin"]
        claims["preferred_username"] = "taro"
    elif case == "badsig":
        key = OTHER_KEY
    elif case == "aud":
        claims["aud"] = ["other", "more"]
    elif case == "iss":
        claims["iss"] = "https://evil.test"
    elif case == "expired":
        claims["exp"] = now - 3600
    elif case == "nbf":
        claims["nbf"] = now + 3600
    elif case == "nonce":
        claims["nonce"] = "wrong"
    elif case == "kid":
        header["kid"] = "k9"
    elif case == "alg":
        header["alg"] = "HS256"
    elif case == "nosub":
        del claims["sub"]
    elif case == "emptysub":
        claims["sub"] = ""
    signing = f"{b64u(json.dumps(header).encode())}.{b64u(json.dumps(claims, ensure_ascii=False).encode())}"
    sig = key.sign(signing.encode(), padding.PKCS1v15(), hashes.SHA256())
    return f"{signing}.{b64u(sig)}"


def idp(path: str, req: http.Request, call: dict) -> http.Response:
    j = {"content-type": "application/json"}
    if path == "/.well-known/openid-configuration":
        doc = {"issuer": IDP, "authorization_endpoint": f"{IDP}/authorize", "token_endpoint": f"{IDP}/token", "jwks_uri": f"{IDP}/jwks"}
        return http.Response.make(200, json.dumps(doc).encode(), j)
    if path == "/jwks":
        return http.Response.make(200, json.dumps({"keys": [jwk_of(IDP_KEY, "k1"), {"kty": "EC", "kid": "ec1"}]}).encode(), j)
    if path == "/token" and req.method == "POST":
        form = dict(parse_qsl(req.get_text() or ""))
        case, _, rest = form.get("code", "").partition(".")
        nonce, _, challenge = rest.partition(".")
        verifier = form.pop("code_verifier", "")
        form["code_verifier"] = "<PKCE が合う>" if b64u(hashlib.sha256(verifier.encode()).digest()) == challenge else "<PKCE が合わない>"
        form["client_secret"] = "<秘密が合う>" if form.get("client_secret") == "compare-secret" else "<秘密が違う>"
        form["code"] = case
        call["form"] = form
        call["ct"] = req.headers.get("content-type")
        if case == "tokenerr":
            return http.Response.make(400, json.dumps({"error": "invalid_grant", "error_description": "コードが古い"}, ensure_ascii=False).encode(), j)
        if case == "notjson":
            return http.Response.make(502, b"<html>bad gateway</html>", {"content-type": "text/html"})
        return http.Response.make(200, json.dumps({"access_token": "x", "token_type": "Bearer", "id_token": id_token(case, nonce)}).encode(), j)
    return http.Response.make(404, b"not found", {"content-type": "text/plain"})


# VOICEVOX のまね。剣崎雌雄 (既定の声)・ずんだもん (歌の声は外れる)・選べないキャラクター
SPEAKERS = [
    {"name": "剣崎雌雄", "speaker_uuid": "1a17ca16-7ee5-4ea5-b191-2f02ace24d21", "styles": [{"name": "ノーマル", "id": 21}]},
    {"name": "ずんだもん", "speaker_uuid": "388f246b-8c41-4ac1-8e2d-5d79f3ff56d9", "styles": [{"name": "ノーマル", "id": 3, "type": "talk"}, {"name": "ハミング", "id": 3001, "type": "frame_decode"}]},
    {"name": "だれか", "speaker_uuid": "00000000-0000-0000-0000-000000000000", "styles": [{"name": "ノーマル", "id": 99}]},
]


def wav(seconds: float) -> bytes:
    rate, n = 24000, int(24000 * seconds)
    data = b"\x00\x00" * n
    return b"RIFF" + struct.pack("<I", 36 + len(data)) + b"WAVEfmt " + struct.pack("<IHHIIHH", 16, 1, 1, rate, rate * 2, 2, 16) + b"data" + struct.pack("<I", len(data)) + data


def voicevox(path: str, req: http.Request, call: dict) -> http.Response:
    j = {"content-type": "application/json"}
    p = path.split("?")[0]
    if p == "/version":
        return http.Response.make(200, b'"0.25.0"', j)
    if p == "/speakers":
        return http.Response.make(200, json.dumps(SPEAKERS, ensure_ascii=False).encode(), j)
    if p == "/user_dict":
        return http.Response.make(200, b"{}", j)
    if p.startswith("/user_dict_word"):
        return http.Response.make(200 if req.method == "POST" else 204, b'"w1"' if req.method == "POST" else b"", j)
    if p == "/audio_query":
        text = req.query.get("text", "")
        if "合成できない" in text:
            return http.Response.make(500, b"engine error", {"content-type": "text/plain"})
        return http.Response.make(200, json.dumps({"accent_phrases": [], "speedScale": 1.0, "kana": text}, ensure_ascii=False).encode(), j)
    if p == "/synthesis":
        call["body"] = req.get_text()
        call["ct"] = req.headers.get("content-type")
        return http.Response.make(200, wav(0.5), {"content-type": "audio/wav"})
    return http.Response.make(404, b"not found", {"content-type": "text/plain"})


def notify(host: str, path: str, req: http.Request, call: dict) -> http.Response | None:
    """Web Push の配信サービスと Webhook の送り先。答えは path で決める (gone は 410、fail は 500、redirect は 302)"""
    if host == "fcm.googleapis.com":
        call["push"] = push_record(req)
        return http.Response.make(410 if "gone" in path else 500 if "fail" in path else 201, b"", {})
    if host in ("hook.test", "discord.com", "hooks.slack.com"):
        call["ct"] = req.headers.get("content-type")
        try:
            call["body"] = norm_now(json.loads(req.get_text() or ""))
        except ValueError:
            call["body"] = req.get_text()
        if "redirect" in path:
            return http.Response.make(302, b"", {"location": "http://10.0.0.1/"})
        if "fail" in path:
            return http.Response.make(500, b"secret body", {"content-type": "text/plain"})
        return http.Response.make(204, b"", {})
    return None

FIX = Path("/fixtures")
WS = os.environ.get("SONAE_WS", "")
WS_PATHS = {
    "api.p2pquake.net": "/v2/ws",
    "ws-api.wolfx.jp": "/all_eew",
    "www.seismicportal.eu": "/standing_order/websocket",
}
JMA = "https://www.data.jma.go.jp/developer/xml"


def jma_telegrams() -> tuple[dict[str, Path], dict[str, bytes]]:
    """気象庁の電文のサンプルに、フィードの電文の名前の形の URL を付け、フィードごとの Atom を作る"""
    if not (FIX / "jma").is_dir():
        return {}, {}
    urls: dict[str, Path] = {}
    feeds: dict[str, list[str]] = {"eqvol": [], "extra": [], "other": [], "regular": []}
    for i, p in enumerate(sorted((FIX / "jma").glob("*.xml"))):
        m = re.search(r"_(V[A-Z]{3})(\d\d|ii)(?:-[^.]*)?\.xml$", p.name)
        if not m:
            continue
        code = m[1] + ("50" if m[2] == "ii" else m[2])
        # 府県予報区ごとに新しい 1 つだけ取る種別も全部取るよう、区域は電文ごとに変える
        url = f"{JMA}/data/20261219{i:06d}_0_{code}_{100000 + i}.xml"
        urls[url] = p
        feed = (
            "other" if code.startswith("VMCJ")
            else "regular" if code in ("VPFD61", "VPFW60")
            else "extra" if code.startswith(("VP", "VXKO"))
            else "eqvol"
        )
        feeds[feed].append(url)
    atoms = {}
    for name, list_ in feeds.items():
        # フィードは新しい順
        entries = "".join(
            f"<entry><title>t</title><id>{u}</id><updated>2026-12-19T00:00:00Z</updated>"
            f'<author><name>気象庁</name></author><link type="application/xml" href="{u}"/></entry>'
            for u in reversed(list_)
        )
        atoms[name] = (
            '<?xml version="1.0" encoding="utf-8"?><feed xmlns="http://www.w3.org/2005/Atom" lang="ja">'
            f"<title>{name}</title><id>{JMA}/feed/{name}.xml</id><updated>2026-12-19T00:00:00Z</updated>{entries}</feed>"
        ).encode()
    return urls, atoms


TELEGRAMS, FEEDS = jma_telegrams()
FEED_HEADERS = {"content-type": "application/atom+xml", "etag": '"feed1"', "last-modified": "Sat, 19 Dec 2026 00:00:00 GMT"}


def fixture(path: str, ctype: str) -> http.Response:
    return http.Response.make(200, (FIX / path).read_bytes(), {"content-type": ctype})


def p2p_history() -> bytes:
    """ws.ts の p2pMessages と同じ形。551 と 552 (新しい順)"""
    q = json.loads((FIX / "p2p/spec-551.json").read_text("utf-8"))
    t = {"id": "made-552", "time": "2019/06/18 22:24:30.000", **json.loads((FIX / "p2p/spec-552.json").read_text("utf-8"))}
    return json.dumps([t, q], ensure_ascii=False).encode()


def receive(url: str, path: str, req: http.Request) -> http.Response | None:
    """受信する情報源の答え (無ければ None)"""
    if url.startswith(f"{JMA}/feed/"):
        name = path.rsplit("/", 1)[-1].removesuffix(".xml").removesuffix("_l")
        if name not in FEEDS:
            return http.Response.make(404, b"", {})
        if req.headers.get("if-none-match") == '"feed1"':
            return http.Response.make(304, b"", {"etag": '"feed1"'})
        return http.Response.make(200, FEEDS[name], FEED_HEADERS)
    if url in TELEGRAMS:
        return http.Response.make(200, TELEGRAMS[url].read_bytes(), {"content-type": "application/xml"})
    if url.startswith("https://earthquake.usgs.gov/earthquakes/feed/v1.0/summary/4.5_"):
        return fixture("usgs/4.5_day.geojson", "application/geo+json")
    if url.startswith("https://api.geonet.org.nz/quake"):
        return fixture("geonet/quake-mmi4.json", "application/vnd.geo+json;version=2")
    if url.startswith("https://www.tsunami.gov/events/xml/PHEBAtom.xml"):
        return fixture("ptwc/PHEBAtom.xml", "application/atom+xml")
    if url == "https://www.jma.go.jp/bosai/pacifictsunami/data/list.json":
        return fixture("jma-bosai/list.json", "application/json")
    if url.startswith("https://www.jma.go.jp/bosai/pacifictsunami/data/wepa40/"):
        name = path.rsplit("/", 1)[-1]
        if (FIX / "jma-bosai" / name).is_file():
            return fixture(f"jma-bosai/{name}", "text/plain")
        return http.Response.make(404, b"not found", {"content-type": "text/plain"})
    if url.startswith("https://api.p2pquake.net/v2/history"):
        return http.Response.make(200, p2p_history(), {"content-type": "application/json"})
    return None

PNG = bytes.fromhex("89504e470d0a1a0a0000000d4948445200000001000000010806000000")
JPEG = b"\xff\xd8\xff\xe0fake-jpeg\xff\xd9"
RSS = (
    '<?xml version="1.0"?><rss><channel><title>J-SHIS</title>'
    "<item><title>データを公開しました</title><pubDate>Thu, 30 Oct 2026 01:00:00 +0000</pubDate></item>"
    "</channel></rss>"
)


def answer(url: str, path: str, req: http.Request) -> http.Response:
    h = lambda **kw: {k.replace("_", "-"): v for k, v in kw.items()}  # noqa: E731
    if url.startswith("https://www.jma.go.jp/bosai/jmatile/data/"):
        if path.endswith("targetTimes_N1.json"):
            return http.Response.make(200, b'[{"basetime":"20261219000000"}]', h(content_type="application/json", cache_control="max-age=60", etag='"tt1"'))
        if path.endswith(".geojson"):
            body = gzip.compress(b'{"type":"FeatureCollection","features":[]}', mtime=0)
            return http.Response.make(200, body, h(content_type="application/geo+json", content_encoding="gzip", cache_control="max-age=86400"))
        return http.Response.make(200, PNG, h(content_type="image/png", cache_control="max-age=86400", age="100"))
    if url.startswith("https://cyberjapandata.gsi.go.jp/xyz/"):
        if "afm/14/1/1.png" in path:
            return http.Response.make(500, b"oops", h(content_type="text/plain"))
        if path.endswith(".pmtiles"):
            rng = req.headers.get("range", "")
            if not rng:
                return http.Response.make(200, b"whole file", h(content_type="application/octet-stream"))
            a, b = (int(x) for x in rng.removeprefix("bytes=").split("-"))
            data = bytes((i % 256 for i in range(a, b + 1)))
            return http.Response.make(206, data, h(content_type="application/octet-stream", content_range=f"bytes {a}-{b}/1000000", etag='"pm1"'))
        if req.headers.get("if-none-match") == '"photo1"':
            return http.Response.make(304, b"", h(etag='"photo1"'))
        return http.Response.make(200, JPEG, h(content_type="image/jpeg", etag='"photo1"', last_modified="Wed, 01 Jan 2025 00:00:00 GMT"))
    if url.startswith("https://disaportaldata.gsi.go.jp/raster/"):
        return http.Response.make(404, b"<html>not found</html>", h(content_type="text/html"))
    if url.startswith("https://disaportal.gsi.go.jp/hazardmap/copyright/img/"):
        return http.Response.make(403, b"<html>denied</html>", h(content_type="text/html"))
    if url.startswith("https://msearch.gsi.go.jp/address-search/"):
        q = req.query.get("q", "")
        return http.Response.make(200, json.dumps([{"properties": {"title": q}}], ensure_ascii=False).encode(), h(content_type="application/json"))
    if url.startswith("https://www.data.jma.go.jp/vois/data/obs/"):
        if path.endswith(".php"):
            return http.Response.make(200, b"<html><script>x()</script>20261128121001.jpg</html>", h(content_type="text/html; charset=UTF-8", cache_control="max-age=600"))
        return http.Response.make(200, JPEG, h(content_type="image/jpeg", cache_control="max-age=600"))
    if url.startswith("https://www.j-shis.bosai.go.jp/feed/"):
        return http.Response.make(200, RSS.encode(), h(content_type="application/rss+xml; charset=UTF-8", etag='"feed1"'))
    if url.startswith("https://www.j-shis.bosai.go.jp/map/wms/"):
        if "Y9999" in path:
            return http.Response.make(200, b"<html>maintenance</html>", h(content_type="text/html; charset=UTF-8"))
        return http.Response.make(200, PNG, h(content_type="image/png"))
    if url.startswith("https://gibs.earthdata.nasa.gov/"):
        if path.endswith("/6/1/1.jpeg"):
            return http.Response.make(429, b"slow down", h(retry_after="120"))
        return http.Response.make(200, JPEG, h(content_type="image/jpeg", cache_control="max-age=259200"))
    return http.Response.make(599, b"unknown upstream", {})


def request(flow: http.HTTPFlow) -> None:
    req = flow.request
    if req.pretty_host == "counts.test":
        if req.method == "DELETE":
            calls.clear()
        if req.path == "/subscription":
            sub = {"p256dh": b64u(SUB_PUB), "auth": b64u(SUB_AUTH)}
            flow.response = http.Response.make(200, json.dumps(sub).encode(), {"content-type": "application/json"})
            return
        flow.response = http.Response.make(200, json.dumps(calls, ensure_ascii=False).encode(), {"content-type": "application/json"})
        return
    url = req.pretty_url
    host = req.pretty_host
    if WS and WS_PATHS.get(host) == req.path:
        # WebSocket はまね (ws.ts) へ。応答を作らずに通す
        calls.append({"method": req.method, "url": f"wss://{host}{req.path}", "ua": req.headers.get("user-agent")})
        req.scheme, req.host, req.port = "http", WS, 8765
        return
    call = {
        "method": req.method,
        "url": url,
        "range": req.headers.get("range"),
        "inm": req.headers.get("if-none-match"),
        "ims": req.headers.get("if-modified-since"),
        "ae": req.headers.get("accept-encoding"),
        "ua": req.headers.get("user-agent"),
        "cookie": req.headers.get("cookie"),
        "referer": req.headers.get("referer"),
    }
    if host == "idp.test":
        flow.response = idp(req.path.split("?")[0], req, call)
    elif host == "voicevox.test":
        flow.response = voicevox(req.path, req, call)
    else:
        flow.response = notify(host, req.path, req, call)
    if flow.response:
        # 3 本目の送り先へは、Bun も .NET も User-Agent と Accept-Encoding を自分で決めていない
        # (Bun は "Bun/1.5.0" と "gzip, deflate, br, zstd" を付け、.NET の HttpClient は付けない)。実行環境の既定なので比べない
        del call["ua"], call["ae"]
        calls.append(call)
        return
    flow.response = receive(url, req.path, req)
    if flow.response:
        call["accept"] = req.headers.get("accept")
    else:
        flow.response = answer(url, req.path, req)
    calls.append(call)
