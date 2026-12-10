"""Exercise all presentation operations without leaking private request errors."""
import contextlib
import io
import json
from pathlib import Path
import runpy
import sys
import tempfile
import unittest
from unittest.mock import patch

import requests


ROOT = Path(__file__).resolve().parents[1]
SYNC = runpy.run_path(str(ROOT / "deploy/install/sync-authentik-presentation.py"))
PRIVATE = "private-token-and-response-body"
STAGES = ["invalidation-flow", *(
    f"{slug}-{operation}" for slug in ("internal", "external") for operation in
    ("icon-list", "icon-upload", "application-read", "provider-update", "application-update", "icon-verify")
)]


class Server:
    def __init__(self, fail_at=None, failure=None):
        self.calls = []
        self.icons = {}
        self.fail_at = fail_at
        self.failure = failure

    def session(self):
        server = self

        class Session:
            def __init__(self):
                self.headers = {}
                self.trust_env = True

            def __enter__(self):
                return self

            def __exit__(self, *args):
                pass

            def request(self, method, url, **kwargs):
                server.calls.append((method, url, kwargs, dict(self.headers), self.trust_env))
                if len(server.calls) == server.fail_at:
                    if isinstance(server.failure, Exception):
                        raise server.failure
                    response = requests.Response()
                    response.status_code = server.failure
                    response.url = "http://" + PRIVATE
                    response._content = PRIVATE.encode()
                    return response
                value = {}
                body = None
                if "flows/instances/" in url:
                    value = {"results": [{"slug": "default-invalidation-flow", "pk": "flow-id"}]}
                elif "admin/file/" in url:
                    if method == "GET":
                        value = []
                    else:
                        name, body, _ = kwargs["files"]["file"]
                        server.icons[name] = body
                        body = None
                elif "core/applications/" in url:
                    if method == "GET":
                        value = {"provider": 1}
                    else:
                        value = {**kwargs["json"], "meta_icon_url": "/media/" + kwargs["json"]["meta_icon"]}
                elif "/media/" in url:
                    body = server.icons[url.rsplit("/", 1)[1]]
                response = requests.Response()
                response.status_code = 200
                response._content = body if body is not None else json.dumps(value).encode()
                return response

        return Session()


class PresentationDiagnosticsTests(unittest.TestCase):
    def run_sync(self, server, progress):
        with tempfile.TemporaryDirectory() as temporary:
            fragment = Path(temporary) / "private.env"
            fragment.write_text("WHALEDECK_AUTHENTIK_API_TOKEN=" + PRIVATE + "\n")
            with patch.object(sys, "argv", ["sync", "--env-file", str(fragment)]), \
                    patch.object(requests, "Session", server.session), contextlib.redirect_stdout(io.StringIO()):
                SYNC["main"](progress)

    def test_all_operations_keep_budgets_identity_and_anonymous_media(self):
        server = Server()
        self.run_sync(server, SYNC["SyncProgress"]())
        self.assertEqual(len(server.calls), 13)
        for index, (method, url, kwargs, headers, trust_env) in enumerate(server.calls):
            self.assertFalse(trust_env)
            self.assertEqual(kwargs["timeout"], 30 if STAGES[index].endswith(("upload", "verify")) else 20)
            if STAGES[index].endswith("verify"):
                self.assertEqual(headers, {})
                self.assertFalse(kwargs["allow_redirects"])
                self.assertTrue(url.startswith(SYNC["ORIGIN"] + "/media/"))
            else:
                self.assertEqual(headers["Authorization"], "Bearer " + PRIVATE)

    def test_each_timeout_identifies_stage_without_retry_or_private_text(self):
        for index, stage in enumerate(STAGES, 1):
            with self.subTest(stage=stage):
                server = Server(index, requests.ReadTimeout(PRIVATE))
                progress = SYNC["SyncProgress"]()
                with self.assertRaises(requests.ReadTimeout) as caught:
                    self.run_sync(server, progress)
                message = progress.failure(caught.exception)
                self.assertIn("stage=" + stage + ", kind=timeout", message)
                self.assertNotIn(PRIVATE, message)
                self.assertNotIn("HTTP=", message)
                self.assertEqual(len(server.calls), index)

    def test_each_http_failure_identifies_status_without_response_or_url(self):
        for index, stage in enumerate(STAGES, 1):
            with self.subTest(stage=stage):
                server = Server(index, 403)
                progress = SYNC["SyncProgress"]()
                with self.assertRaises(requests.HTTPError) as caught:
                    self.run_sync(server, progress)
                message = progress.failure(caught.exception)
                self.assertIn("stage=" + stage + ", kind=http, HTTP=403", message)
                self.assertNotIn(PRIVATE, message)
                self.assertEqual(len(server.calls), index)

    def test_exception_categories_are_closed_and_never_echo_messages(self):
        progress = SYNC["SyncProgress"]()
        for error, kind in [(requests.ConnectionError(PRIVATE), "connection"),
                            (requests.RequestException(PRIVATE), "request"),
                            (ValueError(PRIVATE), "invalid-data"), (KeyError(PRIVATE), "invalid-data"),
                            (RuntimeError(PRIVATE), "operation")]:
            message = progress.failure(error)
            self.assertIn("stage=configuration, kind=" + kind, message)
            self.assertNotIn(PRIVATE, message)

    def test_cli_failure_reports_only_the_safe_stage(self):
        server = Server(3, requests.ReadTimeout(PRIVATE))
        with tempfile.TemporaryDirectory() as temporary:
            fragment = Path(temporary) / "private.env"
            fragment.write_text("WHALEDECK_AUTHENTIK_API_TOKEN=" + PRIVATE + "\n")
            with patch.object(sys, "argv", ["sync", "--env-file", str(fragment)]), \
                    patch.object(requests, "Session", server.session), self.assertRaises(SystemExit) as caught:
                runpy.run_path(str(ROOT / "deploy/install/sync-authentik-presentation.py"), run_name="__main__")
        self.assertIn("stage=internal-icon-upload, kind=timeout", str(caught.exception))
        self.assertNotIn(PRIVATE, str(caught.exception))
        self.assertTrue(caught.exception.__suppress_context__)
        self.assertEqual(len(server.calls), 3)


if __name__ == "__main__":
    unittest.main()
