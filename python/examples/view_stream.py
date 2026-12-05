"""Xem stream camera TrafficSim bằng OpenCV, kèm pha đèn và hàng chờ.

    python examples/view_stream.py                  # Cam_N, realtime
    python examples/view_stream.py --camera all     # lưới 2x2 cả 4 camera
    python examples/view_stream.py --dt 0.1         # server chạy -sync: mỗi frame step 0.1s

Phím: q/Esc thoát | 1-4 chọn camera, 0 lưới 2x2 | n = NS_GREEN, e = EW_GREEN | a = auto | s = lưu ảnh
      [ / ] = lùi / tiến 1 giờ | w = đổi thời tiết (clear → cloudy → light_rain → rain → storm → fog)
      v = đổi góc nhìn camera đang xem (approach → junction → overview; ở lưới 2x2 thì đổi cả 4)
"""
import argparse
import os
import sys
import time

import cv2
import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from trafficsim import DIRECTIONS, TrafficSimClient  # noqa: E402

PHASE_COLORS = {  # BGR
    "NS_GREEN": (60, 200, 60), "EW_GREEN": (60, 200, 60),
    "NS_YELLOW": (0, 200, 255), "EW_YELLOW": (0, 200, 255), "ALL_RED": (50, 50, 230),
}


def draw_info(img, state, fps, cam_label):
    lines = [
        f"{state['phase']}  t={state['phase_time']:.1f}s"
        + (f"  con {state['phase_remaining']:.1f}s" if state.get("phase_remaining") is not None else ""),
        f"mode={state['mode']}{'  sync' if state.get('sync') else ''}  sim={state['sim_time']:.1f}s  {fps:.1f} fps",
        "queue  " + "  ".join(f"{d}:{state['queue'][d]}" for d in DIRECTIONS),
        "qua    " + "  ".join(f"{d}:{state['throughput'][d]}" for d in DIRECTIONS),
        f"cho TB {state['avg_wait_all']:.1f}s  xe {state['vehicles']}  {cam_label}",
    ]
    tod, w = state.get("time_of_day"), state.get("weather")
    if tod and w:
        h = tod["hour"]
        lines.append(f"{int(h):02d}:{int((h % 1) * 60):02d}  mua {w['rain']:.0%} suong {w['fog']:.0%} may {w['clouds']:.0%}")
    scale = max(0.5, img.shape[0] / 1000)
    lh = int(28 * scale)
    w = int(470 * scale)
    overlay = img.copy()
    cv2.rectangle(overlay, (8, 8), (8 + w, 16 + lh * len(lines)), (0, 0, 0), -1)
    cv2.addWeighted(overlay, 0.55, img, 0.45, 0, img)
    for i, t in enumerate(lines):
        color = PHASE_COLORS.get(state["phase"], (255, 255, 255)) if i == 0 else (255, 255, 255)
        cv2.putText(img, t, (16, 8 + lh * (i + 1)), cv2.FONT_HERSHEY_SIMPLEX, 0.65 * scale, color,
                    max(1, int(2 * scale)), cv2.LINE_AA)
    return img


def grid(images):
    h, w = images[0].shape[:2]
    tiles = [cv2.resize(im, (w // 2, h // 2)) for im in images]
    while len(tiles) < 4:
        tiles.append(np.zeros_like(tiles[0]))
    return np.vstack([np.hstack(tiles[0:2]), np.hstack(tiles[2:4])])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=9000)
    ap.add_argument("--camera", default="Cam_N", help="tên camera hoặc 'all'")
    ap.add_argument("--dt", type=float, default=0.0, help="> 0: gọi step(dt) mỗi frame (server -sync)")
    ap.add_argument("--quality", type=int, default=None)
    ap.add_argument("--frames", type=int, default=0, help="dừng sau N frame (0 = chạy mãi)")
    ap.add_argument("--headless", action="store_true", help="không mở cửa sổ, chỉ in thông tin")
    args = ap.parse_args()

    sim = TrafficSimClient(args.host, args.port)
    cams = [c["name"] for c in sim.get_cameras()]
    print("Cameras:", ", ".join(cams))
    sel = -1 if args.camera == "all" else (cams.index(args.camera) if args.camera in cams else 0)

    presets = ["clear", "cloudy", "light_rain", "rain", "storm", "fog"]
    preset_i = 0
    views = ["approach", "junction", "overview"]
    view_i = {c: 0 for c in cams}
    t_last, fps, n = time.time(), 0.0, 0
    while True:
        wanted = cams if sel < 0 else [cams[sel]]
        if args.dt > 0:  # sync: chạy một bước rồi chụp đúng thời điểm đó
            state = sim.step(args.dt)
            imgs = sim.get_frames(wanted, args.quality)
        else:            # realtime: ảnh + state trong một lệnh
            imgs, header = sim.get_frames(wanted, args.quality, with_header=True, state=True)
            state = header["state"]
        if sel < 0:
            img, label = grid([imgs[c] for c in cams]), "all"
        else:
            img, label = imgs[cams[sel]], cams[sel]
        now = time.time()
        fps = 0.9 * fps + 0.1 / max(now - t_last, 1e-6) if n else 1.0 / max(now - t_last, 1e-6)
        t_last = now
        n += 1

        if args.headless:
            if n % 10 == 1:
                print(f"#{n} {label} {img.shape} {state['phase']} queue={state['queue']} "
                      f"sim={state['sim_time']:.2f}s {fps:.1f}fps")
        else:
            cv2.imshow("TrafficSim", draw_info(img, state, fps, label))
            k = cv2.waitKey(1) & 0xFF
            if k in (ord("q"), 27):
                break
            if ord("1") <= k <= ord("4") and k - ord("1") < len(cams):
                sel = k - ord("1")
            elif k == ord("0"):
                sel = -1
            elif k == ord("n"):
                sim.set_phase("NS_GREEN")
            elif k == ord("e"):
                sim.set_phase("EW_GREEN")
            elif k == ord("a"):
                sim.set_mode("auto")
            elif k in (ord("["), ord("]")):
                sim.set_time_of_day(hour=(state["time_of_day"]["hour"] + (1 if k == ord("]") else -1)) % 24)
            elif k == ord("w"):
                preset_i = (preset_i + 1) % len(presets)
                print("weather:", presets[preset_i], sim.set_weather(preset=presets[preset_i]))
            elif k == ord("v"):
                for c in wanted:
                    view_i[c] = (view_i[c] + 1) % len(views)
                    print("view:", sim.set_camera(c, view=views[view_i[c]]))
            elif k == ord("s"):
                fn = f"frame_{label}_{state['sim_time']:.2f}.jpg"
                cv2.imwrite(fn, img)
                print("saved", fn)
        if args.frames and n >= args.frames:
            break

    sim.close()
    cv2.destroyAllWindows()


if __name__ == "__main__":
    main()
