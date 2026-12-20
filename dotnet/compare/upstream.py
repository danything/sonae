# 配信元のまね (mitmproxy のアドオン)。Bun 版と .NET 版はそれぞれ自分の mitmdump を HTTPS_PROXY に向け、
# 外へは 1 本もつながない。答えはパスで決まり、どちらにも同じものを返す。
# 受けた要求 (メソッド・URL・Range・条件のヘッダー・User-Agent) は数えておき、http://counts.test/ で JSON で返す
# (中継が配信元へ何回取りに行ったかを、A と B で突き合わせる)。
#
# 受信の突き合わせ (receive.ts) では、tests/fixtures (/fixtures に読み取り専用で置く) の電文を情報源の答えにする。
# WebSocket (P2P・Wolfx・EMSC) は行き先を SONAE_WS (ws.ts) に変える。B は HTTPS_PROXY で、
# A (Bun の WebSocket は HTTPS_PROXY を使わない) は /etc/hosts でこの mitmdump の reverse の口 (443) に来る。
import gzip
import json
import os
import re
from pathlib import Path

from mitmproxy import http

calls: list[dict] = []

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
    flow.response = receive(url, req.path, req)
    if flow.response:
        call["accept"] = req.headers.get("accept")
    else:
        flow.response = answer(url, req.path, req)
    calls.append(call)
