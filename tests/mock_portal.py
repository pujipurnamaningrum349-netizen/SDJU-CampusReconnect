import pathlib
import subprocess
import sys
import threading
import time
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit


def run():
    replies = deque([
        ("status", 0), ("status", 1), ("status", 0), ("status", 0),
        ("login", "ok"), ("status", 0), ("status", 1),
        ("status", 0), ("status", 0), ("login", "ok"), ("status", 1),
        ("status", 0), ("status", 1),
        ("status", "malformed"), ("status", 0), ("status", 0), ("login", 0),
        ("status", 0), ("status", 1), ("status", 0), ("status", 0),
        ("login", "503"), ("status", 0), ("status", 0), ("status", 0),
        ("status", 0), ("login", "ok"), ("status", 1),
        ("status", 0), ("status", 0), ("login", "503"),
        ("status", 0), ("status", 0), ("login", "ok"), ("status", 1),
    ])
    replies.extend([("status", "malformed")] * 8)
    replies.extend([("status", 1), ("status", "slow"), ("status", 1)])
    replies.append(("status", 0))  # pause during confirmation
    for latency in [10, 15, 20, 25, 30] * 2:
        for operation, result in [("status", 1), ("status", 0), ("status", 0),
                                  ("login", "ok"), ("status", 0), ("status", 1)]:
            replies.append((operation, result, latency))
    # Rejection classification and session metadata tests
    replies.extend([
        ("status", "session_meta"),
        ("status", 0), ("status", 0), ("login", "curfew"),
        ("status", 1),
        ("status", 0), ("status", 0), ("login", "busy"),
        ("status", 1),
        ("status", 0), ("status", 0), ("login", "bad_cred"),
        ("status", 1),
    ])
    errors = []
    timestamps = {}

    class Portal(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        server_version = "DrcomServer1.2"
        sys_version = ""

        def handle(self):
            try:
                super().handle()
            except ConnectionResetError:
                # The client closes its keep-alive pool when the test exits.
                pass

        def do_GET(self):
            target = urlsplit(self.path)
            fields = parse_qs(target.query, keep_blank_values=True)
            try:
                operation, result, *delay = replies.popleft()
                if delay:
                    time.sleep(delay[0] / 1000)
                assert target.path == ("/drcom/login" if operation == "login" else "/drcom/chkstatus")
                assert fields["callback"] == ["campusStatus"]
                if operation == "status" and result == 1 and "last_online" not in timestamps:
                    timestamps["last_online"] = time.monotonic()
                if operation == "status" and result == 1 and "first_login" in timestamps:
                    timestamps.setdefault("confirmed", time.monotonic())
                if operation == "login":
                    assert fields["DDDDD"] == ["demo+name@example"]
                    assert fields["upass"] == ["test&+=#%汉"]
                    assert fields["R3"] == ["2"]
                    assert fields["v4ip"] == ["127.0.0.1"]
                    if result == "ok":
                        timestamps.setdefault("first_login", time.monotonic())
                        if "outside_transition" in timestamps:
                            timestamps.setdefault("return_login", time.monotonic())
                        elif "temporary_failure" in timestamps:
                            timestamps.setdefault("retry_login", time.monotonic())
                    elif result == "503":
                        key = "outside_transition" if "temporary_failure" in timestamps else "temporary_failure"
                        timestamps[key] = time.monotonic()
            except (IndexError, KeyError, AssertionError):
                errors.append("Unexpected request or form fields")
                self.send_error(400)
                return
            if result == "503":
                self.send_error(503)
                return
            if result == "slow":
                time.sleep(2.5)
                self.close_connection = True
                return
            if result == "malformed":
                answer = b"invalid"
            elif result == "session_meta":
                answer = 'campusStatus({"result":1,"ss5":"172.29.223.123","actt":1718,"fsele":1,"fee":125000});'.encode("gbk")
            elif result == "curfew":
                answer = 'campusStatus({"result":0,"msg":1,"msga":"当前时间禁止上网"});'.encode("gbk")
            elif result == "busy":
                answer = 'campusStatus({"result":0,"ret_code":3});'.encode("gbk")
            elif result == "bad_cred":
                answer = 'campusStatus({"result":0,"msg":1,"msga":""});'.encode("gbk")
            else:
                answer = ('campusStatus({"result":"%s"});' % result).encode("ascii")
            self.send_response(200)
            self.send_header("Content-Length", str(len(answer)))
            self.end_headers()
            self.wfile.write(answer)

        def log_message(self, *_args):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Portal) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            test = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else pathlib.Path(__file__).with_name("SmokeTest.exe")
            subprocess.run([str(test), "http://127.0.0.1:%d/" % server.server_port],
                           timeout=35, check=True)
            assert not replies, "A planned request was never made"
            assert not errors, errors
            elapsed = timestamps["first_login"] - timestamps["last_online"]
            assert 0.54 <= elapsed < 0.90, "Unexpected login timing: %.2f s" % elapsed
            print("Mock portal received the first login after %.2f s." % elapsed)
            confirmed = timestamps["confirmed"] - timestamps["last_online"]
            assert confirmed < 1, "Slow online confirmation"
            print("Online confirmed after %.2f s." % confirmed)
            retry_delay = timestamps["retry_login"] - timestamps["temporary_failure"]
            assert retry_delay >= 5, "Login retried too early: %.2f s" % retry_delay
            print("Temporary failure retried after %.2f s, then confirmed online." % retry_delay)
            return_delay = timestamps["return_login"] - timestamps["outside_transition"]
            assert return_delay < 5, "Old retry backoff persisted outside campus."
            print("Leaving campus sent no portal requests. Returning resumed authentication.")
        finally:
            server.shutdown()
            thread.join()


if __name__ == "__main__":
    run()
