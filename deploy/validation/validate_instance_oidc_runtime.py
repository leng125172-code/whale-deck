#!/usr/bin/env python3
"""Exercise the actual API executable with isolated, loopback OIDC discovery.

No signed login, real identity account, database, cache or deployed instance is
claimed. Only synthetic credentials and private temporary key material are used.
"""
import argparse
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import http.client
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import sys
import threading
import time
from urllib.parse import parse_qs, urlsplit


def exercise(api, dotnet, directory, hosts, identity_hosts=None):
    origins = {name: f"http://{host}:9081" for name, host in zip(("internal", "external"), identity_hosts or hosts)}
    seen = []

    class Identity(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            name = "internal" if "whaledeck-internal/" in self.path else "external"
            base = origins[name] + "/application/o/whaledeck-" + name + "/"
            seen.append({"host": self.headers.get("Host"), "path": self.path,
                         "authorization": self.headers.get("Authorization") is not None})
            value = {"keys": []}
            if self.path.endswith("/.well-known/openid-configuration"):
                value = {"issuer": base, "authorization_endpoint": base + "authorize/",
                         "token_endpoint": base + "token/", "jwks_uri": base + "jwks/",
                         "response_types_supported": ["code"], "subject_types_supported": ["public"],
                         "id_token_signing_alg_values_supported": ["RS256"]}
            body = json.dumps(value).encode()
            self.send_response(200)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            self.wfile.write(body)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Identity)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    environment = {key: os.environ[key] for key in ("PATH", "DOTNET_ROOT", "LANG") if key in os.environ}
    environment.update({
        "ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
        "ConnectionStrings__WhaleDeck": "Host=127.0.0.1;Port=1;Username=unused;Database=unused;Timeout=1",
        "DataProtection__KeyDirectory": str(directory / "keys"),
        "AllowedHosts": "localhost;127.0.0.1", "Authentication__Oidc__Enabled": "true",
        "Serilog__MinimumLevel__Default": "Warning", "HTTP_PROXY": "", "HTTPS_PROXY": "",
        "ALL_PROXY": "", "NO_PROXY": "*",
    })
    for name in ("Internal", "External"):
        prefix = "Authentication__Oidc__" + name + "__"
        environment.update({
            prefix + "Authority": origins[name.lower()] + "/application/o/whaledeck-" + name.lower() + "/",
            prefix + "PanelOrigin": "http://" + hosts[0 if name == "Internal" else 1] + ":8080",
            prefix + "ClientId": "synthetic-" + name, prefix + "ClientSecret": "SYNTHETIC_ONLY",
            prefix + "BackchannelHost": "127.0.0.1", prefix + "BackchannelPort": str(server.server_port),
            prefix + "CallbackPath": "/signin-oidc/" + name.lower(),
            prefix + "SignedOutCallbackPath": "/signout-callback-oidc/" + name.lower(),
        })

    def get(path, host="127.0.0.1"):
        connection = http.client.HTTPConnection("127.0.0.1", port, timeout=3)
        try:
            connection.request("GET", path, headers={"Host": host + ":8080"})
            response = connection.getresponse()
            response.read()
            headers = response.getheaders()
            return response.status, dict(headers), [value for key, value in headers if key.lower() == "set-cookie"]
        finally:
            connection.close()

    directory.mkdir(mode=0o700)
    process = None
    try:
        with (directory / "api.log").open("x") as log:
            process = subprocess.Popen([str(dotnet), str(api), "--contentRoot", str(directory)],
                                       cwd=directory, env=environment, stdout=log, stderr=subprocess.STDOUT)
            ready = False
            deadline = time.monotonic() + 30
            while time.monotonic() < deadline and process.poll() is None:
                try:
                    if get("/health/live")[0] == 200:
                        ready = True
                        break
                except (OSError, http.client.HTTPException):
                    pass
                time.sleep(.1)
            if not ready:
                raise RuntimeError("Isolated API startup failed.")
            results = []
            for name, host in zip(("internal", "external"), hosts):
                status, headers, _ = get("/api/v1/auth/login?returnUrl=%2Ftavern%2Fchat", host)
                expected = "/signin-oidc/" + name + "/prepare?returnUrl=%2Ftavern%2Fchat"
                assert status == 302 and headers["Location"] == expected
                status, headers, cookies = get(headers["Location"], host)
                redirect = urlsplit(headers["Location"])
                assert status == 302
                assert redirect.scheme + "://" + redirect.netloc == origins[name]
                assert redirect.path == "/application/o/whaledeck-" + name + "/authorize/"
                assert parse_qs(redirect.query)["redirect_uri"] == [f"http://{host}:8080/signin-oidc/{name}"]
                assert len(cookies) == 2 and all("whaledeck.oidc.Authentik" + name.title() in value for value in cookies)
                before = len(seen)
                status, _, cookies = get("/api/v1/auth/me", host)
                assert status == 401 and not cookies and len(seen) == before
                status, headers, cookies = get("/api/v1/auth/login?returnUrl=https%3A%2F%2Funapproved.invalid", host)
                assert status == 302 and headers["Location"].endswith("returnUrl=%2F") and not cookies
                results.append({"network": name, "host": host, "prepare": 302,
                                "identityOrigin": origins[name], "anonymousApi": 401})
            status, _, cookies = get("/api/v1/auth/login", "unapproved.example.test")
            assert status == 400 and not cookies
            assert len(seen) == 4 and not any(item["authorization"] for item in seen)
            assert {item["host"] for item in seen} == {urlsplit(origin).netloc for origin in origins.values()}
    finally:
        if process is not None:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(15)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(5)
        server.shutdown()
        server.server_close()
        thread.join(2)
    assert process is not None and process.poll() is not None and not thread.is_alive()
    return {"requests": results, "metadata": seen, "unknownHost": 400, "apiStopped": True}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--api", required=True, type=Path)
    parser.add_argument("--dotnet", required=True)
    parser.add_argument("--work-root", required=True, type=Path)
    args = parser.parse_args()
    # The caller owns a fresh private directory; never operate on a deployment.
    if not args.api.is_file() or not args.work_root.is_dir() or any(args.work_root.iterdir()):
        raise ValueError("A built API and a fresh private evidence directory are required.")
    api = args.api.resolve()
    args.work_root = args.work_root.resolve()
    cases = [("10.32.4.7", "10.32.4.8"), ("panel-a.example.test", "panel-b.example.test"),
             ("[2001:db8::42]", "[2001:db8::43]")]
    result = [exercise(api, args.dotnet, args.work_root / str(index), hosts) for index, hosts in enumerate(cases)]
    result.append(exercise(api, args.dotnet, args.work_root / "separate-identity", cases[1],
                           ("identity-a.example.test", "identity-b.example.test")))
    print(json.dumps({"profiles": result, "apiSha256": hashlib.sha256(api.read_bytes()).hexdigest(),
                      "realIdentityAuthentication": False, "network": "loopback-only"}))


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(143))
    main()
