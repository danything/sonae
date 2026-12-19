# 配信元のまね (mitmproxy のアドオン)。Bun 版と .NET 版はそれぞれ自分の mitmdump を HTTPS_PROXY に向け、
# 外へは 1 本もつながない。答えはパスで決まり、どちらにも同じものを返す。
# 受けた要求 (メソッド・URL・Range・条件のヘッダー・User-Agent) は数えておき、http://counts.test/ で JSON で返す
# (中継が配信元へ何回取りに行ったかを、A と B で突き合わせる)。
import gzip
import json

from mitmproxy import http

calls: list[dict] = []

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
        flow.response = http.Response.make(200, json.dumps(calls, ensure_ascii=False).encode(), {"content-type": "application/json"})
        return
    url = req.pretty_url
    calls.append({
        "method": req.method,
        "url": url,
        "range": req.headers.get("range"),
        "inm": req.headers.get("if-none-match"),
        "ims": req.headers.get("if-modified-since"),
        "ae": req.headers.get("accept-encoding"),
        "ua": req.headers.get("user-agent"),
        "cookie": req.headers.get("cookie"),
        "referer": req.headers.get("referer"),
    })
    flow.response = answer(url, req.path, req)
