"""Loopback HTTP fixture for the production client/server launch protocol."""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import binascii
import json
import struct
import threading
import zlib
from urllib.parse import urlsplit


# These ids are referenced by the attached world package used for this replay.
TEST_WORLD_ID = 1
TEST_UNIVERSE_ID = 1
MESH_ASSET_IDS = {
    "299282878968102912",
    "300326146350776320",
    "300358683068465152",
}
TEXTURE_ASSET_IDS = {
    "1",
    "276518958436188160",
    "296455863210606592",
    "300056214371303424",
    "300056356608540672",
    "338444747976736768",
}


def _png_chunk(chunk_type, data):
    chunk = chunk_type + data
    return struct.pack(">I", len(data)) + chunk + struct.pack(">I", binascii.crc32(chunk))


def _make_test_png():
    header = struct.pack(">IIBBBBB", 1, 1, 8, 6, 0, 0, 0)
    pixels = zlib.compress(b"\x00\xff\xff\xff\xff")
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", header)
        + _png_chunk(b"IDAT", pixels)
        + _png_chunk(b"IEND", b"")
    )


def _make_test_glb():
    positions = struct.pack("<9f", -0.5, 0, 0, 0.5, 0, 0, 0, 1, 0)
    indices = struct.pack("<3H", 0, 1, 2)
    binary = positions + indices + b"\x00\x00"
    document = {
        "asset": {"version": "2.0"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0}],
        "meshes": [{"primitives": [{"attributes": {"POSITION": 0}, "indices": 1}]}],
        "buffers": [{"byteLength": 42}],
        "bufferViews": [
            {"buffer": 0, "byteOffset": 0, "byteLength": 36},
            {"buffer": 0, "byteOffset": 36, "byteLength": 6},
        ],
        "accessors": [
            {
                "bufferView": 0,
                "componentType": 5126,
                "count": 3,
                "type": "VEC3",
                "min": [-0.5, 0, 0],
                "max": [0.5, 1, 0],
            },
            {"bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR"},
        ],
    }
    json_chunk = json.dumps(document, separators=(",", ":")).encode()
    json_chunk += b" " * (-len(json_chunk) % 4)
    binary_chunk = binary + b"\x00" * (-len(binary) % 4)
    total_length = 12 + 8 + len(json_chunk) + 8 + len(binary_chunk)
    return (
        b"glTF"
        + struct.pack("<II", 2, total_length)
        + struct.pack("<I", len(json_chunk))
        + b"JSON"
        + json_chunk
        + struct.pack("<I", len(binary_chunk))
        + b"BIN\x00"
        + binary_chunk
    )


TEST_PNG = _make_test_png()
TEST_GLB = _make_test_glb()


