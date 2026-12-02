#!/usr/bin/env python3
"""Tiny mock catalog API (open-licensed Blender films) matching the plugin's default endpoint/mapping config.
Run: python3 tools/mock-api/server.py [port]"""
import json, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs

CATS = [{"id": "films", "title": "Blender Open Movies", "image": "https://peach.blender.org/wp-content/uploads/title_anouncement.jpg"}]
ITEMS = {
    "bbb": {"id": "bbb", "title": "Big Buck Bunny", "description": "CC-BY Blender Foundation", "year": 2008, "type": "movie",
            "image": "https://upload.wikimedia.org/wikipedia/commons/thumb/c/c5/Big_buck_bunny_poster_big.jpg/500px-Big_buck_bunny_poster_big.jpg",
            "stream_url": "https://archive.org/download/BigBuckBunny_124/Content/big_buck_bunny_720p_surround.mp4"},
    "sintel": {"id": "sintel", "title": "Sintel (trailer)", "description": "CC-BY Blender Foundation", "year": 2010, "type": "movie",
               "image": "https://upload.wikimedia.org/wikipedia/commons/thumb/8/8f/Sintel_poster.jpg/500px-Sintel_poster.jpg",
               "stream_url": "https://download.blender.org/durian/trailer/sintel_trailer-480p.mp4"},
}
def listing(items): return {"items": [{k: v for k, v in i.items() if k != "stream_url"} for i in items], "total": len(items)}

class H(BaseHTTPRequestHandler):
    def _send(self, code, body):
        data = json.dumps(body).encode()
        self.send_response(code); self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data))); self.end_headers(); self.wfile.write(data)
    def do_GET(self):
        u = urlparse(self.path); p = u.path.rstrip("/"); q = parse_qs(u.query)
        if p in ("", "/health"): return self._send(200, {"ok": True})
        if p == "/api/v1/categories": return self._send(200, {"items": CATS})
        if p.startswith("/api/v1/categories/") and p.endswith("/items"): return self._send(200, listing(ITEMS.values()))
        if p == "/api/v1/search":
            term = (q.get("q", [""])[0]).lower()
            return self._send(200, listing([i for i in ITEMS.values() if term in i["title"].lower()]))
        if p.startswith("/api/v1/items/"):
            item = ITEMS.get(p.rsplit("/", 1)[1])
            return self._send(200, {"stream_url": item["stream_url"], "quality": "SD"}) if item else self._send(404, {"error": "not found"})
        self._send(404, {"error": "not found"})
    def log_message(self, fmt, *a): print(self.address_string(), fmt % a)

if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8099
    print(f"Mock API on 0.0.0.0:{port}"); ThreadingHTTPServer(("0.0.0.0", port), H).serve_forever()
