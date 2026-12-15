"""A fixed, local packing calculator for WhaleDeck runtime checks."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import http.client
import json
import os
import re
import sys

ASSETS = {
    "/": ("index.html", "text/html"),
    "/app.js": ("app.js", "text/javascript"),
    "/app.css": ("app.css", "text/css"),
}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def reply(self, status, body, mime="application/json"):
        self.send_response(status)
        self.send_header("Content-Type", mime + "; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path == "/healthz":
            return self.reply(200, b"ok", "text/plain")
        if self.path in ASSETS:
            filename, mime = ASSETS[self.path]
            return self.reply(200, (Path("/app/public") / filename).read_bytes(), mime)
        if self.path.partition("?")[0] != "/api/packing":
            return self.reply(404, b"")
        match = re.fullmatch(r"/api/packing\?pieces=([1-9][0-9]{0,5})", self.path)
        if not match:
            return self.reply(400, b'{"error":"invalid_quantity"}')
        pieces = int(match[1])
        self.reply(200, json.dumps({
            "runtime": "Python", "pieces": pieces, "capacity": capacity,
            "boxes": (pieces + capacity - 1) // capacity, "lastBox": (pieces - 1) % capacity + 1,
        }).encode())


if __name__ == "__main__":
    if sys.argv[1:] == ["--health"]:
        conn = http.client.HTTPConnection("127.0.0.1", 8080, timeout=2)
        conn.request("GET", "/healthz")
        response = conn.getresponse()
        sys.exit(0 if response.status == 200 and response.read() == b"ok" else 1)
    value = os.environ.get("BOX_CAPACITY", "12")
    if not re.fullmatch(r"[1-9][0-9]{0,5}", value):
        sys.exit(2)
    capacity = int(value)
    with ThreadingHTTPServer(("0.0.0.0", 8080), Handler) as server:
        server.serve_forever()
