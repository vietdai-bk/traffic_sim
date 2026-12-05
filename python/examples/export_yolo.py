"""Xuất dataset YOLO (ảnh + nhãn) từ TrafficSim, để upload lên Roboflow.

Cần app chạy ở chế độ sync:
    ./run_sim.sh --headless -sync
    python/.venv/bin/python python/examples/export_yolo.py --count 2000 --out Dataset/trafficsim_yolo

Xem thử trước (vẽ hộp lên ảnh, không ghi dataset):
    python/.venv/bin/python python/examples/export_yolo.py --preview 12 --out Dataset/preview

Mỗi "episode" là một seed, lưu lượng, giờ trong ngày và thời tiết ngẫu nhiên. Trong episode, mô phỏng
chạy thêm vài giây giữa hai lần chụp, mỗi lần chụp đủ 4 camera.
Kết quả: images/*.jpg, labels/*.txt (class cx cy w h, chuẩn hóa 0..1), data.yaml, rồi nén thành .zip.
"""
from __future__ import annotations

import argparse
import os
import random
import shutil
import sys

import cv2
import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
from trafficsim import TrafficSimClient  # noqa: E402

# Đúng thứ tự enum VehicleKind trong Unity.
CLASSES = ["car", "suv", "motorbike", "bus", "truck"]
COLORS = [(255, 200, 0), (255, 0, 255), (0, 255, 0), (0, 200, 255), (0, 0, 255)]

# (giờ min, giờ max, trọng số)
HOURS = [(7.0, 16.5, 0.55), (16.5, 18.3, 0.12), (5.6, 7.0, 0.08), (18.8, 23.5, 0.15), (0.0, 5.0, 0.10)]
WEATHER = [("clear", 0.40), ("cloudy", 0.20), ("light_rain", 0.15), ("rain", 0.10), ("storm", 0.05), ("fog", 0.10)]


def pick(rng: random.Random, items):
    return rng.choices(items, weights=[it[-1] for it in items])[0]


def to_yolo(box, w, h):
    x1, y1 = max(0.0, box["x1"]), max(0.0, box["y1"])
    x2, y2 = min(float(w), box["x2"]), min(float(h), box["y2"])
    return CLASSES.index(box["cls"]), (x1 + x2) / 2 / w, (y1 + y2) / 2 / h, (x2 - x1) / w, (y2 - y1) / h


def keep(box, min_visible, min_size):
    return (box["visible"] >= min_visible and box["x2"] - box["x1"] >= min_size
            and box["y2"] - box["y1"] >= min_size)


