"""Kiểm tra nhanh mọi lệnh của SimServer.

    python examples/test_api.py            # server realtime
    python examples/test_api.py --sync     # server chạy -sync: kiểm tra step tất định
"""
import argparse
import os
import sys
import time

import cv2

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from trafficsim import TrafficSimClient, TrafficSimError  # noqa: E402


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=9000)
    ap.add_argument("--sync", action="store_true")
    ap.add_argument("--out", default=".", help="thư mục lưu ảnh mẫu")
    args = ap.parse_args()

    sim = TrafficSimClient(args.host, args.port)
    assert sim.ping()
    cams = sim.get_cameras()
    print("cameras:", cams)

    s = sim.reset(seed=42, spawn_rate={"N": 0.4, "S": 0.4, "E": 0.3, "W": 0.3})
    print("reset:", s["phase"], "sim_time", s["sim_time"], "vehicles", s["vehicles"])

    if args.sync:
        for _ in range(100):
            s = sim.step(0.1)
        print(f"sau 100 x step(0.1): sim_time={s['sim_time']} phase={s['phase']} queue={s['queue']} vehicles={s['vehicles']}")
        assert abs(s["sim_time"] - 10.0) < 1e-3, s["sim_time"]
        # tất định: reset cùng seed rồi chạy lại phải ra cùng kết quả
        sim.reset(seed=42, spawn_rate={"N": 0.4, "S": 0.4, "E": 0.3, "W": 0.3})
        s2 = sim.step(10.0)
        s3 = sim.reset(seed=42)
        for _ in range(100):
            s3 = sim.step(0.1)
        print("determinism step(10) vs 100*step(0.1):", s2["queue"], s2["vehicles"], "|", s3["queue"], s3["vehicles"])
        # ảnh không đổi khi không step
        a = sim.get_frame("Cam_N")
        b = sim.get_frame("Cam_N")
        print("2 frame liên tiếp không step giống nhau:", (a == b).all() or float(abs(a.astype(int) - b).mean()))
    else:
        try:
            sim.step(0.1)
            print("step ở realtime: KHÔNG báo lỗi (sai)")
        except TrafficSimError as e:
            print("step ở realtime báo lỗi đúng:", e)
        time.sleep(3)

    sim.set_phase("EW_GREEN")
    st = sim.get_state()
    print("set_phase EW_GREEN -> mode", st["mode"], "phase", st["phase"])
    if args.sync:
        st = sim.step(6.0)
        print("sau step 6s:", st["phase"], st["phase_time"])
    sim.set_mode("auto")
    sim.set_spawn_rate(N=0.1)
    print("spawn_rate:", sim.get_state()["spawn_rate"])

    try:
        sim.get_frame("Cam_X")
    except TrafficSimError as e:
        print("camera sai báo lỗi đúng:", e)

    os.makedirs(args.out, exist_ok=True)
    t0 = time.time()
    for c in cams:
        img, h = sim.get_frame(c["name"], with_header=True)
        fn = os.path.join(args.out, f"{c['name']}.jpg")
        cv2.imwrite(fn, img)
        print(f"{c['name']}: {img.shape} {h['size'] // 1024} KB sim_time={h['sim_time']:.2f} -> {fn}")
    print(f"4 frame trong {time.time() - t0:.2f}s")

    # đổi góc nhìn: mỗi view cho ảnh khác nhau, approach trả lại đúng tư thế gốc
    home = sim.get_cameras()[0]
    name = home["name"]
    shots = {}
    for v in ("junction", "overview", "approach"):
        info = sim.set_camera(name, view=v)
        assert info["view"] == v, info
        shots[v] = sim.get_frame(name)
        cv2.imwrite(os.path.join(args.out, f"{name}_{v}.jpg"), shots[v])
        print(f"set_camera {v}: pos={info['position']} yaw={info['yaw']} pitch={info['pitch']} fov={info['fov']}")
    back = sim.get_cameras()[0]
    assert back["position"] == home["position"] and back["pitch"] == home["pitch"], (home, back)
    diff = float(abs(shots["junction"].astype(int) - shots["overview"]).mean())
    assert diff > 10, f"junction và overview gần như giống nhau ({diff:.1f})"
    info = sim.set_camera(name, view="overview", position=[0, 60, -20], pitch=60, fov=50)
    assert info["position"] == [0, 60, -20] and info["pitch"] == 60 and info["fov"] == 50, info
    sim.set_camera(name)  # về góc gốc
    for bad in ({"view": "sideways"}, {"position": [1, 2]}):
        try:
            sim.set_camera(name, **bad)
            print("set_camera sai KHÔNG báo lỗi (sai):", bad)
        except TrafficSimError as e:
            print("set_camera sai báo lỗi đúng:", e)

    n, t0 = 30, time.time()
    for _ in range(n):
        sim.get_frame("Cam_N")
    print(f"get_frame liên tục: {n / (time.time() - t0):.1f} fps")
    print("state:", sim.get_state())
    sim.close()


if __name__ == "__main__":
    main()
