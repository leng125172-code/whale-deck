"""Real loopback HTTP fixture; does not claim an installed Authentik test."""
import contextlib
from email import policy
from email.parser import BytesParser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
from pathlib import Path
import runpy
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
SYNC = runpy.run_path(str(ROOT / "deploy/install/sync-authentik-presentation.py"))
TOKEN = "SYNTHETIC_LOOPBACK_PRESENTATION_TOKEN"


class PresentationWireTests(unittest.TestCase):
    def exercise(self, invalid=False, delay_first_application=False):
        retry_seen = threading.Event()
        calls, images, updates = [], {}, []
        origins = {1: "http://10.32.4.7:8080", 2: "https://panel.example.test:9443"}

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def handle_request(self):
                length = int(self.headers.get("Content-Length", "0"))
                if not 0 <= length <= 1048576:
                    self.send_error(413)
                    return
                body = self.rfile.read(length)
                calls.append((self.command, self.path, self.headers.get("Authorization")))
                value, content, status = {}, None, 200
                if self.path.startswith("/api/v3/flows/instances/"):
                    value = {"results": [{"slug": "default-invalidation-flow", "pk": "flow-id"}]}
                elif self.path.startswith("/api/v3/core/applications/"):
                    if self.command == "GET":
                        if delay_first_application and self.path.endswith("internal/"):
                            if len(calls) == 2:
                                # Let the real 20-second read timeout elapse without sending a response.
                                retry_seen.wait(30)
                                return
                            retry_seen.set()
                        value = {"provider": 1 if self.path.endswith("internal/") else 2}
                    else:
                        value = json.loads(body)
                        updates.append(value)
                        value["meta_icon_url"] = "/media/" + value["meta_icon"]
                elif self.path.startswith("/api/v3/providers/oauth2/"):
                    if self.command == "GET":
                        identifier = int(self.path.rstrip("/").rsplit("/", 1)[1])
                        slug = "internal" if identifier == 1 else "external"
                        callback = {"matching_mode": "strict", "redirect_uri_type": "authorization",
                                    "url": origins[identifier] + "/signin-oidc/" + slug}
                        value = {"redirect_uris": [callback] if not invalid else []}
                elif self.path.startswith("/api/v3/admin/file/"):
                    if self.command == "GET":
                        value = []
                    else:
                        message = BytesParser(policy=policy.default).parsebytes(
                            ("Content-Type: " + self.headers["Content-Type"] + "\r\n\r\n").encode() + body)
                        for part in message.iter_parts():
                            filename = part.get_filename()
                            if filename:
                                images[filename] = part.get_payload(decode=True)
                elif self.path.startswith("/media/"):
                    content = images[self.path.removeprefix("/media/")]
                else:
                    status = 404
                encoded = content if content is not None else json.dumps(value).encode()
                self.send_response(status)
                self.send_header("Content-Length", str(len(encoded)))
                self.send_header("Content-Type", "application/json" if content is None else "image/svg+xml")
                self.end_headers()
                self.wfile.write(encoded)

            do_GET = handle_request
            do_POST = handle_request
            do_PATCH = handle_request

        server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        try:
            with tempfile.TemporaryDirectory() as temporary:
                fragment = Path(temporary) / "private.env"
                fragment.write_text("WHALEDECK_AUTHENTIK_API_TOKEN=" + TOKEN + "\n")
                progress = SYNC["SyncProgress"](retry_install_read=delay_first_application)
                with patch.object(sys, "argv", ["sync", "--env-file", str(fragment)]), \
                        patch.dict(SYNC["main"].__globals__, {"ORIGIN": f"http://127.0.0.1:{server.server_port}"}), \
                        contextlib.redirect_stdout(io.StringIO()) as output:
                    if invalid:
                        with self.assertRaises(ValueError):
                            SYNC["main"](progress)
                    else:
                        SYNC["main"](progress)
                    if delay_first_application:
                        self.assertTrue(retry_seen.is_set())
                        self.assertEqual(output.getvalue().count("Retrying once"), 1)
                        self.assertIn("stage=internal-application-read", output.getvalue())
                        self.assertNotIn(TOKEN, output.getvalue())
        finally:
            retry_seen.set()
            server.shutdown()
            server.server_close()
            worker.join(2)
        self.assertFalse(worker.is_alive())
        return calls, updates, images, origins

    def test_real_http_keeps_token_on_local_api_and_uses_actual_instance_links(self):
        calls, updates, images, origins = self.exercise()
        self.assertEqual(len(calls), 15)
        self.assertEqual(len(images), 2)
        self.assertEqual([item["meta_launch_url"] for item in updates],
                         [origins[key] + "/api/v1/auth/login?returnUrl=%2F" for key in (1, 2)])
        for method, path, authorization in calls:
            self.assertEqual(authorization, None if path.startswith("/media/") else "Bearer " + TOKEN)
            if path.startswith("/media/"):
                self.assertEqual(method, "GET")

    def test_real_http_recovers_when_the_first_application_read_exceeds_twenty_seconds(self):
        calls, updates, images, _ = self.exercise(delay_first_application=True)
        self.assertEqual(len(calls), 16)
        self.assertEqual(calls[1], calls[2])
        self.assertEqual(calls[1][:2], ("GET", "/api/v3/core/applications/whaledeck-internal/"))
        self.assertEqual(sum(method == "POST" for method, _, _ in calls), 2)
        self.assertEqual(sum(method == "PATCH" for method, _, _ in calls), 4)
        self.assertEqual(len(updates), 2)
        self.assertEqual(len(images), 2)

    def test_real_http_missing_explicit_callback_stops_before_writes(self):
        calls, updates, images, _ = self.exercise(invalid=True)
        self.assertEqual(len(calls), 3)
        self.assertTrue(all(method == "GET" for method, _, _ in calls))
        self.assertEqual(updates, [])
        self.assertEqual(images, {})


if __name__ == "__main__":
    unittest.main()
