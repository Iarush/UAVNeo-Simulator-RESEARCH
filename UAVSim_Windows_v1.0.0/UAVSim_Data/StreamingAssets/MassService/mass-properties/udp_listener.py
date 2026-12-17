"""
udp_listener.py

Standalone UDP server for the drone mass-properties calculation service.

Listens for a "compute mass properties" request from Unity (STL path +
motor/battery/electronics node list), runs the geometry + composition math
(the masscompose package, then mass_composer.py for the Unity-specific
eigen/quaternion/armLength step), and sends back the computed system center
of mass and inertia tensor.

This is intentionally a SEPARATE process/port from the existing drone_core
sync channel (port 5065). It does not import or depend on drone_core_sim.py
or physics_sim.py at all -- it only needs to agree with Unity on the same
Header byte values and wire format.

WIRE FORMAT (must match the C# side exactly):

Request (Unity -> Python), header byte value 40:
    [header: uint8 = 40]
    [density: float32, little-endian]   -- material density, kg/m^3. Must be > 0.
    [pathByteCount: uint32, little-endian]
    [stlPathUtf8: pathByteCount bytes]
    [nodeCount: uint32, little-endian]
    repeat nodeCount times:
        [nodeType: uint8]  -- 0=motor, 1=battery, 2=flight_controller, 3=companion_computer
        [x: float32][y: float32][z: float32][massKg: float32]  (17 bytes each)

Response (Python -> Unity), header byte value 41:
    [header: uint8 = 41]
    [comX: float32][comY: float32][comZ: float32]
    [principalIxx: float32][principalIyy: float32][principalIzz: float32]
    [quatX: float32][quatY: float32][quatZ: float32][quatW: float32]
    [armLength: float32]   -- avg distance from COM to the motor nodes (type 0)
    Total: 1 + 3*4 + 3*4 + 4*4 + 1*4 = 45 bytes

    principalIxx/Iyy/Izz map directly to Rigidbody.inertiaTensor.
    The quaternion maps directly to Rigidbody.inertiaTensorRotation.
    This keeps ALL eigen-decomposition and rotation-matrix math on the
    Python side (already written and tested in mass_composer.py), so the
    C# side only needs to unpack floats and assign them -- no linear
    algebra required in Unity.

Error response, header byte value 255 (reserved for this service --
distinct from drone_core's own Header.error=0, since this is a separate
protocol channel):
    [header: uint8 = 255]
    [messageByteCount: uint32, little-endian]
    [messageUtf8: messageByteCount bytes]   -- never empty, at most 1024 bytes

BUNDLED COPY: this file was copied from the MassCompose repo
(src/mass-properties/udp_listener.py) into UAVSim, which launches it from a
bundled Python (see MassServiceLauncher.cs). Differences from that original:
  * binds 127.0.0.1 instead of 0.0.0.0 (Unity only uses loopback, and a
    wildcard bind is what normally triggers the Windows Firewall prompt)
  * optional --parent-pid: exit when that process (Unity) exits, so a crashed
    Unity cannot leave the service running. Only "no such process" counts as
    exited; if the parent cannot be watched for another reason the service
    warns and keeps running without the watch.
  * stricter request checks, each answered with a 255 error: node types
    outside 0-3, a node count that does not match the bytes that follow
    (truncated or trailing bytes), a path that is not a .stl file, a UNC or
    device path (\\\\server\\..., //server/..., \\\\?\\..., \\\\.\\...), a file over
    MAX_FILE_BYTES, and an STL with no triangles or more than MAX_TRIANGLES
    (checked from the file header before the slow mesh load, so an oversize
    mesh is refused in well under a second). The limits (2,000,000
    triangles, 100 MiB) keep the measured compute time x 3 under Unity's
    120 s background timeout at Build Drone; the measurements are next to
    the constants. ASCII STL is held to about 360,000 triangles by the byte
    cap, because it parses several times slower.
  * error messages are never empty, read as plain sentences for the common
    cases, and are capped at MAX_ERROR_MESSAGE_BYTES
  * a send or receive error (OSError) is logged and never stops the server
The wire format is unchanged.
"""

import argparse
import os
import socket
import struct
import sys
import threading
import time
import traceback

