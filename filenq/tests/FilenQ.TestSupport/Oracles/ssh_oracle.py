#!/usr/bin/env python3
# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
"""
A throwaway SSH server for the FilenQ integration tests: paramiko behind a small command line.

The OpenSSH server that the other tests start runs without privileges, so it cannot check a password and has no way to ask a question;
this server can. paramiko is an independent implementation of the protocol, so what a FilenQ client does against it is evidence about the
client and not about code written by the same author. This script is only ever started by the test fixture, listens on the loopback address
and writes nothing but the log file that it is told about. It is a test tool: it is never shipped and never runs against anything but loopback.

What the server is asked to be comes from two places:

  --config   a JSON file without secrets:
               user                 the only account                                              (default "tester")
               steps                the logins the client has to complete one after the other; the methods of one step are alternatives,
                                    for example [["publickey"], ["keyboard-interactive"]] is a key and then questions   (default [["password"]])
               keyboardInteractive  the rounds of questions: [{"name": "", "instruction": "", "prompts": [{"text": "Password: ", "echo": false}]}]
                                    (no round at all: the method succeeds without a question)
               authorizedKeys       public keys that "publickey" accepts, as lines of an authorized_keys file
               hostKey              "ecdsa" or "rsa"                                               (default "ecdsa")
               forward              true: a "direct-tcpip" channel to a loopback address is opened and its data is relayed, so that the server can be a jump host
                                    or the server of a tunnel; any other destination is refused                (default false)
               delayMs              how long the server waits before it answers an attempt to log in   (default 0)
               startupDelayMs       how long the server waits after a client connects before it speaks (default 0)
  the environment variable named by --secrets-env (default FILENQ_SSH_SECRETS), a JSON object that never reaches the command line or the log:
               password             the password
               answers              the expected answers, one list per round of keyboardInteractive

On stdout the script prints one line "READY <port> <fingerprint> <host key type>" when it accepts connections, then stays silent.
The fingerprint is the SHA256 form of OpenSSH ("SHA256:" and unpadded base64).

The log (--log) has one JSON object per line, written and flushed at once. It never holds a password or an answer, only whether it was right and how long it was:
  {"event": "connect"}                                                 a client connected
  {"event": "auth", "method": ..., "user": ..., "accepted": ...}       an attempt to log in ("none", "password", "publickey", "keyboard-interactive");
                                                                       "length" for a password; "keyType" and "fingerprint" for a key
  {"event": "query", "round": n, "prompts": k}                         a round of questions that was sent
  {"event": "answer", "round": n, "count": k, "accepted": ...}         the answers to it
  {"event": "exec", "command": ...}                                    a command that the client ran; the reply is "ran:<command>"
  {"event": "forward", "host": ..., "port": ..., "accepted": ...}      a request to open a connection to a host and port on behalf of the client
  {"event": "disconnect"}                                              the connection ended

Limits that are known and do not matter for the tests: paramiko checks the signature of a key after it has asked this script whether it accepts the key, so a forged signature
would count as a step of a login in several steps; and a password change is always refused.
"""

import argparse
import base64
import hashlib
import hmac
import json
import logging
import os
import socket
import sys
import threading
import time

import paramiko

LOCK = threading.Lock()


class Log:
    def __init__(self, path):
        self.path = path

    def write(self, event, **fields):
        if not self.path:
            return

        line = json.dumps({"event": event, **fields}, ensure_ascii=True, separators=(",", ":"))

        with LOCK, open(self.path, "a", encoding="utf-8") as handle:
            handle.write(line + "\n")
            handle.flush()


def fingerprint(blob):
    return "SHA256:" + base64.b64encode(hashlib.sha256(blob).digest()).decode("ascii").rstrip("=")


def same(left, right):
    return hmac.compare_digest(left, right)


