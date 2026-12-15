"""Exercise all presentation operations without leaking private request errors."""
import contextlib
import io
import json
import os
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
    ("application-read", "provider-read", "icon-list", "icon-upload", "provider-update", "application-update", "icon-verify")
)]


class Server:
    def __init__(self, fail_at=None, failure=None):
        self.calls = []
        self.icons = {}
        self.fail_at = fail_at
        self.failure = failure
        self.origins = {"internal": "https://panel.example.test:9443", "external": "http://[2001:db8::42]:8080"}
        self.callbacks = None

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
                        value = {"provider": 1 if "internal/" in url else 2}
                    else:
                        value = {**kwargs["json"], "meta_icon_url": "/media/" + kwargs["json"]["meta_icon"]}
                elif "providers/oauth2/" in url and method == "GET":
                    slug = "internal" if url.endswith("/1/") else "external"
                    value = {"redirect_uris": server.callbacks if server.callbacks is not None else [{
                        "matching_mode": "strict", "redirect_uri_type": "authorization",
                        "url": server.origins[slug] + "/signin-oidc/" + slug,
                    }, {"matching_mode": "regex", "redirect_uri_type": "authorization", "url": "ignored"}]}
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
        self.assertEqual(len(server.calls), 15)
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

    def test_installer_retries_only_the_timed_out_get_once(self):
        for index, stage in enumerate(STAGES, 1):
            with self.subTest(stage=stage), patch("time.sleep") as sleep:
                server = Server(index, requests.ReadTimeout(PRIVATE))
                progress = SYNC["SyncProgress"](retry_install_read=True)
                if stage.endswith(("update", "upload")):
                    with self.assertRaises(requests.ReadTimeout):
                        self.run_sync(server, progress)
                    self.assertEqual(len(server.calls), index)
                    sleep.assert_not_called()
                else:
                    self.run_sync(server, progress)
                    self.assertEqual(len(server.calls), len(STAGES) + 1)
                    self.assertEqual(server.calls[index - 1], server.calls[index])
                    self.assertEqual(server.calls[index][0], "GET")
                    sleep.assert_called_once_with(2)

    def test_installation_has_one_retry_total_and_never_retries_http_errors(self):
        for code in [403, 429, 500, 503]:
            server = Server(2, code)
            with self.assertRaises(requests.HTTPError):
                self.run_sync(server, SYNC["SyncProgress"](retry_install_read=True))
            self.assertEqual(len(server.calls), 2)
        progress = SYNC["SyncProgress"](retry_install_read=True)
        session = Server().session()
        with patch.object(session, "request", side_effect=requests.ReadTimeout(PRIVATE)) as call, \
                patch("time.sleep") as sleep, contextlib.redirect_stdout(io.StringIO()) as output:
            for count, stage in [(2, "internal-application-read"), (3, "external-application-read")]:
                with self.assertRaises(requests.ReadTimeout) as error:
                    progress.request(stage, session, "GET", PRIVATE, timeout=20)
                self.assertEqual(call.call_count, count)
                self.assertNotIn(PRIVATE, progress.failure(error.exception))
        self.assertNotIn(PRIVATE, output.getvalue())
        self.assertEqual(output.getvalue().count("Retrying once"), 1)
        sleep.assert_called_once_with(2)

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

    def test_installer_cli_retries_the_same_local_read(self):
        server = Server(2, requests.ReadTimeout(PRIVATE))
        with tempfile.TemporaryDirectory() as temporary:
            fragment = Path(temporary) / "private.env"
            fragment.write_text("WHALEDECK_AUTHENTIK_API_TOKEN=" + PRIVATE + "\n")
            with patch.object(sys, "argv", ["sync", "--env-file", str(fragment)]), \
                    patch.dict(os.environ, {"WHALEDECK_AUTHENTIK_INSTALL_GATEWAY": "1"}), \
                    patch.object(requests, "Session", server.session), patch("time.sleep") as sleep, \
                    contextlib.redirect_stdout(io.StringIO()) as output:
                runpy.run_path(str(ROOT / "deploy/install/sync-authentik-presentation.py"), run_name="__main__")
        sleep.assert_called_once_with(2)
        self.assertNotIn(PRIVATE, output.getvalue())
        self.assertEqual(server.calls[1], server.calls[2])
        self.assertEqual(server.calls[1][:2], ("GET", "http://127.0.0.1:18081/api/v3/core/applications/whaledeck-internal/"))
        self.assertEqual(len(server.calls), len(STAGES) + 1)

    def test_cli_failure_reports_only_the_safe_stage(self):
        server = Server(3, requests.ReadTimeout(PRIVATE))
        with tempfile.TemporaryDirectory() as temporary:
            fragment = Path(temporary) / "private.env"
            fragment.write_text("WHALEDECK_AUTHENTIK_API_TOKEN=" + PRIVATE + "\n")
            with patch.object(sys, "argv", ["sync", "--env-file", str(fragment)]), \
                    patch.object(requests, "Session", server.session), self.assertRaises(SystemExit) as caught:
                runpy.run_path(str(ROOT / "deploy/install/sync-authentik-presentation.py"), run_name="__main__")
        self.assertIn("stage=internal-provider-read, kind=timeout", str(caught.exception))
        self.assertNotIn(PRIVATE, str(caught.exception))
        self.assertTrue(caught.exception.__suppress_context__)
        self.assertEqual(len(server.calls), 3)


    def test_launch_links_follow_each_real_callback_including_https_ports_and_ipv6(self):
        server = Server()
        self.run_sync(server, SYNC["SyncProgress"]())
        updates = [call for call in server.calls if call[0] == "PATCH" and "core/applications/" in call[1]]
        self.assertEqual(len(updates), 2)
        for call, slug in zip(updates, ("internal", "external")):
            self.assertEqual(call[2]["json"]["meta_launch_url"], server.origins[slug] + "/api/v1/auth/login?returnUrl=%2F")
            self.assertIn(server.origins[slug], call[2]["json"]["meta_description"])
        self.assertTrue(all(call[1].startswith(SYNC["ORIGIN"] + "/") for call in server.calls))

    def test_invalid_or_ambiguous_callbacks_fail_before_any_write(self):
        def callback(url, mode="strict"):
            return {"url": url, "matching_mode": mode, "redirect_uri_type": "authorization"}
        cases = [[], [callback("http://10.32.4.7:8080/signin-oidc/internal", "regex")],
                 [callback("http://10.32.4.7:8080/signin-oidc/internal"), callback("https://other.test/signin-oidc/internal")]]
        invalid = ["http://user:secret@panel.test/signin-oidc/internal", "http://panel.test:0/signin-oidc/internal",
                   "http://panel.test:70000/signin-oidc/internal", "http://panel.test/signin-oidc/internal?q=secret",
                   "http://panel.test/signin-oidc/internal#fragment", "file:///signin-oidc/internal",
                   "http://panel.test\\evil/signin-oidc/internal", "http://panel.test\n/signin-oidc/internal",
                   "http://bad%40host/signin-oidc/internal", "http://bad;host/signin-oidc/internal"]
        cases.extend([callback(url)] for url in invalid)
        for redirects in cases:
            with self.subTest(redirects=redirects):
                server = Server(); server.callbacks = redirects
                progress = SYNC["SyncProgress"]()
                with self.assertRaises(ValueError) as caught:
                    self.run_sync(server, progress)
                self.assertFalse(any(call[0] != "GET" for call in server.calls))
                self.assertEqual(progress.stage, "internal-provider-read")
                self.assertNotIn("secret", progress.failure(caught.exception))

    def test_explicit_default_ports_ipv4_and_duplicate_origin_are_valid(self):
        for origin in ("http://10.32.4.7:8080", "https://panel.example.test", "http://localhost:8080"):
            item = {"url": origin + "/signin-oidc/internal", "matching_mode": "strict", "redirect_uri_type": "authorization"}
            self.assertEqual(SYNC["panel_origin"]({"redirect_uris": [item, item]}, "internal"), origin)


if __name__ == "__main__":
    unittest.main()