from masscompose import PointMass, load_mesh
from mass_composer import compute_unity_payload

HEADER_COMPUTE_MASS_PROPERTIES = 40
HEADER_MASS_PROPERTIES_RESULT = 41
HEADER_ERROR = 255

# Separate port from the existing drone_core sync channel (5065), to avoid
# any conflict with the existing student-facing protocol. Unity's C# side
# must send its request to this exact port. Loopback only: the client is
# always on this machine (CustomFrameLoader sends to 127.0.0.1).
LISTEN_IP = "127.0.0.1"
LISTEN_PORT = 5070

# Fail-fast limits, checked before the slow mesh load. Unity sends the
# request in the background when the student presses Build Drone and waits
# up to 120 s (the blocking fallback at flight-scene load, used only when no
# cached result exists, waits 30 s). Each limit keeps the measured time x 3,
# a margin for slower student PCs, under 120 s.
#
# Measured 2026-12-15 with the bundled Python 3.13 on the dev machine:
# handle_request on watertight spheres of radius 100 mm, 1000 kg/m^3, five
# nodes. The machine was also running Unity, so times varied between runs.
#   binary  250k: 2.6-2.7 s   1M:  9.4-9.7 s   2M: 17.6-22.5 s, 1.24 GB peak
#   binary    3M: 40-66 s, 1.8 GB working set / 2.1 GB committed
#   binary    4M: 41-56 s, 2.4 GB working set / 2.7 GB committed
#   ASCII   250k: 9.3-12.5 s  500k: 28-69 s   1M: 111 s
# 2,000,000 triangles: worst 2M run 22.5 s x 3 = 68 s, peak memory 1.24 GB.
# 3M fails the margin (66 s x 3 = 198 s) and needs over 2 GB.
#
# MAX_FILE_BYTES fits a binary STL at MAX_TRIANGLES (84 + 50 * 2,000,000 =
# 100,000,084 bytes). ASCII STL takes about 290 bytes per triangle, so this
# cap also holds ASCII files to about 360,000 triangles. That is deliberate:
# ASCII parses about 5-10x slower per triangle, and 500k ASCII (28-69 s)
# already fails the x 3 margin. A student with a larger mesh should export
# binary STL.
MAX_TRIANGLES = 2_000_000
MAX_FILE_BYTES = 100 * 1024 * 1024

# Suggested in size and triangle errors. Binary STL is 50 bytes per triangle
# against about 290 for ASCII, and parses several times faster.
BINARY_STL_NOTE = "binary STL, which is about 5x smaller than ASCII and loads faster"

# Error replies are capped so a long message (a long path echoed back, say)
# can never exceed the UDP datagram limit and make sendto fail.
MAX_ERROR_MESSAGE_BYTES = 1024

NODE_TYPE_LABELS = {0: "motor", 1: "battery", 2: "flight_controller", 3: "companion_computer"}
NODE_BYTES = 17


def _log(line: str) -> None:
    """print() that cannot raise: stdout redirected by Unity may not be UTF-8,
    and a non-ASCII path in a log line must never take the server down."""
    try:
        print(line, flush=True)
    except Exception:
        try:
            print(line.encode("ascii", "backslashreplace").decode("ascii"), flush=True)
        except Exception:
            pass


class RequestError(ValueError):
    """A request this service refuses. Its message is sent to Unity as is."""


def _read(data: bytes, offset: int, fmt: str, what: str) -> tuple:
    size = struct.calcsize(fmt)
    if offset + size > len(data):
        raise RequestError(
            f"Malformed request: truncated while reading the {what} "
            f"(needs {size} bytes at byte {offset + 1}, packet has {len(data) + 1})"
        )
    return struct.unpack_from(fmt, data, offset)


