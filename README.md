# TrafficSim

A simulated 4-way signalized intersection built with Unity 6.3 LTS (URP). Vehicles spawn from all four approaches, go straight or turn, and stop at red lights. Four cameras sit on the signal poles. An external Python program controls the simulation over TCP (similar to CARLA): change signal phases, traffic volume, time of day and weather, and grab camera frames (for example to run YOLO).

---

## 1. Download

Get the latest build from [Releases](https://github.com/vietdai-bk/traffic_sim/releases/latest):

| OS | File |
|---|---|
| Windows 10/11 x64 | `TrafficSim-Windows-x64.zip` |
| Linux x64 (Ubuntu 22.04) | `TrafficSim-Linux-x64.tar.gz` |
| Android 7.1+ | `TrafficSim-Android.apk` |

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

### Android
A lightweight version made for low-end phones (tested on an Oppo A5s: Helio P35, PowerVR GE8320, Android 8.1).

1. Copy `TrafficSim-Android.apk` to the phone and open it (allow *Install unknown apps* when asked), or run `adb install -r TrafficSim-Android.apk`.
2. Connect the phone and the laptop to the same Wi-Fi network and open the app. The address to use is shown in the bottom-left corner, e.g. `192.168.1.20:9000`.
3. On the laptop:
   ```bash
   python examples/view_stream.py --host 192.168.1.20 --camera all
   python examples/yolo_stream.py --host 192.168.1.20 --model best.pt --show
   ```

Touch buttons: **Camera** switches the on-screen camera, **Góc** changes its view, **Số liệu** shows the traffic statistics. Keep the app in the foreground: Android pauses it, and the stream, when you leave it. If the Wi-Fi network blocks device-to-device traffic, use a USB cable: `adb forward tcp:9000 tcp:9000`, then connect to `127.0.0.1`.

Same API as the desktop version, with these differences: 640x360 images, at most 15 fps per camera (about 7 fps each when reading all four), up to 40 vehicles, low-poly models, no real-time shadows, street lights or headlights. Command-line options are not available.

### Keys in the simulator window
Windows and Linux:

| Key | Action |
|---|---|
| `C` | Switch the on-screen camera: overview → `Cam_N` → `Cam_S` → `Cam_E` → `Cam_W` → overview |
| `V` | Change the view of the camera on screen: approach → junction → overview (see [Camera views](#camera-views)) |
| `F1` | Show / hide the info overlay |

Changing a view with `V` changes the real camera, so API clients (e.g. a YOLO server) receive the new view too.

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

Keys in `view_stream.py`: `q`/`Esc` quit, `1`–`4` pick a camera, `0` 2x2 grid, `n` North–South green, `e` East–West green, `a` back to automatic cycling, `v` change the camera view (approach → junction → overview), `[`/`]` time of day, `w` cycle weather, `s` save a frame.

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

    sim.set_camera("N", view="overview")  # bird's-eye view of all 4 approaches
    sim.set_camera("N")                    # back to the original view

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

## 6. API reference

The server speaks a simple TCP protocol, so any language can use it; the Python client in `python/trafficsim/client.py` wraps every command.

### Protocol
- Every message is a 4-byte length (uint32, big-endian) followed by the payload.
- A request is JSON: `{"cmd": "<name>", ...params}`.
- A response is JSON. Errors come back as `{"ok": false, "error": "..."}`.
- Frame commands reply with one JSON header message followed by N JPEG messages, in the order listed in the header.
- Commands from one client are executed and answered in the order they were sent.

### Commands

| `cmd` | Parameters | Returns |
|---|---|---|
| `ping` | – | `{"ok": true}` |
| `reset` | `seed`, `spawn_rate` `{N,S,E,W}` (vehicles/s), `vehicle_weights` `{car, suv, motorbike, bus, truck}` | state |
| `set_mode` | `mode`: `"auto"` or `"external"` | ok |
| `set_phase` | `phase`: `"NS_GREEN"` or `"EW_GREEN"` (switches to external mode) | ok |
| `set_spawn_rate` | `spawn_rate` `{N,S,E,W}` | ok |
| `step` | `dt` (seconds; sync mode only) | state |
| `get_state` | – | state |
| `get_cameras` | – | `cameras`: `[{name, width, height, view, position, yaw, pitch, fov}]` |
| `set_camera` | `camera`, `view`: `"approach"`, `"junction"` or `"overview"`; optional `position` `[x,y,z]` (m), `yaw`, `pitch`, `fov` (degrees) | `camera` (same fields as `get_cameras`) |
| `set_time_of_day` | `hour` (0–24), `speed` (simulated hours per simulated second) | `time_of_day` |
| `set_weather` | `preset`, `rain`, `fog`, `clouds`, `wetness` (0–1; `wetness` < 0 or null follows rain) | `weather` |
| `get_frame` | `camera` (name, or short form like `"N"`), `quality`, `state` (bool) | header + 1 JPEG |
| `get_frames` | `cameras` (list; empty = all), `quality`, `state` (bool), `boxes` (bool, sync mode only) | header `{"frames": [...]}` + N JPEGs |

Cameras are `Cam_N`, `Cam_S`, `Cam_E`, `Cam_W`. Weather presets: `clear`, `cloudy`, `light_rain`, `rain`, `storm`, `fog`.

### Camera views
Each camera can be pointed independently with `set_camera`:

| `view` | Pose |
|---|---|
| `approach` (default) | Original pose on the signal pole arm, 8 m high, looking along its approach at incoming traffic and the queue |
| `junction` | Same spot, turned 180° to look into the intersection and across to the opposite approach |
| `overview` | 45 m above the center, looking straight down: all four approaches in one image |

`position`, `yaw`, `pitch` and `fov` override the chosen view, e.g. a tilted bird's-eye view:
`sim.set_camera("N", view="overview", position=[0, 60, -20], pitch=60, fov=50)`. Coordinates: origin at the intersection center, +Z north, +X east, meters; `yaw` 0 = facing north, `pitch` 90 = straight down. Calling `set_camera` with only `camera` restores the original view. Views persist across `reset`.

### Signal phases
`NS_GREEN → NS_YELLOW → ALL_RED → EW_GREEN → EW_YELLOW → ALL_RED → ...`

- **auto:** fixed timing (green 20 s, yellow 3 s, all-red 2 s by default).
- **external:** the phase changes only when you call `set_phase`; yellow and all-red are still inserted automatically.

### State
| Field | Meaning |
|---|---|
| `phase`, `phase_time`, `phase_remaining` | Current phase, seconds in it, seconds left (null in external mode with no pending change) |
| `mode`, `sync` | `"auto"`/`"external"`, whether the server runs in sync mode |
| `queue`, `wait`, `avg_wait`, `throughput`, `flow`, `spawn_rate` | Per approach `{N,S,E,W}`: vehicles waiting, wait time of the vehicles currently stopped, average wait, vehicles that cleared the intersection, vehicles/hour, spawn rate |
| `avg_wait_all`, `throughput_all`, `vehicles`, `sim_time` | Totals and simulation clock |
| `time_of_day` | `{hour, speed, sun_elevation, daylight, lights_on}` |
| `weather` | `{rain, fog, clouds, wetness}` |

### Frame header
Each entry of `frames` has `camera`, `width`, `height`, `format` (`"jpeg"`), `size` (bytes), `sim_time`, `frame_id`. With `state: true` the header also carries `state`. With `boxes: true` (sync mode) each frame gets `boxes`: `[{id, cls, x1, y1, x2, y2, visible, in_frame}]`, pixel coordinates of each vehicle's full body clipped to the image; `visible` is the fraction not hidden by other vehicles (trees and poles are not taken into account).

### Realtime vs sync
- **Realtime (default):** the simulation runs continuously; read state or frames at any time. A camera that is being read streams in the background (capped FPS) and stops after a short idle period.
- **Sync (`-sync`):** time is frozen; each `step(dt)` advances exactly `dt` seconds. Frames are rendered for the current simulation time, and the same seed + commands always produce identical images.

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

### Android
Install the *Android Build Support* module (with SDK, NDK and OpenJDK), then run `TrafficSim/Build Android` or:
```bash
Unity -batchmode -projectPath . -buildTarget Android -executeMethod TrafficSim.EditorTools.MobileBuilder.BuildCli
```
It generates the lightweight scene from `Intersection.unity` and writes `Builds/Android/TrafficSim.apk`.

## Asset licenses
Textures, models and HDRIs come from [Poly Haven](https://polyhaven.com) (CC0) and live in `Assets/ThirdParty/PolyHaven/` and `Assets/Textures/HDRI/Source/`.