class Server(paramiko.ServerInterface):
    def __init__(self, config, secrets, authorized, log):
        self.config = config
        self.secrets = secrets
        self.authorized = authorized
        self.log = log
        self.steps = [list(step) for step in config.get("steps", [["password"]])]
        self.step = 0
        self.pending = False
        self.round = 0
        self.forwards = {}

    # --- the state of a login in several steps ---

    def allowed(self):
        return self.steps[self.step] if self.step < len(self.steps) else []

    def get_allowed_auths(self, username):
        # paramiko asks for the methods to name after a refusal and after a step that was not the last one. Only now is it certain that the step was taken.
        if self.pending:
            self.pending = False
            self.step += 1

        return ",".join(self.allowed())

    def delay(self):
        wait = self.config.get("delayMs", 0)

        if wait > 0:
            time.sleep(wait / 1000.0)

    def take(self):
        # The result for a method that was accepted: the end of the login, or one step of it.
        self.pending = True

        return paramiko.AUTH_SUCCESSFUL if self.step + 1 >= len(self.steps) else paramiko.AUTH_PARTIALLY_SUCCESSFUL

    def offered(self, method, username):
        return method in self.allowed() and username == self.config.get("user", "tester")

    # --- channels ---

    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_direct_tcpip_request(self, chanid, origin, destination):
        host, port = destination
        allowed = bool(self.config.get("forward", False)) and host in ("127.0.0.1", "::1", "localhost")
        self.log.write("forward", host=host, port=port, accepted=allowed)

        if not allowed:
            return paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

        self.forwards[chanid] = (host, port)

        return paramiko.OPEN_SUCCEEDED

    def check_channel_exec_request(self, channel, command):
        text = command.decode("utf-8", "replace") if isinstance(command, bytes) else str(command)
        self.log.write("exec", command=text)

        def run():
            # The reply to the request is sent when this method returns; closing the channel before it would look like a refusal.
            time.sleep(0.1)
            channel.sendall(("ran:" + text + "\n").encode("utf-8"))
            channel.send_exit_status(0)
            channel.close()

        threading.Thread(target=run, daemon=True).start()

        return True

    # --- methods ---

    def check_auth_none(self, username):
        self.pending = False
        self.log.write("auth", method="none", user=username, accepted=False)

        return paramiko.AUTH_FAILED

    def check_auth_password(self, username, password):
        self.pending = False
        self.delay()

        received = password if isinstance(password, bytes) else password.encode("utf-8")
        expected = self.secrets.get("password", "").encode("utf-8")
        accepted = self.offered("password", username) and same(received, expected)
        self.log.write("auth", method="password", user=username, accepted=accepted, length=len(received))

        return self.take() if accepted else paramiko.AUTH_FAILED

    def check_auth_publickey(self, username, key):
        self.pending = False
        blob = key.asbytes()
        accepted = self.offered("publickey", username) and any(same(blob, candidate) for candidate in self.authorized)
        self.log.write("auth", method="publickey", user=username, accepted=accepted, keyType=key.get_name(), fingerprint=fingerprint(blob))

        return self.take() if accepted else paramiko.AUTH_FAILED

    def check_auth_interactive(self, username, submethods):
        self.pending = False
        self.delay()

        if not self.offered("keyboard-interactive", username):
            self.log.write("auth", method="keyboard-interactive", user=username, accepted=False)

            return paramiko.AUTH_FAILED

        self.round = 0

        return self.next_round(username)

    def next_round(self, username):
        rounds = self.config.get("keyboardInteractive", [])

        if self.round >= len(rounds):
            self.log.write("auth", method="keyboard-interactive", user=username, accepted=True)

            return self.take()

        current = rounds[self.round]
        prompts = [(prompt["text"], bool(prompt.get("echo", False))) for prompt in current.get("prompts", [])]
        self.log.write("query", round=self.round, prompts=len(prompts))

        return paramiko.InteractiveQuery(current.get("name", ""), current.get("instruction", ""), *prompts)

    def check_auth_interactive_response(self, responses):
        self.pending = False
        self.delay()

        expected = self.secrets.get("answers", [])[self.round]
        accepted = len(responses) == len(expected) and all(same(given.encode("utf-8"), wanted.encode("utf-8")) for given, wanted in zip(responses, expected))
        self.log.write("answer", round=self.round, count=len(responses), accepted=accepted)

        if not accepted:
            self.log.write("auth", method="keyboard-interactive", user=self.config.get("user", "tester"), accepted=False)

            return paramiko.AUTH_FAILED

        self.round += 1

        return self.next_round(self.config.get("user", "tester"))