def _parse_request(data: bytes) -> tuple:
    """
    Parses a mass-properties request payload (excluding the header byte,
    which the caller has already read/checked).

    Returns: (density: float, stl_path: str, nodes: list[PointMass])
    Raises: RequestError if the payload is malformed: truncated, trailing
            bytes after the last node, a path that is not UTF-8, a node type
            outside 0-3, or a node mass or position PointMass refuses
            (negative or non-finite mass, non-finite position).
    """
    offset = 0

    [density] = _read(data, offset, "<f", "density")
    offset += 4

    [path_byte_count] = _read(data, offset, "<I", "STL path length")
    offset += 4

    if path_byte_count > len(data) - offset:
        raise RequestError(
            f"Malformed request: STL path length says {path_byte_count} bytes, "
            f"but only {len(data) - offset} bytes follow"
        )
    try:
        stl_path = data[offset:offset + path_byte_count].decode("utf-8")
    except UnicodeDecodeError:
        raise RequestError("Malformed request: the STL path is not valid UTF-8") from None
    offset += path_byte_count

    [node_count] = _read(data, offset, "<I", "node count")
    offset += 4

    # Unity writes exactly header + fields + node_count * 17 bytes, no padding
    # (CustomFrameLoader.BuildRequest returns MemoryStream.ToArray()), so any
    # mismatch means the two sides disagree about the format.
    remaining = len(data) - offset
    if node_count * NODE_BYTES != remaining:
        raise RequestError(
            f"Malformed request: node count says {node_count} nodes "
            f"({node_count * NODE_BYTES} bytes), but {remaining} bytes follow"
        )

    nodes = []
    for i in range(node_count):
        node_type, x, y, z, mass = struct.unpack_from("<Bffff", data, offset)
        offset += NODE_BYTES
        label = NODE_TYPE_LABELS.get(node_type)
        if label is None:
            raise RequestError(
                f"Node {i + 1} has unknown type {node_type}; expected 0 (motor), "
                "1 (battery), 2 (flight controller) or 3 (companion computer)"
            )
        try:
            nodes.append(PointMass(position=[x, y, z], mass=mass, name=f"{label}_{i}"))
        except ValueError as e:
            raise RequestError(f"Node {i + 1} ({label}): {e}") from None

    return density, stl_path, nodes


def _check_stl_path(stl_path: str) -> None:
    """Refuses anything but a local, existing .stl file, before it is opened."""
    if not stl_path.strip():
        raise RequestError("No STL path was given")
    if stl_path.startswith(("\\\\", "//")):
        # UNC (\\server\share) and device (\\?\, \\.\) paths. Opening a UNC
        # path makes Windows try to authenticate to that server.
        raise RequestError(
            f"STL path '{stl_path}' is a network or device path; copy the "
            "file to a local drive and choose it there"
        )
    if os.path.splitext(stl_path)[1].lower() != ".stl":
        raise RequestError(f"'{stl_path}' is not a .stl file")
    if not os.path.exists(stl_path):
        raise RequestError(f"STL file not found: '{stl_path}'")
    if not os.path.isfile(stl_path):
        raise RequestError(f"STL path is not a file: '{stl_path}'")


def _count_ascii_facets(f, chunk_bytes: int = 1 << 20) -> int:
    """Counts 'endfacet' keywords (case-insensitive) in an open binary file."""
    keyword = b"endfacet"
    count = 0
    tail = b""
    while True:
        chunk = f.read(chunk_bytes)
        if not chunk:
            return count
        block = tail + chunk.lower()
        count += block.count(keyword)
        # Keep the last len-1 bytes so a keyword split across chunks is
        # counted once: a whole keyword cannot fit in them, so none is
        # counted twice.
        tail = block[-(len(keyword) - 1):]


def _count_stl_triangles(stl_path: str) -> tuple:
    """
    (triangle count, is_ascii) of an STL without loading the mesh.

    Binary STL: an 80-byte header, a uint32 triangle count, then 50 bytes per
    triangle, so a file of exactly 84 + 50*n bytes is binary with n
    triangles. Anything else is read as ASCII and its facets are counted.
    """
    size = os.path.getsize(stl_path)
    if size > MAX_FILE_BYTES:
        raise RequestError(
            f"STL file is {size / 2**20:.1f} MB; the limit is "
            f"{MAX_FILE_BYTES / 2**20:.0f} MB. Export it as {BINARY_STL_NOTE}, "
            "or at a coarser resolution."
        )
    with open(stl_path, "rb") as f:
        head = f.read(84)
        if len(head) == 84:
            [n] = struct.unpack_from("<I", head, 80)
            if size == 84 + 50 * n:
                return n, False
        f.seek(0)
        return _count_ascii_facets(f), True


