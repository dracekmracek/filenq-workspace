#!/usr/bin/env python3
# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
"""
An independent HTTP server for the FilenQ network tool tests, written with the standard library only.

It is the oracle for the HTTP probe: http.server is a separate implementation of HTTP/1.x, so what it parses from a request and how it frames an
answer is evidence that does not come from the code under test. It serves a directory (files, a directory that redirects to its slash form, a
404) and a few routes that make a client visible:

  /echo               answers with the request exactly as this server parsed it (method, target, version, headers in order with their case, body)
  /redirect?status=N&to=URL
                      answers with status N and a Location header
  /chunked            answers with a chunked body (three chunks)
  /status/N           answers with status N and a short body
  /__log              the requests of every route above and of the files, as JSON; /__reset empties it

Everything listens on 127.0.0.1 only. It prints "READY <port>" when it accepts connections.
"""

import argparse
import functools
import json
import socketserver
import sys
import threading
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

LOG = []
LOCK = threading.Lock()


class Server(ThreadingHTTPServer):
    daemon_threads = True

    def server_bind(self):
        # HTTPServer.server_bind asks the resolver for the name of the address, which takes half a minute on a machine whose resolver is slow for 127.0.0.1.
        socketserver.TCPServer.server_bind(self)
        self.server_name = "127.0.0.1"
        self.server_port = self.server_address[1]


class Handler(SimpleHTTPRequestHandler):
    server_version = "FilenQOracle/1"
    sys_version = ""

    def log_message(self, format, *args):
        pass

    def _body(self):
        length = int(self.headers.get("Content-Length") or 0)

        return self.rfile.read(length) if length > 0 else b""

    def _entry(self, body):
        return {
            "method": self.command,
            "target": self.path,
            "version": self.request_version,
            "headers": [[name, value] for name, value in self.headers.items()],
            "body_hex": body.hex(),
        }

    def _send(self, status, body=b"", content_type="text/plain; charset=utf-8", headers=()):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))

        for name, value in headers:
            self.send_header(name, value)

        self.end_headers()

        if self.command != "HEAD":
            self.wfile.write(body)

    def _chunked(self):
        self.send_response(200)
        self.send_header("Content-Type", "text/plain; charset=utf-8")
        self.send_header("Transfer-Encoding", "chunked")
        self.end_headers()

        if self.command == "HEAD":
            return

        for part in (b"Hello, ", b"chunked ", b"world"):
            self.wfile.write(b"%X\r\n" % len(part) + part + b"\r\n")

        self.wfile.write(b"0\r\n\r\n")

    def _dynamic(self):
        parts = urlsplit(self.path)
        path = parts.path

        if path == "/__log":
            with LOCK:
                self._send(200, json.dumps(LOG).encode("utf-8"), "application/json")

            return True

        if path == "/__reset":
            with LOCK:
                LOG.clear()

            self._send(200, b"reset")

            return True

        if path not in ("/echo", "/redirect", "/chunked") and not path.startswith("/status/"):
            return False

        body = self._body()
        entry = self._entry(body)

        with LOCK:
            LOG.append(entry)

        if path == "/echo":
            self._send(200, json.dumps(entry).encode("utf-8"), "application/json")
        elif path == "/redirect":
            query = parse_qs(parts.query)
            status = int(query.get("status", ["302"])[0])
            target = query.get("to", [None])[0]
            self._send(status, b"redirecting", headers=[("Location", target)] if target else [])
        elif path == "/chunked":
            self._chunked()
        else:
            self._send(int(path.rsplit("/", 1)[1]), b"status")

        return True

    def _any(self):
        if not self._dynamic():
            self._send(404, b"no such route")

    def do_GET(self):
        if self._dynamic():
            return

        with LOCK:
            LOG.append(self._entry(b""))

        super().do_GET()

    def do_HEAD(self):
        if self._dynamic():
            return

        with LOCK:
            LOG.append(self._entry(b""))

        super().do_HEAD()

    do_POST = _any
    do_PUT = _any
    do_PATCH = _any
    do_DELETE = _any
    do_OPTIONS = _any


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True)
    parser.add_argument("--protocol", choices=["1.0", "1.1"], default="1.1")
    args = parser.parse_args()

    Handler.protocol_version = "HTTP/" + args.protocol

    server = Server(("127.0.0.1", 0), functools.partial(Handler, directory=args.root))

    print("READY %d" % server.server_address[1], flush=True)

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass

    return 0


if __name__ == "__main__":
    sys.exit(main())