def make_host_key(kind):
    if kind == "rsa":
        return paramiko.RSAKey.generate(2048)

    return paramiko.ECDSAKey.generate(bits=256)


def authorized_blobs(lines):
    blobs = []

    for line in lines:
        parts = line.split()

        if len(parts) >= 2:
            blobs.append(base64.b64decode(parts[1]))

    return blobs


def relay(channel, host, port):
    # The data of a forwarded channel goes to the destination and back until either side ends.
    try:
        upstream = socket.create_connection((host, port), timeout=10)
    except OSError:
        channel.close()

        return

    upstream.settimeout(None)

    def copy(read, write, finish):
        try:
            while True:
                data = read(32768)

                if not data:
                    break

                write(data)
        except (OSError, EOFError, paramiko.SSHException):
            pass
        finally:
            finish()

    def end_upstream():
        try:
            upstream.shutdown(socket.SHUT_WR)
        except OSError:
            pass

    def end_channel():
        try:
            channel.shutdown_write()
        except (OSError, EOFError, paramiko.SSHException):
            pass

    workers = [
        threading.Thread(target=copy, args=(channel.recv, upstream.sendall, end_upstream), daemon=True),
        threading.Thread(target=copy, args=(upstream.recv, channel.sendall, end_channel), daemon=True),
    ]

    for worker in workers:
        worker.start()

    for worker in workers:
        worker.join()

    upstream.close()
    channel.close()


def serve_client(connection, key, config, secrets, authorized, log):
    log.write("connect")
    transport = None

    try:
        wait = config.get("startupDelayMs", 0)

        if wait > 0:
            time.sleep(wait / 1000.0)

        transport = paramiko.Transport(connection)
        transport.add_server_key(key)
        server = Server(config, secrets, authorized, log)
        transport.start_server(server=server)

        while transport.is_active():
            # Only the channels that were opened to a destination need this thread; a session answers through the callbacks of the server.
            channel = transport.accept(0.05)

            if channel is not None and channel.chanid in server.forwards:
                host, port = server.forwards.pop(channel.chanid)
                threading.Thread(target=relay, args=(channel, host, port), daemon=True).start()
    except (paramiko.SSHException, EOFError, OSError):
        pass
    finally:
        if transport is not None:
            transport.close()

        try:
            connection.close()
        except OSError:
            pass

        log.write("disconnect")


def watch_parent():
    parent = os.getppid()

    while True:
        time.sleep(1)

        if os.getppid() != parent:
            os._exit(0)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", required=True)
    parser.add_argument("--secrets-env", default="FILENQ_SSH_SECRETS")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=0)
    parser.add_argument("--log")
    parser.add_argument("--debug", action="store_true", help="paramiko writes its own log to standard error")
    args = parser.parse_args()

    if args.debug:
        logging.basicConfig(stream=sys.stderr, level=logging.DEBUG)

    with open(args.config, encoding="utf-8") as handle:
        config = json.load(handle)

    secrets = json.loads(os.environ.get(args.secrets_env, "{}"))
    authorized = authorized_blobs(config.get("authorizedKeys", []))
    log = Log(args.log)
    key = make_host_key(config.get("hostKey", "ecdsa"))

    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind((args.host, args.port))
    listener.listen(32)

    threading.Thread(target=watch_parent, daemon=True).start()

    print("READY", listener.getsockname()[1], fingerprint(key.asbytes()), key.get_name(), flush=True)

    while True:
        connection, _ = listener.accept()
        threading.Thread(target=serve_client, args=(connection, key, config, secrets, authorized, log), daemon=True).start()


if __name__ == "__main__":
    sys.exit(main())
