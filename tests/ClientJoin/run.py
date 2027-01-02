"""Run a local ENet server/client and require the complete player-ready handshake.

Build the Debug solution first, then run: python3 tests/ClientJoin/run.py /path/to/godot
Requires a Godot 4.7 .NET engine. No platform credentials or backend are needed.
"""

import argparse
import os
from pathlib import Path
import shutil
import socket
import subprocess
import tempfile
import time
import threading
import random
from api_fixture import ProductionApiFixture


class LossProxy:
    """Interrupt client-to-server UDP once, while ENet and application ACKs are active."""

    def __init__(self, server_port, duration, max_datagram=0):
        self.socket = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.socket.bind(("127.0.0.1", 0))
        self.socket.settimeout(0.1)
        self.port = str(self.socket.getsockname()[1])
        self.server = ("127.0.0.1", int(server_port))
        self.duration = duration
        self.max_datagram = max_datagram
        self.oversized_drops = 0
        self.largest_datagram = 0
        self.client = None
        self.upstream_packets = 0
        self.drop_started = None
        self.stopped = threading.Event()
        self.thread = threading.Thread(target=self.run, daemon=True)
        self.thread.start()

    def run(self):
        while not self.stopped.is_set():
            try:
                data, origin = self.socket.recvfrom(65535)
            except socket.timeout:
                continue
            self.largest_datagram = max(self.largest_datagram, len(data))
            if self.max_datagram and len(data) > self.max_datagram:
                self.oversized_drops += 1
                continue
            if origin == self.server:
                if self.client:
                    self.socket.sendto(data, self.client)
                continue
            self.client = origin
            self.upstream_packets += 1
            if self.upstream_packets >= 100 and self.drop_started is None:
                self.drop_started = time.monotonic()
            if self.drop_started is not None and time.monotonic() - self.drop_started < self.duration:
                continue
            self.socket.sendto(data, self.server)

    def close(self):
        self.stopped.set()
        self.thread.join(timeout=1)
        self.socket.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("engine", nargs="?", default=shutil.which("godot"))
    parser.add_argument("world", nargs="?")
    parser.add_argument("--production-api", action="store_true")
    parser.add_argument("--parts", type=int, default=0)
    parser.add_argument("--large-value-bytes", type=int, default=0)
    parser.add_argument("--max-datagram", type=int, default=0)
    parser.add_argument("--loss-window", type=float, default=0,
                        help="Drop upstream UDP for this many seconds during snapshot transfer.")
    options = parser.parse_args()
    engine = options.engine
    if not engine:
        raise SystemExit("Pass the path to a Godot 4.7 .NET executable.")
    root = Path(__file__).resolve().parents[2]
    env = os.environ.copy()
    dotnet = shutil.which("dotnet")
    if dotnet:
        env.setdefault("DOTNET_ROOT", str(Path(dotnet).resolve().parent))
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as available:
        available.bind(("127.0.0.1", 0))
        port = str(available.getsockname()[1])
    log_dir = Path(tempfile.mkdtemp(prefix="brickverse-join-smoke-"))
    assignment_file = log_dir / "server-assignment.env"
    user_data_dir = log_dir / "xdg-data"
    user_data_dir.mkdir()
    env["XDG_DATA_HOME"] = str(user_data_dir)
    processes = []
    proxy = LossProxy(port, options.loss_window, options.max_datagram) if options.loss_window > 0 or options.max_datagram > 0 else None
    world = Path(options.world).resolve() if options.world else None
    if options.parts or options.large_value_bytes:
        world = log_dir / "large-world.xml"
        world.write_text('<game><Item class="Environment"><Properties>'
                         '<string name="Name">Environment</string></Properties>'
                         + ''.join(f'<Item class="Part"><Properties><string name="Name">Block{i}</string>'
                                   '<bool name="Anchored">true</bool></Properties></Item>'
                                   for i in range(options.parts))
                         + ('<Item class="StringValue"><Properties><string name="Name">LargeValue</string>'
                            '<string name="Value">' + random.Random(42).randbytes(options.large_value_bytes).hex()
                            + '</string></Properties></Item>' if options.large_value_bytes else '')
                         + '</Item></game>')
    if options.production_api and world is None:
        world = root / "BrickVerse/samples/worlds/baseplate.bvxw"
    api = ProductionApiFixture(port, world, proxy.port if proxy else None) if options.production_api else None
    try:
        for role in ("server", "client"):
            log = open(log_dir / f"{role}.log", "w")
            args = [
                engine,
                "--headless",
                "--log-file",
                str(log_dir / f"{role}-engine.log"),
                "--path",
                str(root / "BrickVerse"),
                "--",
                "--network",
                role,
                "--port",
                proxy.port if proxy and role == "client" else port,
                "--id",
                "joinsmoke",
            ]
            if options.production_api:
                if role == "server":
                    args.extend(
                        [
                            "--warm-pool",
                            "--assignment-file",
                            str(assignment_file),
                        ]
                    )
                else:
                    args.extend(["--token", "test-join-token"])
            elif role == "server" and world:
                args.extend(["--world", str(world)])
            process = subprocess.Popen(
                args, stdout=log, stderr=subprocess.STDOUT, env=env
            )
            processes.append((process, log))
            if role == "server":
                server_log_path = log_dir / "server.log"
                deadline = time.monotonic() + 30
                if options.production_api:
                    ready_file = Path(str(assignment_file) + ".ready")
                    while not ready_file.exists():
                        if process.poll() is not None or time.monotonic() >= deadline:
                            raise RuntimeError("Warm server did not request an assignment.")
                        time.sleep(0.1)

                    assignment_file.write_text(
                        f"TOKEN=test-host-token\nPORT={port}\n"
                    )
                    while (
                        "Server authenticating..." not in server_log_path.read_text()
                    ):
                        if process.poll() is not None or time.monotonic() >= deadline:
                            raise RuntimeError("Warm server did not apply its host token.")
                        time.sleep(0.1)
                    api.mark_host_auth_ready()

                while "BrickVerse Server Started" not in server_log_path.read_text():
                    if process.poll() is not None or time.monotonic() >= deadline:
                        raise RuntimeError("Local server did not start.")
                    time.sleep(0.1)

        deadline = time.monotonic() + 45
        while time.monotonic() < deadline:
            client_log = (log_dir / "client.log").read_text()
            if "RPC arg count mismatch" in client_log:
                raise RuntimeError(
                    "Replication RPC arguments do not match the receiver."
                )
            if "Dispatch Client run" in client_log:
                if api:
                    requested_paths = {
                        request.split(" ", 1)[1] for request in api.requests
                    }
                    required = {
                        "/api/v3/world/server/awaken",
                        "/api/v3/world/server/tree",
                        "/api/v3/world/server/user",
                        "/api/v3/world/client/server/authorize-connection",
                        "/api/v3/world/client/server/status",
                    }
                    if not required.issubset(requested_paths):
                        raise RuntimeError(
                            "Production launch skipped API stages: "
                            f"{required - requested_paths}"
                        )
                    if api.unhandled_requests:
                        raise RuntimeError(
                            "Production fixture did not handle: "
                            f"{sorted(set(api.unhandled_requests))}"
                        )
                    invalid_asset_auth = [
                        rejection
                        for rejection in api.asset_auth_rejections
                        if rejection[2]
                        or "/world/client/asset/" in rejection[0]
                    ]
                    if invalid_asset_auth:
                        raise RuntimeError(
                            "Production asset requests used invalid authorization: "
                            f"{invalid_asset_auth}"
                        )
                    asset_routes = {route for route, _, _ in api.asset_requests}
                    asset_types = {asset_type for _, _, asset_type in api.asset_requests}
                    if not {"/api/v3/world/server", "/api/v3/world/client"}.issubset(
                        asset_routes
                    ):
                        raise RuntimeError(
                            "Production replay did not exercise both server and client assets."
                        )
                    if not {"mesh", "texture"}.issubset(asset_types):
                        raise RuntimeError(
                            "Production replay did not load typed mesh and texture assets."
                        )
                if proxy and options.loss_window > 0:
                    server_log = (log_dir / "server.log").read_text()
                    if proxy.drop_started is None or "[JoinReplication] Retrying" not in server_log:
                        raise RuntimeError("Join passed, but did not exercise snapshot retry recovery.")
                print(
                    "PASS: client authenticated, replicated the world, and completed player setup."
                )
                if api:
                    print(
                        "Production API fixture: "
                        f"{len(api.requests)} calls, "
                        f"{len(api.asset_requests)} typed asset responses."
                    )
                print(f"Logs: {log_dir}")
                return
            if any(process.poll() is not None for process, _ in processes):
                raise RuntimeError("A process exited before the client became ready.")
            time.sleep(0.1)
        raise RuntimeError(
            "Client did not complete the join handshake within 45 seconds."
        )
    finally:
        for process, log in reversed(processes):
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
            log.close()
        if api:
            api.close()
        if proxy:
            print(f"UDP proxy: largest={proxy.largest_datagram}, oversized drops={proxy.oversized_drops}")
            proxy.close()
        print(f"Join logs: {log_dir}")


if __name__ == "__main__":
    main()
