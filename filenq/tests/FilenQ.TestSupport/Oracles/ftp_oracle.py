#!/usr/bin/env python3
# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
"""
A throwaway FTP / FTPS server for the FilenQ integration tests: pyftpdlib behind a small command line.

pyftpdlib is an independent implementation of the protocol, so what a FilenQ client does against it is evidence
about the client and not about code written by the same author. This script is only ever started by the test
fixture, listens on the loopback address, serves one directory with one account and writes nothing outside the
directory and the log file that it is told about.

The password is read from the environment variable named by --password-env and never from the command line.
The log never holds it either: the argument of a PASS command is written as "***".

On stdout the script prints one line "READY <port>" when it accepts connections, then stays silent.

Log lines (one per line, flushed at once):
  CMD <command> [argument]    a command line the server received
  DATA secure=<0|1>           a data connection that was opened, and whether it is inside TLS
"""

import argparse
import os
import sys
import threading


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=0)
    parser.add_argument("--mode", choices=["plain", "explicit", "implicit"], default="plain")
    parser.add_argument("--cert")
    parser.add_argument("--key")
    parser.add_argument("--user", default="tester")
    parser.add_argument("--password-env", default="FILENQ_FTP_PASSWORD")
    parser.add_argument("--perm", default="elradfmwMT")
    parser.add_argument("--passive-ports", help="first-last, for example 50000-50100")
    parser.add_argument("--masquerade-address", help="the address that the server announces in its reply to PASV")
    parser.add_argument("--require-tls-control", action="store_true", help="refuse USER and PASS before the control connection is secure")
    parser.add_argument("--require-tls-data", action="store_true", help="refuse the opening of a data connection without PROT P")
    parser.add_argument("--disable", default="", help="comma separated commands that the server does not know, for example MLSD,MLST,MFMT")
    parser.add_argument("--rnto-refuses-existing", action="store_true", help="answers 550 to a rename onto a path that exists, like the servers that do not replace a file by renaming over it")
    parser.add_argument("--hide-from-listing", default="", help="comma separated names of entries that no listing shows, though the entries are there and can be asked for")
    parser.add_argument("--bytes-per-second", type=int, default=0, help="limits the speed of every data connection (plain mode only), so that a transfer lasts long enough to be canceled")
    parser.add_argument("--log", help="file that receives the CMD and DATA lines")
    args = parser.parse_args()

    from pyftpdlib.authorizers import DummyAuthorizer
    from pyftpdlib.handlers import DTPHandler, FTPHandler
    from pyftpdlib.servers import FTPServer

    password = os.environ[args.password_env]
    root = os.path.realpath(args.root)

    log_lock = threading.Lock()

    def log(line: str) -> None:
        if not args.log:
            return

        with log_lock, open(args.log, "a", encoding="utf-8") as handle:
            handle.write(line + "\n")
            handle.flush()

    authorizer = DummyAuthorizer()
    authorizer.add_user(args.user, password, root, perm=args.perm)

    class LoggingControl:
        def pre_process_command(self, line, cmd, arg):
            shown = "***" if cmd == "PASS" else arg
            log(f"CMD {cmd} {shown}".rstrip())
            return super().pre_process_command(line, cmd, arg)

    if args.mode == "plain":
        if args.bytes_per_second > 0:
            from pyftpdlib.handlers import ThrottledDTPHandler

            class PlainBase(ThrottledDTPHandler):
                read_limit = args.bytes_per_second
                write_limit = args.bytes_per_second
        else:
            PlainBase = DTPHandler

        class PlainData(PlainBase):
            def __init__(self, sock, cmd_channel):
                super().__init__(sock, cmd_channel)
                log("DATA secure=0")

        class Handler(LoggingControl, FTPHandler):
            dtp_handler = PlainData
    else:
        from pyftpdlib.handlers import TLS_DTPHandler, TLS_FTPHandler

        if not args.cert or not args.key:
            print("--cert and --key are required for TLS", file=sys.stderr)
            return 2

        class SecureData(TLS_DTPHandler):
            def __init__(self, sock, cmd_channel):
                super().__init__(sock, cmd_channel)
                log(f"DATA secure={1 if cmd_channel._prot else 0}")

        class Handler(LoggingControl, TLS_FTPHandler):
            certfile = args.cert
            keyfile = args.key
            tls_control_required = args.require_tls_control or args.mode == "implicit"
            tls_data_required = args.require_tls_data
            dtp_handler = SecureData

            def __init__(self, conn, server, ioloop=None):
                super().__init__(conn, server, ioloop)
                # Implicit TLS: the handshake comes before the greeting, which the server sends only after the constructor returns.
                if args.mode == "implicit" and self.connected:
                    self.secure_connection(self.ssl_context)

    if args.rnto_refuses_existing:
        original_rnto = Handler.ftp_RNTO

        def ftp_RNTO(self, path):
            # The handler is given a path of the file system already, not the path as the client wrote it.
            if self.fs.lexists(path):
                self._rnfr = None
                self.respond("550 File exists.")
                return None

            return original_rnto(self, path)

        Handler.ftp_RNTO = ftp_RNTO

    hidden = {name for name in args.hide_from_listing.split(",") if name}
    if hidden:
        from pyftpdlib.filesystems import AbstractedFS

        class ListingFS(AbstractedFS):
            def listdir(self, path):
                return [name for name in super().listdir(path) if name not in hidden]

        Handler.abstracted_fs = ListingFS

    Handler.authorizer = authorizer
    Handler.banner = "FilenQ test oracle ready."
    Handler.permit_foreign_addresses = False

    if args.masquerade_address:
        Handler.masquerade_address = args.masquerade_address

    if args.passive_ports:
        first, last = args.passive_ports.split("-")
        Handler.passive_ports = range(int(first), int(last) + 1)

    disabled = {name.strip().upper() for name in args.disable.split(",") if name.strip()}
    if disabled:
        Handler.proto_cmds = {name: spec for name, spec in Handler.proto_cmds.items() if name not in disabled}

    server = FTPServer((args.host, args.port), Handler)
    server.max_cons = 64
    server.max_cons_per_ip = 16

    print(f"READY {server.address[1]}", flush=True)

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.close_all()

    return 0


if __name__ == "__main__":
    sys.exit(main())