def _check_triangle_count(stl_path: str) -> None:
    n, is_ascii = _count_stl_triangles(stl_path)
    if n == 0:
        message = (
            f"STL file '{stl_path}' contains no triangles (empty or not a valid STL)"
        )
        if is_ascii:
            message += f". Try exporting it again as {BINARY_STL_NOTE}."
        raise RequestError(message)
    if n > MAX_TRIANGLES:
        advice = (
            f"Export it as {BINARY_STL_NOTE}, at a coarser resolution"
            if is_ascii else "Export at a coarser resolution"
        )
        raise RequestError(
            f"STL has {n:,} triangles; the limit is {MAX_TRIANGLES:,}. "
            f"{advice}, or decimate it."
        )


def _build_result_payload(payload: dict) -> bytes:
    """
    Packs a compute_unity_payload() result dict into the 45-byte response
    payload: header, COM (3), principal moments (3), quaternion (4), armLength (1).
    """
    com = payload["com"]
    pm = payload["principal_moments"]
    qx, qy, qz, qw = payload["quaternion"]
    arm_length = payload["arm_length"]
    return struct.pack(
        "<Bfffffffffff",
        HEADER_MASS_PROPERTIES_RESULT,
        com[0], com[1], com[2],
        pm[0], pm[1], pm[2],
        qx, qy, qz, qw,
        arm_length,
    )


def _limit_message(message: str) -> bytes:
    """UTF-8 bytes of message, never empty, at most MAX_ERROR_MESSAGE_BYTES."""
    data = (message or "Unknown error in the mass service").encode("utf-8")
    if len(data) <= MAX_ERROR_MESSAGE_BYTES:
        return data
    ellipsis = b"..."
    # errors="ignore" drops a multi-byte character the cut split in two.
    kept = data[:MAX_ERROR_MESSAGE_BYTES - len(ellipsis)].decode("utf-8", "ignore")
    return kept.encode("utf-8") + ellipsis


def _build_error_payload(message: str) -> bytes:
    message_bytes = _limit_message(message)
    return struct.pack("<BI", HEADER_ERROR, len(message_bytes)) + message_bytes


def _describe_error(e: BaseException) -> str:
    """A readable, never-empty message for an exception."""
    text = str(e).strip()
    if isinstance(e, RequestError) and text:
        return text
    if isinstance(e, FileNotFoundError):
        return f"STL file not found: '{e.filename}'" if e.filename else "STL file not found"
    if isinstance(e, PermissionError):
        return f"No permission to read the STL file: '{e.filename}'" if e.filename else \
            "No permission to read the STL file"
    if isinstance(e, struct.error):
        return f"Malformed request: {text}" if text else "Malformed request"
    if isinstance(e, ValueError) and text:
        # masscompose's own checks (not watertight, non-positive volume,
        # density not finite, ...) are already written as sentences.
        return text
    return f"{type(e).__name__}: {text}" if text else type(e).__name__


def handle_request(data: bytes) -> bytes:
    """
    Handles one raw incoming UDP payload (including its header byte) and
    returns the raw bytes to send back. Pure function, no socket I/O --
    kept separate from run_server() so it can be unit tested directly.
    """
    if len(data) < 1:
        return _build_error_payload("Empty packet received")

    header = data[0]
    if header != HEADER_COMPUTE_MASS_PROPERTIES:
        return _build_error_payload(f"Unexpected header byte: {header}")

    try:
        density, stl_path, nodes = _parse_request(data[1:])
        if not density > 0:  # also catches NaN; load_mesh rejects inf
            raise RequestError(f"density must be > 0 kg/m^3, got {density}")
        _check_stl_path(stl_path)
        _check_triangle_count(stl_path)
        # mesh_units is pinned to "mm" because the wire format has no units
        # field: Unity sends a path and a density, and the STL is written by
        # the student's CAD export in millimetres. Declaring it here rather
        # than assuming it inside the loader is the whole point of the
        # masscompose API -- if the protocol ever grows a units field, this
        # is the single line that reads it.
        frame = load_mesh(stl_path, mesh_units="mm", density=density)
        payload = compute_unity_payload(frame, nodes)
        return _build_result_payload(payload)
    except Exception as e:
        # Catch-all is intentional here: malformed requests, missing files,
        # non-watertight meshes, etc. should all reach the client as a
        # readable error message rather than silently crashing this
        # long-running server process.
        if not isinstance(e, RequestError):
            traceback.print_exc()
        message = _describe_error(e)
        _log(f">> Request refused: {message}")
        return _build_error_payload(message)