def draw(jpeg: bytes, boxes, w, h):
    img = cv2.imdecode(np.frombuffer(jpeg, np.uint8), cv2.IMREAD_COLOR)
    for b in boxes:
        c, cx, cy, bw, bh = to_yolo(b, w, h)
        p1 = (int((cx - bw / 2) * w), int((cy - bh / 2) * h))
        p2 = (int((cx + bw / 2) * w), int((cy + bh / 2) * h))
        cv2.rectangle(img, p1, p2, COLORS[c], 2)
        cv2.putText(img, CLASSES[c], (p1[0], max(12, p1[1] - 4)), cv2.FONT_HERSHEY_SIMPLEX, 0.45, COLORS[c], 1,
                    cv2.LINE_AA)
    return img


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=9000)
    ap.add_argument("--out", default="Dataset/trafficsim_yolo")
    ap.add_argument("--count", type=int, default=2000, help="số ảnh cần xuất")
    ap.add_argument("--preview", type=int, default=0, help=">0: chỉ xuất chừng này ảnh có vẽ hộp để xem thử")
    ap.add_argument("--per-episode", type=int, default=25, help="số lần chụp (x4 camera) mỗi episode")
    ap.add_argument("--dt", type=float, nargs=2, default=(2.0, 4.0), help="khoảng thời gian mô phỏng giữa 2 lần chụp (s)")
    ap.add_argument("--warmup", type=float, default=45.0, help="chạy trước bao nhiêu giây để đường có xe")
    ap.add_argument("--rate", type=float, nargs=2, default=(0.12, 0.35), help="khoảng lưu lượng xe/s mỗi hướng")
    # Mặc định của mô phỏng là 85% xe máy; tăng ô tô để các lớp ít lệch hơn.
    ap.add_argument("--weights", type=float, nargs=5, default=(0.25, 0.08, 0.55, 0.05, 0.05),
                    metavar=tuple(c.upper() for c in CLASSES), help="trọng số loại xe theo thứ tự lớp")
    ap.add_argument("--min-visible", type=float, default=0.3, help="bỏ xe bị che quá nhiều")
    ap.add_argument("--min-size", type=float, default=6.0, help="bỏ hộp nhỏ hơn chừng này pixel")
    ap.add_argument("--quality", type=int, default=95)
    ap.add_argument("--seed", type=int, default=2024)
    ap.add_argument("--no-zip", action="store_true")
    args = ap.parse_args()

    target = args.preview or args.count
    out = args.out
    img_dir = os.path.join(out, "images")
    lbl_dir = os.path.join(out, "labels")
    os.makedirs(img_dir, exist_ok=True)
    if not args.preview:
        os.makedirs(lbl_dir, exist_ok=True)
    rng = random.Random(args.seed)
    written, episode, stats = 0, 0, [0] * len(CLASSES)

    with TrafficSimClient(args.host, args.port) as sim:
        if not sim.get_state()["sync"]:
            sys.exit("App phải chạy ở chế độ sync: ./run_sim.sh --headless -sync")
        while written < target:
            hour = rng.uniform(*pick(rng, HOURS)[:2])
            weather = pick(rng, WEATHER)[0]
            rates = {a: round(rng.uniform(*args.rate), 3) for a in "NSEW"}
            sim.reset(seed=args.seed * 1000 + episode, spawn_rate=rates,
                      vehicle_weights=dict(zip(CLASSES, args.weights)))
            sim.set_time_of_day(hour=hour, speed=0.0)
            sim.set_weather(preset=weather)
            sim.step(args.warmup)
            print(f"episode {episode}: {hour:05.2f}h {weather:<10} rate={rates}", flush=True)
            for shot in range(args.per_episode):
                if written >= target:
                    break
                sim.step(rng.uniform(*args.dt))
                header, jpegs = sim.get_frames_jpeg(quality=args.quality, boxes=True)
                for meta in header["frames"]:
                    if written >= target:
                        break
                    cam, w, h = meta["camera"], meta["width"], meta["height"]
                    boxes = [b for b in meta["boxes"] if keep(b, args.min_visible, args.min_size)]
                    name = f"ep{episode:03d}_{shot:03d}_{cam}"
                    if args.preview:
                        cv2.imwrite(os.path.join(img_dir, name + ".jpg"), draw(jpegs[cam], boxes, w, h))
                    else:
                        with open(os.path.join(img_dir, name + ".jpg"), "wb") as f:
                            f.write(jpegs[cam])
                        with open(os.path.join(lbl_dir, name + ".txt"), "w") as f:
                            for b in boxes:
                                c, cx, cy, bw, bh = to_yolo(b, w, h)
                                f.write(f"{c} {cx:.6f} {cy:.6f} {bw:.6f} {bh:.6f}\n")
                    for b in boxes:
                        stats[CLASSES.index(b["cls"])] += 1
                    written += 1
                # Preview: mỗi episode chỉ lấy 1 lần chụp để thấy nhiều điều kiện khác nhau.
                if args.preview:
                    break
            episode += 1
            print(f"  {written}/{target} ảnh", flush=True)

    print("số hộp theo lớp:", dict(zip(CLASSES, stats)))
    if args.preview:
        return
    with open(os.path.join(out, "data.yaml"), "w") as f:
        f.write(f"nc: {len(CLASSES)}\nnames: {CLASSES}\n")
    if not args.no_zip:
        path = shutil.make_archive(out.rstrip("/"), "zip", out)
        print("đã nén:", path)


if __name__ == "__main__":
    main()
