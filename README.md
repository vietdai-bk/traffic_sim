# TrafficSim

Mô phỏng ngã tư 4 hướng có đèn tín hiệu (Unity 6.3 LTS, URP), có Python API qua TCP để điều khiển đèn và lấy ảnh camera (vd. chạy YOLO). Chi tiết kiến trúc và giao thức: [CLAUDE.md](CLAUDE.md).

## Chạy bản build Windows
1. Tải `TrafficSim-Windows-x64.zip` ở mục [Releases](../../releases), giải nén.
2. Chạy `TrafficSim.exe` (tham số tùy chọn: `-port 9000 -sync -seed 1 -width 1280 -height 720 -hour 17 -weather rain`).
3. Python client:
   ```bash
   cd python
   python -m venv .venv && .venv\Scripts\activate   # Linux: source .venv/bin/activate
   pip install -r requirements.txt
   python examples/view_stream.py --camera all
   ```

## Build từ source
Mở project bằng Unity 6000.3.27f2, chạy menu `TrafficSim/Build Intersection`, rồi `TrafficSim/Build Windows` hoặc `TrafficSim/Build Linux`.

Asset Poly Haven (CC0) trong `Assets/ThirdParty/PolyHaven/` và `Assets/Textures/HDRI/Source/`.