def _suppress_udp_conn_reset(sock: socket.socket) -> None:
    """
    Windows only: stop stale ICMP port-unreachable notifications from killing
    the server.

    When a datagram we sent provokes an ICMP port-unreachable -- the client
    closed its socket after getting its reply, i.e. Unity exited -- Winsock
    reports it as WSAECONNRESET/10054 on the NEXT recv/recvfrom on this socket.
    It refers to a client that is already gone and means nothing for UDP
    correctness, but left alone it terminates run_server(). SIO_UDP_CONNRESET
    turns that behaviour off at the source.

    Best-effort only. This is an optimisation that keeps the error from being
    raised in the first place; the ConnectionResetError handler in run_server()
    is what actually guarantees survival. Never let this stop the server from
    starting.

    No-op on Linux and macOS.
    """
    if sys.platform != "win32":
        return

    # This CANNOT go through sock.ioctl(). CPython's socket.ioctl only accepts
    # SIO_RCVALL, SIO_KEEPALIVE_VALS and SIO_LOOPBACK_FAST_PATH and raises
    # ValueError("invalid ioctl command") for anything else -- and the socket
    # module never defines SIO_UDP_CONNRESET on any platform, so a
    # hasattr(socket, "SIO_UDP_CONNRESET") guard is a permanent no-op. Call
    # Winsock's WSAIoctl directly instead, with the literal control code:
    #   SIO_UDP_CONNRESET = _WSAIOW(IOC_VENDOR, 12)
    #                     = IOC_IN | IOC_VENDOR | 12
    #                     = 0x80000000 | 0x18000000 | 12 = 0x9800000C
    SIO_UDP_CONNRESET = 0x9800000C

    try:
        import ctypes
        import ctypes.wintypes as wintypes

        # SOCKET is UINT_PTR: 64-bit under 64-bit Python, 32-bit under 32-bit.
        socket_t = (ctypes.c_uint64 if ctypes.sizeof(ctypes.c_void_p) == 8
                    else ctypes.c_uint32)

        ws2_32 = ctypes.windll.ws2_32
        WSAIoctl = ws2_32.WSAIoctl
        WSAIoctl.argtypes = [
            socket_t, wintypes.DWORD,
            ctypes.c_void_p, wintypes.DWORD,      # in buffer
            ctypes.c_void_p, wintypes.DWORD,      # out buffer (unused)
            ctypes.POINTER(wintypes.DWORD),       # bytes returned
            ctypes.c_void_p, ctypes.c_void_p,     # overlapped, completion
        ]
        WSAIoctl.restype = ctypes.c_int

        disable = wintypes.DWORD(0)   # FALSE -- stop reporting the resets
        returned = wintypes.DWORD(0)
        rc = WSAIoctl(
            sock.fileno(), SIO_UDP_CONNRESET,
            ctypes.byref(disable), ctypes.sizeof(disable),
            None, 0,
            ctypes.byref(returned), None, None,
        )
        if rc != 0:
            print(f">> WARNING: SIO_UDP_CONNRESET failed "
                  f"(WSAGetLastError={ws2_32.WSAGetLastError()}); relying on "
                  f"the ConnectionResetError handler instead")
    except Exception as e:
        # Catch-all is deliberate, same reasoning as handle_request(): a
        # missing ws2_32, a restricted ctypes build or an unexpected ValueError
        # must degrade to "keep the exception handler" -- never to a server
        # that refuses to start.
        print(f">> WARNING: could not disable SIO_UDP_CONNRESET ({e}); "
              f"relying on the ConnectionResetError handler instead")


