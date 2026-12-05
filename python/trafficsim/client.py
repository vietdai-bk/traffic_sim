"""Python client cho TrafficSim (Unity).

Giao thức: mỗi message = 4 byte độ dài (uint32 big-endian) + payload.
Request là JSON {"cmd": ..., ...}. Response là JSON; riêng get_frame trả về
2 message liên tiếp: JSON header rồi bytes JPEG.

Ví dụ:
    from trafficsim import TrafficSimClient
    with TrafficSimClient() as sim:
        sim.reset(seed=1, spawn_rate={"N": 0.3, "S": 0.3, "E": 0.2, "W": 0.2})
        state = sim.step(0.1)          # chỉ ở chế độ sync (-sync)
        img = sim.get_frame("Cam_N")   # numpy BGR, dùng ngay với OpenCV
"""
from __future__ import annotations

import json
import socket
import struct
import threading
from concurrent.futures import ThreadPoolExecutor
from typing import Any, Dict, Optional, Sequence, Tuple

import numpy as np

try:
    import cv2
except ImportError:  # pragma: no cover
    cv2 = None

DIRECTIONS = ("N", "S", "E", "W")


class TrafficSimError(RuntimeError):
    """Server trả về {"ok": false, "error": ...}."""


class TrafficSimClient:
    def __init__(self, host: str = "127.0.0.1", port: int = 9000, timeout: float = 30.0,
                 connect: bool = True):
        self.host = host
        self.port = port
        self.timeout = timeout
        self._sock: Optional[socket.socket] = None
        self._lock = threading.Lock()
        if connect:
            self.connect()

    # ---------- kết nối ----------

    def connect(self) -> "TrafficSimClient":
        self.close()
        s = socket.create_connection((self.host, self.port), timeout=self.timeout)
        s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self._sock = s
        return self

    def close(self) -> None:
        if self._sock is not None:
            try:
                self._sock.close()
            finally:
                self._sock = None

    def __enter__(self) -> "TrafficSimClient":
        return self

    def __exit__(self, *exc) -> None:
        self.close()

    # ---------- tầng message ----------

    def _send(self, payload: bytes) -> None:
        self._sock.sendall(struct.pack(">I", len(payload)) + payload)

    def _recv_exact(self, n: int) -> bytes:
        buf = bytearray(n)
        view = memoryview(buf)
        got = 0
        while got < n:
            r = self._sock.recv_into(view[got:], n - got)
            if r == 0:
                raise ConnectionError("server closed the connection")
            got += r
        return bytes(buf)

    def _recv(self) -> bytes:
        (n,) = struct.unpack(">I", self._recv_exact(4))
        return self._recv_exact(n)

    def _recv_json(self) -> Dict[str, Any]:
        msg = json.loads(self._recv().decode("utf-8"))
        if not msg.get("ok", False):
            raise TrafficSimError(msg.get("error", "unknown error"))
        return msg

    def request(self, cmd: str, **params: Any) -> Dict[str, Any]:
        """Gửi lệnh JSON bất kỳ, trả về response (dict). Raise TrafficSimError nếu ok=false."""
        if self._sock is None:
            raise ConnectionError("not connected")
        params = {k: v for k, v in params.items() if v is not None}
        with self._lock:
            self._send(json.dumps({"cmd": cmd, **params}).encode("utf-8"))
            return self._recv_json()

    # ---------- lệnh ----------

    def ping(self) -> bool:
        return bool(self.request("ping")["ok"])

    def reset(self, seed: Optional[int] = None,
              spawn_rate: Optional[Dict[str, float]] = None,
              vehicle_weights: Optional[Dict[str, float]] = None) -> Dict[str, Any]:
        """Xóa toàn bộ xe, đặt lại đèn và số liệu. Trả về state.
        vehicle_weights: trọng số random loại xe, vd. {"car": 0.3, "motorbike": 0.5} (giữ nguyên cho các lần sau)."""
        return self.request("reset", seed=seed, spawn_rate=spawn_rate, vehicle_weights=vehicle_weights)

    def set_mode(self, mode: str) -> None:
        """'auto' (chu kỳ cố định) hoặc 'external' (chỉ đổi pha khi set_phase)."""
        self.request("set_mode", mode=mode)

    def set_phase(self, phase: str) -> None:
        """'NS_GREEN' hoặc 'EW_GREEN'. Tự chèn vàng + đỏ toàn phần; tự chuyển sang external."""
        self.request("set_phase", phase=phase)

    def set_spawn_rate(self, spawn_rate: Optional[Dict[str, float]] = None, **rates: float) -> None:
        """Xe/giây theo hướng, ví dụ set_spawn_rate({"N": 0.3}) hoặc set_spawn_rate(N=0.3, E=0.1)."""
        r = dict(spawn_rate or {})
        r.update(rates)
        self.request("set_spawn_rate", spawn_rate=r)

    def set_time_of_day(self, hour: Optional[float] = None, speed: Optional[float] = None) -> Dict[str, Any]:
        """Giờ trong ngày (0..24) và tốc độ trôi (giờ / giây mô phỏng, 0 = đứng yên; 1/60 = 1 giờ mỗi phút).
        Trả về {"hour", "speed", "sun_elevation", "daylight", "lights_on"}."""
        return self.request("set_time_of_day", hour=hour, speed=speed)["time_of_day"]

    def set_weather(self, preset: Optional[str] = None, rain: Optional[float] = None,
                    fog: Optional[float] = None, clouds: Optional[float] = None,
                    wetness: Optional[float] = None) -> Dict[str, Any]:
        """Thời tiết, các giá trị trong [0, 1]. preset: clear, cloudy, light_rain, rain, storm, fog
        (áp trước, rồi tới các giá trị riêng). wetness < 0 = tự theo mưa.
        Trả về {"rain", "fog", "clouds", "wetness"}."""
        return self.request("set_weather", preset=preset, rain=rain, fog=fog, clouds=clouds,
                            wetness=wetness)["weather"]

    def step(self, dt: float = 0.05) -> Dict[str, Any]:
        """Chạy mô phỏng thêm đúng dt giây rồi dừng (chỉ ở chế độ sync). Trả về state."""
        return self.request("step", dt=float(dt))

    def get_state(self) -> Dict[str, Any]:
        """phase, phase_time, phase_remaining, mode, queue{N,S,E,W}, wait, avg_wait, throughput,
        flow, avg_wait_all, throughput_all, vehicles, sim_time."""
        return self.request("get_state")

    def get_cameras(self) -> list:
        """[{name, width, height, view, position, yaw, pitch, fov}]"""
        return self.request("get_cameras")["cameras"]

    def set_camera(self, camera: str, view: Optional[str] = None,
                   position: Optional[Sequence[float]] = None, yaw: Optional[float] = None,
                   pitch: Optional[float] = None, fov: Optional[float] = None) -> Dict[str, Any]:
        """Đổi góc nhìn camera. view: "approach" (gốc, nhìn dọc nhánh), "junction" (quay vào lòng ngã tư),
        "overview" (trên cao nhìn xuống cả 4 nhánh). position [x,y,z] (m), yaw/pitch/fov (độ) ghi đè lên view.
        Trả về thông tin camera như get_cameras."""
        pos = [float(v) for v in position] if position is not None else None
        return self.request("set_camera", camera=camera, view=view, position=pos, yaw=yaw,
                            pitch=pitch, fov=fov)["camera"]

    def get_frame_jpeg(self, camera: Optional[str] = None, quality: Optional[int] = None,
                       state: bool = False) -> Tuple[Dict[str, Any], bytes]:
        """Trả về (header, bytes JPEG). header: camera, width, height, size, sim_time, frame_id
        (+ "state" nếu state=True)."""
        if self._sock is None:
            raise ConnectionError("not connected")
        params: Dict[str, Any] = {"cmd": "get_frame"}
        if camera is not None:
            params["camera"] = camera
        if quality is not None:
            params["quality"] = int(quality)
        if state:
            params["state"] = True
        with self._lock:
            self._send(json.dumps(params).encode("utf-8"))
            header = self._recv_json()
            jpeg = self._recv()
        return header, jpeg

    def get_frame(self, camera: Optional[str] = None, quality: Optional[int] = None,
                  with_header: bool = False):
        """Ảnh numpy uint8 HxWx3 (BGR). with_header=True trả về (img, header).

        Realtime: server stream camera này liên tục, mỗi lần gọi nhận frame mới hơn lần trước.
        Sync: ảnh render đúng tại sim_time hiện tại."""
        header, jpeg = self.get_frame_jpeg(camera, quality)
        img = decode_jpeg(jpeg)
        return (img, header) if with_header else img

    def get_frames_jpeg(self, cameras: Optional[Sequence[str]] = None, quality: Optional[int] = None,
                        state: bool = False, boxes: bool = False) -> Tuple[Dict[str, Any], Dict[str, bytes]]:
        """Nhiều camera trong một lệnh (mặc định tất cả). Trả về (header, {tên: bytes JPEG}).
        header["frames"] là danh sách metadata; header["state"] có khi state=True.
        boxes=True (chỉ chế độ sync): mỗi frame có "boxes" [{id, cls, x1, y1, x2, y2, visible, in_frame}],
        tọa độ pixel gốc trên-trái."""
        if self._sock is None:
            raise ConnectionError("not connected")
        params: Dict[str, Any] = {"cmd": "get_frames"}
        if cameras is not None:
            params["cameras"] = list(cameras)
        if quality is not None:
            params["quality"] = int(quality)
        if state:
            params["state"] = True
        if boxes:
            params["boxes"] = True
        with self._lock:
            self._send(json.dumps(params).encode("utf-8"))
            header = self._recv_json()
            jpegs = [self._recv() for _ in header["frames"]]
        return header, {m["camera"]: j for m, j in zip(header["frames"], jpegs)}

    def get_frames(self, cameras: Optional[Sequence[str]] = None, quality: Optional[int] = None,
                   with_header: bool = False, state: bool = False):
        """{tên camera: ảnh BGR} cho nhiều camera (mặc định tất cả), giải mã song song.
        with_header=True trả về (dict ảnh, header)."""
        header, jpegs = self.get_frames_jpeg(cameras, quality, state)
        names = list(jpegs)
        imgs = list(_decoder().map(decode_jpeg, (jpegs[n] for n in names)))
        out = dict(zip(names, imgs))
        return (out, header) if with_header else out


_pool: Optional[ThreadPoolExecutor] = None


def _decoder() -> ThreadPoolExecutor:
    """cv2.imdecode nhả GIL nên giải mã nhiều ảnh song song bằng thread được."""
    global _pool
    if _pool is None:
        _pool = ThreadPoolExecutor(max_workers=4, thread_name_prefix="jpeg")
    return _pool


def decode_jpeg(data: bytes) -> np.ndarray:
    """JPEG → numpy BGR. Dùng OpenCV, nếu không có thì Pillow."""
    if cv2 is not None:
        img = cv2.imdecode(np.frombuffer(data, np.uint8), cv2.IMREAD_COLOR)
        if img is None:
            raise ValueError("cannot decode JPEG")
        return img
    from io import BytesIO
    from PIL import Image
    rgb = np.asarray(Image.open(BytesIO(data)).convert("RGB"))
    return np.ascontiguousarray(rgb[:, :, ::-1])
