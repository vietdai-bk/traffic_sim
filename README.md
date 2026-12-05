# TrafficSim

A simulated 4-way signalized intersection built with Unity 6.3 LTS (URP). Vehicles spawn from all four approaches, go straight or turn, and stop at red lights. Four cameras sit on the signal poles. An external Python program controls the simulation over TCP (similar to CARLA): change signal phases, traffic volume, time of day and weather, and grab camera frames (for example to run YOLO).

---

## 1. Download

Get the latest build from [Releases](https://github.com/vietdai-bk/traffic_sim/releases/latest):

| OS | File |
|---|---|
| Windows 10/11 x64 | `TrafficSim-Windows-x64.zip` |
| Linux x64 (Ubuntu 22.04) | `TrafficSim-Linux-x64.tar.gz` |

A dedicated GPU or a recent integrated GPU is recommended. Weaker GPUs deliver camera frames more slowly.

## 2. Run the simulator

Starting the app is all it takes: traffic starts moving, signals cycle automatically, and the API server listens on port 9000. Any client can connect and pull camera frames right away, no arguments needed.

### Windows
1. Extract `TrafficSim-Windows-x64.zip`.
2. Open the `Windows` folder and double-click `TrafficSim.exe`.
3. On first launch, if Windows Firewall asks, click **Allow** (also tick *Private networks* if clients connect from another machine on your LAN).

To pass options (see [section 5](#5-command-line-options)), open PowerShell in that folder:
```powershell
.\TrafficSim.exe -port 9000 -sync -seed 1
```

### Linux
```bash
tar xzf TrafficSim-Linux-x64.tar.gz
./run_sim.sh                 # windowed, realtime, port 9000
./run_sim.sh --headless      # no window, cameras still render
./run_sim.sh -sync -seed 1   # sync mode
```
`run_sim.sh` forces the NVIDIA GPU on hybrid-graphics laptops (PRIME offload). On a single-GPU machine you can also run `Builds/Linux/TrafficSim.x86_64` directly.

The window shows the intersection and an overlay with the current phase and queue lengths. Closing the window stops the server.

## 3. Connect from Python

The Python client lives in the `python/` folder of this repo. Python 3.9+ is required.

```bash
git clone https://github.com/vietdai-bk/traffic_sim.git
cd traffic_sim/python
python -m venv .venv
# Windows:  .venv\Scripts\activate
# Linux:    source .venv/bin/activate
pip install -r requirements.txt
```

Start the simulator first (section 2), then:

```bash
python examples/test_api.py                 # quick check of every command
python examples/view_stream.py --camera all # view all 4 cameras (2x2 grid)
```

Keys in `view_stream.py`: `q`/`Esc` quit, `1`–`4` pick a camera, `0` 2x2 grid, `n` North–South green, `e` East–West green, `a` back to automatic cycling, `s` save a frame.

### Using it in code
```python
from trafficsim import TrafficSimClient

with TrafficSimClient(host="127.0.0.1", port=9000) as sim:
    sim.reset(seed=1, spawn_rate={"N": 0.3, "S": 0.3, "E": 0.2, "W": 0.2})
    sim.set_weather(preset="rain")
    sim.set_time_of_day(hour=18.5)

    img = sim.get_frame("N")        # numpy BGR image, ready for OpenCV
    imgs = sim.get_frames()         # {"Cam_N": img, "Cam_S": ..., ...}
    state = sim.get_state()
    print(state["phase"], state["queue"]["N"])

    sim.set_phase("EW_GREEN")       # switches to external control; yellow + all-red are inserted automatically
    sim.set_mode("auto")            # back to the fixed-time cycle
```

In sync mode (start the app with `-sync`) the simulation stays frozen until you call `sim.step(dt)`. The same seed and the same sequence of commands give exactly the same result and the same images.

### Other examples
| Script | What it does |
|---|---|
| `examples/yolo_stream.py --model best.pt --show` | Runs YOLO on the 4 cameras (needs `pip install ultralytics`). Self-contained, so you can copy it into another project. |
| `examples/export_yolo.py --count 2000` | Exports a YOLO dataset (images + labels + `data.yaml` + `.zip`) for Roboflow. The app must run with `-sync`. Use `--preview 12` to draw boxes for a quick look. |

## 4. Running YOLO on a separate server

The simulator only serves frames; detection can run anywhere that can reach it.

- **Remote connections work out of the box.** The server listens on all network interfaces, not only localhost. Point the client at the simulator machine's IP:
  ```bash
  python yolo_stream.py --host 192.168.1.10 --port 9000 --model best.pt
  ```
- **Firewall.** On Windows, allow `TrafficSim.exe` on the network type you use (Private for a LAN). On Linux with `ufw` enabled, open the port: `sudo ufw allow 9000/tcp`.
- **Bandwidth.** A 720p JPEG is roughly 100–200 KB. Four cameras at ~25 rounds/s is about 10–20 MB/s. That is fine on a LAN; over the Internet, request fewer cameras (`get_frames(["Cam_N"])`), lower `quality`, or lower `-width/-height`.
- **No authentication.** Anyone who can reach the port can control the simulation. Do not expose it to the public Internet; use a LAN, VPN or SSH tunnel (`ssh -L 9000:localhost:9000 user@sim-host`).

## 5. Command-line options

| Option | Meaning | Default |
|---|---|---|
| `-port N` | TCP port | 9000 |
| `-sync` | Sync mode: the simulation only advances when Python calls `step` | off (realtime) |
| `-seed N` | Random seed | |
| `-width W -height H` | Camera image resolution | 1280x720 |
| `-hour H` | Time of day (0–24) | |
| `-dayspeed S` | Simulated hours per simulated second | |
| `-weather P` | `clear`, `cloudy`, `light_rain`, `rain`, `storm`, `fog` | |
| `-rain`, `-fog`, `-clouds` | Fine-tune each one (0–1) | |
| `-screen-width W -screen-height H` | Window size (Unity option) | 1280x720 |
| `-batchmode` | No window (on Linux use `--headless`) | |

You can run several simulators at once as long as each one uses its own `-port`.

## 6. API

Each message is a 4-byte length (uint32 big-endian) followed by a JSON payload `{"cmd": ..., ...}`. Commands: `ping`, `reset`, `set_mode`, `set_phase`, `set_spawn_rate`, `step`, `get_state`, `get_cameras`, `set_time_of_day`, `set_weather`, `get_frame`, `get_frames`. Full parameters and response fields are documented (in Vietnamese) in [CLAUDE.md](CLAUDE.md#server-python-api).

## 7. Troubleshooting

- **Python raises `ConnectionRefusedError`:** the simulator isn't running yet, the port is wrong, or a firewall is blocking it. Wait for the simulator window to appear and try again.
- **The first frame takes a few seconds:** normal, the GPU is compiling shaders on first use.
- **Frames arrive slowly:** JPEG encoding costs about 13 ms of CPU per image. Request fewer cameras or lower `-width/-height`.
- **Linux: `No valid fbconfig` error or poor performance on a hybrid-GPU laptop:** start with `./run_sim.sh` so it uses the NVIDIA GPU.

## 8. Building from source

1. Install Unity **6000.3.27f2** with the *Windows Build Support (Mono)* and/or *Linux Build Support (Mono)* modules.
2. Open the repo folder in Unity Hub.
3. Run `TrafficSim/Build Intersection` (regenerates the intersection if needed), then `TrafficSim/Build Windows` or `TrafficSim/Build Linux`. Output goes to `Builds/`.

From the command line (close the Editor first):
```bash
Unity -batchmode -quit -projectPath . -executeMethod TrafficSim.EditorTools.LinuxBuilder.BuildWindowsCli
Unity -batchmode -quit -projectPath . -executeMethod TrafficSim.EditorTools.LinuxBuilder.BuildCli
```
The first build takes 5–10 minutes to compile shaders.

## Asset licenses
Textures, models and HDRIs come from [Poly Haven](https://polyhaven.com) (CC0) and live in `Assets/ThirdParty/PolyHaven/` and `Assets/Textures/HDRI/Source/`.