def _wait_for_process_exit(pid: int) -> bool:
    """
    Blocks until process `pid` has exited. Returns True when it has exited
    (or never existed), False when it cannot be watched; the caller then
    keeps running without the watch rather than exiting on a guess.

    Windows: opens a SYNCHRONIZE handle and waits on it. Holding the handle
    pins the process object, so a recycled PID cannot be mistaken for the
    original parent. Only ERROR_INVALID_PARAMETER (87) from OpenProcess
    means "no such process"; any other failure (access denied, for
    instance) means the parent may well be alive. Do NOT use os.kill(pid, 0)
    here: on Windows signal 0 is CTRL_C_EVENT, not an existence check.

    Elsewhere: polls os.kill(pid, 0) every 2 s.
    """
    if sys.platform == "win32":
        import ctypes
        import ctypes.wintypes as wintypes

        SYNCHRONIZE = 0x00100000
        INFINITE = 0xFFFFFFFF
        WAIT_OBJECT_0 = 0x00000000
        ERROR_INVALID_PARAMETER = 87
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        kernel32.OpenProcess.restype = wintypes.HANDLE
        kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
        kernel32.WaitForSingleObject.restype = wintypes.DWORD

        handle = kernel32.OpenProcess(SYNCHRONIZE, False, pid)
        if not handle:
            error = ctypes.get_last_error()
            if error == ERROR_INVALID_PARAMETER:
                return True
            _log(f">> WARNING: cannot watch parent process {pid} "
                 f"(OpenProcess failed, GetLastError={error}); running without "
                 f"the parent watch")
            return False
        result = kernel32.WaitForSingleObject(handle, INFINITE)
        if result == WAIT_OBJECT_0:
            return True
        _log(f">> WARNING: waiting on parent process {pid} failed "
             f"(WaitForSingleObject={result:#x}, GetLastError={ctypes.get_last_error()}); "
             f"running without the parent watch")
        return False

    while True:
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            return True
        except PermissionError:
            pass  # exists, owned by someone else
        except OSError as e:
            _log(f">> WARNING: cannot watch parent process {pid} ({e}); "
                 f"running without the parent watch")
            return False
        time.sleep(2.0)


def _start_parent_watch(pid: int) -> None:
    """
    Exits this whole process once `pid` exits. Runs on a daemon thread
    because the main thread sits in a blocking recvfrom(). os._exit rather
    than sys.exit, which would only end the watcher thread.
    """
    def watch() -> None:
        if not _wait_for_process_exit(pid):
            return
        _log(f">> Parent process {pid} has exited; shutting down.")
        os._exit(0)

    threading.Thread(target=watch, name="parent-watch", daemon=True).start()


def run_server() -> None:
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    _suppress_udp_conn_reset(sock)
    sock.bind((LISTEN_IP, LISTEN_PORT))
    print(f">> Mass properties service listening on {LISTEN_IP}:{LISTEN_PORT}")

    while True:
        # Belt-and-braces alongside SIO_UDP_CONNRESET above: older Windows
        # builds, and sockets handed to us by some launchers, can still raise
        # here. Never fatal -- drop the stale notification and keep listening.
        try:
            data, addr = sock.recvfrom(65535)
        except ConnectionResetError:
            _log(">> (debug) ignored stale ConnectionResetError from a closed client")
            continue
        except OSError as e:
            # Any other receive error is logged, never fatal. The short sleep
            # stops a persistent error from spinning this loop at full CPU.
            _log(f">> WARNING: recvfrom failed ({e!r}); still listening")
            time.sleep(0.1)
            continue

        _log(f">> Received {len(data)} bytes from {addr}")
        response = handle_request(data)

        # Same story on the way out: the client may already be gone by the time
        # we reply (Unity stopped, scene reloaded), or the send may fail for
        # another reason. Losing one reply is fine; dying is not.
        try:
            sock.sendto(response, addr)
        except ConnectionResetError:
            _log(f">> (debug) client {addr} went away before the reply was sent")
            continue
        except OSError as e:
            _log(f">> WARNING: could not send {len(response)} bytes to {addr} ({e!r})")
            continue

        _log(f">> Sent {len(response)} bytes to {addr}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Drone mass-properties UDP service")
    parser.add_argument(
        "--parent-pid", type=int, default=None,
        help="exit when the process with this PID exits (Unity passes its own PID)",
    )
    args = parser.parse_args()
    if args.parent_pid is not None:
        _start_parent_watch(args.parent_pid)

    try:
        run_server()
    except KeyboardInterrupt:
        print("\n>> Shutting down.")
        sys.exit(0)