class ProductionApiFixture:
    def __init__(self, game_port, world, public_port=None):
        self.requests = []
        self.unhandled_requests = []
        self.asset_requests = []
        self.asset_auth_rejections = []
        self.crash_reports = []
        self.host_auth_ready = False
        fixture = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_GET(self):
                self.respond("GET")

            def do_POST(self):
                body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
                self.respond("POST", body)

            def do_DELETE(self):
                body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
                self.respond("DELETE", body)

            def respond(self, method, request_body=b""):
                path = urlsplit(self.path).path
                request = f"{method} {path}"
                fixture.requests.append(request)
                content_type = "application/json"
                status_code = 200
                if method == "GET" and path == "/api/v3/world/server/tree":
                    body = world.read_bytes()
                    content_type = "application/octet-stream"
                elif method == "POST" and path == "/api/v3/world/server/awaken":
                    body = dict(
                        success=True,
                        worldId=TEST_WORLD_ID,
                        serverId="join-test-server",
                        port=int(game_port),
                        maxPlayers=20,
                    )
                elif (
                    method == "POST"
                    and path == "/api/v3/world/client/server/authorize-connection"
                ):
                    body = dict(
                        status="STARTED",
                        worldName="Join Test",
                        ip="127.0.0.1",
                        port=int(public_port or game_port),
                        worldId=TEST_WORLD_ID,
                        universeId=TEST_UNIVERSE_ID,
                        serverId="join-test-server",
                        integrityAuthToken="test-integrity-authorization",
                    )
                elif method == "GET" and path == "/api/v3/world/client/server/status":
                    body = dict(status="STARTED")
                elif method == "GET" and path == "/api/v3/world/server/user":
                    body = dict(
                        id="12345",
                        username="ProductionJoinTest",
                        canChat=True,
                        canQuickChat=True,
                        canVoiceChat=False,
                        isCreator=True,
                        isStaff=False,
                        isUniverseTester=True,
                        isUniverseAdmin=False,
                    )
                elif method == "GET" and path == f"/api/v3/world/{TEST_WORLD_ID}":
                    body = dict(
                        success=True,
                        world=dict(
                            id=str(TEST_WORLD_ID),
                            name="Join Test",
                            description="Local production-flow fixture",
                            maxPlayers=20,
                            universeId=str(TEST_UNIVERSE_ID),
                        ),
                        universe=dict(
                            id=str(TEST_UNIVERSE_ID),
                            name="Join Test",
                            creatorType="USER",
                            creatorId="12345",
                            creatorUser=dict(username="Join Test"),
                        ),
                    )
                elif (
                    method == "GET"
                    and path.startswith("/api/v3/profile/")
                    and path.endswith("/id")
                ):
                    user_id = path.removeprefix("/api/v3/profile/").removesuffix("/id")
                    body = dict(
                        success=True,
                        user=dict(
                            id=user_id,
                            username="ProductionJoinTest",
                            description="Local production-flow fixture",
                            status="MEMBER",
                            createdAt="2020-01-01T00:00:00Z",
                            lastSeenAt="2027-01-01T00:00:00Z",
                            statistics={"visits": 0, "profileViews": 0, "forumPosts": 0},
                        ),
                    )
                elif (
                    method == "GET"
                    and path.startswith("/api/v3/character/")
                    and path.endswith("/appearance")
                ):
                    body = dict(
                        success=True,
                        appearance=dict(
                            headColor="#f3c9a5",
                            torsoColor="#4b77a8",
                            leftArmColor="#f3c9a5",
                            rightArmColor="#f3c9a5",
                            leftLegColor="#36445b",
                            rightLegColor="#36445b",
                            accessories=[],
                        ),
                    )
                elif method == "GET" and path.startswith(
                    ("/api/v3/world/server/asset/", "/api/v3/world/client/asset/")
                ):
                    asset_id = path.rsplit("/", 1)[-1]
                    asset_route = path.split("/asset/", 1)[0]
                    authorization = self.headers.get("Authorization", "")
                    expected_token = (
                        "test-host-token"
                        if asset_route == "/api/v3/world/server"
                        else "test-join-token"
                    )
                    if authorization != f"Bearer {expected_token}":
                        fixture.asset_auth_rejections.append(
                            (request, authorization, fixture.host_auth_ready)
                        )
                        status_code = 401
                        body = dict(message="Unauthorized")
                    else:
                        if asset_id in MESH_ASSET_IDS:
                            body = TEST_GLB
                            content_type = "model/gltf-binary"
                            asset_type = "mesh"
                        elif asset_id in TEXTURE_ASSET_IDS:
                            body = TEST_PNG
                            content_type = "image/png"
                            asset_type = "texture"
                        else:
                            fixture.unhandled_requests.append(request)
                            status_code = 404
                            body = dict(message=f"No test asset registered for {asset_id}")
                        if status_code == 200:
                            fixture.asset_requests.append((asset_route, asset_id, asset_type))
                elif method == "POST" and path in (
                    "/api/v3/world/server/heartbeat",
                    "/api/v3/world/server/logs/ingest",
                ):
                    body = dict(success=True, remove=[], shouldShutdown=False)
                elif method == "DELETE" and path == "/api/v3/world/server/disconnect":
                    body = dict(success=True)
                elif method == "POST" and path == "/api/v3/diagnostics/crash-report":
                    fixture.crash_reports.append(request_body)
                    body = dict(success=True, reportId="join-test-report")
                else:
                    fixture.unhandled_requests.append(request)
                    status_code = 404
                    body = dict(message=f"Unhandled fixture request: {request}")
                if not isinstance(body, bytes):
                    body = json.dumps(body).encode()
                self.send_response(status_code)
                self.send_header("Content-Type", content_type)
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

        # Debug builds use this documented development API address. Fail if an
        # existing development backend owns it; never replace that process.
        self.server = ThreadingHTTPServer(("127.0.0.1", 3001), Handler)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def mark_host_auth_ready(self):
        self.host_auth_ready = True

    def close(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=2)
