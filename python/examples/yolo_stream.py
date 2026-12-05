"""Chạy YOLO trên luồng camera của TrafficSim.

File này chạy độc lập, không cần package `trafficsim`, nên copy sang project khác được luôn.
Cần cài: pip install ultralytics opencv-python numpy

Cách chạy:
    ./run_sim.sh                                         # sim realtime (hoặc thêm -sync rồi dùng --dt)
    python yolo_stream.py --model best.pt --show         # cửa sổ lưới 2x2, có vẽ hộp
    python yolo_stream.py --model best.pt                # không mở cửa sổ, mỗi lượt in 1 dòng JSON
    python yolo_stream.py --model best.pt --dt 0.1       # sim chạy -sync: mỗi lượt step 0.1 s

Dùng trong backend:
    from yolo_stream import SimStream, detect_loop
    for result in detect_loop(SimStream(), YOLO("best.pt")):
        result["counts"]   # {"Cam_N": {"car": 3, "motorbike": 7, ...}, ...}
        result["state"]    # pha đèn, hàng chờ... do sim trả về

Giao thức: mỗi message gồm 4 byte độ dài (uint32 big-endian) + payload. Lệnh gửi đi là JSON.
`get_frames` trả về một header JSON rồi tới N ảnh JPEG.
"""
from __future__ import annotations

import argparse
import json
import socket
import struct
import time
from collections import Counter

import cv2
import numpy as np


class SimStream:
    """Client TCP tối thiểu tới TrafficSim, chỉ gồm các lệnh cần cho detect."""

    def __init__(self, host: str = "127.0.0.1", port: int = 9000, timeout: float = 30.0):
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

    def close(self):
        self.sock.close()

    def _send(self, obj):
        data = json.dumps(obj).encode()
        self.sock.sendall(struct.pack(">I", len(data)) + data)

    def _recv(self) -> bytes:
        (n,) = struct.unpack(">I", self._exact(4))
        return self._exact(n)

    def _exact(self, n: int) -> bytes:
        buf = bytearray()
        while len(buf) < n:
            chunk = self.sock.recv(n - len(buf))
            if not chunk:
                raise ConnectionError("sim đã đóng kết nối")
            buf += chunk
        return bytes(buf)

    def _json(self) -> dict:
        msg = json.loads(self._recv())
        if not msg.get("ok", False):
            raise RuntimeError(msg.get("error", "lỗi không rõ"))
        return msg

    def request(self, cmd: str, **params) -> dict:
        self._send({"cmd": cmd, **{k: v for k, v in params.items() if v is not None}})
        return self._json()

    def step(self, dt: float) -> dict:
        return self.request("step", dt=dt)

    def get_frames(self, cameras=None, quality=90):
        """Trả về ({tên camera: ảnh BGR}, state) trong một lần gọi."""
        params = {"cmd": "get_frames", "quality": quality, "state": True}
        if cameras:
            params["cameras"] = list(cameras)
        self._send(params)
        header = self._json()
        imgs = {m["camera"]: cv2.imdecode(np.frombuffer(self._recv(), np.uint8), cv2.IMREAD_COLOR)
                for m in header["frames"]}
        return imgs, header.get("state", {})


def pick_device(device=None):
    """None = tự chọn: GPU CUDA đầu tiên nếu torch thấy, không thì CPU (chậm hơn hàng chục lần)."""
    if device is not None:
        return device
    import torch
    return "cuda:0" if torch.cuda.is_available() else "cpu"


def detect_loop(sim: SimStream, model, cameras=None, dt=None, conf=0.25, imgsz=1280, quality=90, device=None):
    """Mỗi lượt: (step dt nếu sim chạy -sync) → lấy ảnh mọi camera → YOLO chạy một batch.
    Yield {"sim_time", "state", "counts", "detections", "images", "results"}."""
    names = model.names
    device = pick_device(device)
    half = device != "cpu"   # FP16 trên GPU nhanh gần gấp đôi, CPU không hỗ trợ
    while True:
        if dt:
            sim.step(dt)
        imgs, state = sim.get_frames(cameras, quality)
        cams = list(imgs)
        results = model.predict([imgs[c] for c in cams], conf=conf, imgsz=imgsz, device=device, half=half,
                                verbose=False)
        counts, dets = {}, {}
        for cam, r in zip(cams, results):
            cls = r.boxes.cls.int().tolist()
            counts[cam] = dict(Counter(names[c] for c in cls))
            dets[cam] = [{"cls": names[c], "conf": round(float(p), 3), "xyxy": [round(v, 1) for v in b]}
                         for c, p, b in zip(cls, r.boxes.conf.tolist(), r.boxes.xyxy.tolist())]
        yield {"sim_time": state.get("sim_time"), "state": state, "counts": counts, "detections": dets,
               "images": imgs, "results": dict(zip(cams, results))}


def grid(images):
    """Ghép tối đa 4 ảnh thành lưới 2x2, thu nhỏ một nửa."""
    tiles = [cv2.resize(im, None, fx=0.5, fy=0.5) for im in images]
    while len(tiles) % 2:
        tiles.append(np.zeros_like(tiles[0]))
    rows = [np.hstack(tiles[i:i + 2]) for i in range(0, len(tiles), 2)]
    return np.vstack(rows)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=9000)
    ap.add_argument("--model", default="yolo11n.pt", help="file trọng số, ví dụ best.pt train từ Roboflow")
    ap.add_argument("--cameras", nargs="*", help="ví dụ Cam_N Cam_E; bỏ trống = tất cả")
    ap.add_argument("--conf", type=float, default=0.25)
    ap.add_argument("--imgsz", type=int, default=1280)
    ap.add_argument("--dt", type=float, default=None, help="chỉ dùng khi sim chạy -sync: số giây step mỗi lượt")
    ap.add_argument("--show", action="store_true", help="mở cửa sổ OpenCV có vẽ hộp")
    ap.add_argument("--device", default=None, help="cuda:0 / cpu; bỏ trống = tự dùng GPU nếu có")
    args = ap.parse_args()

    from ultralytics import YOLO
    model = YOLO(args.model)
    device = pick_device(args.device)
    print(f"YOLO chạy trên: {device}", flush=True)
    if device == "cpu":
        print("Cảnh báo: đang chạy CPU. Kiểm tra torch có CUDA không: "
              "python -c 'import torch; print(torch.cuda.is_available())'", flush=True)
    sim = SimStream(args.host, args.port)
    t0, n = time.time(), 0
    try:
        for out in detect_loop(sim, model, args.cameras, args.dt, args.conf, args.imgsz, device=device):
            n += 1
            fps = n / (time.time() - t0)
            if args.show:
                view = grid([out["results"][c].plot() for c in out["results"]])
                cv2.putText(view, f"{out['state'].get('phase', '')}  {fps:.1f} luot/s", (10, 28),
                            cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 255, 255), 2, cv2.LINE_AA)
                cv2.imshow("TrafficSim YOLO", view)
                if cv2.waitKey(1) & 0xFF in (ord("q"), 27):
                    break
            else:
                print(json.dumps({"sim_time": out["sim_time"], "phase": out["state"].get("phase"),
                                  "counts": out["counts"], "fps": round(fps, 1)}), flush=True)
    except KeyboardInterrupt:
        pass
    finally:
        sim.close()
        cv2.destroyAllWindows()


if __name__ == "__main__":
    main()
