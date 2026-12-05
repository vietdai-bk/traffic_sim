# TrafficSim

Mô phỏng ngã tư 4 hướng có đèn tín hiệu, làm bằng Unity 6.3 LTS (URP). Xe sinh ra từ 4 hướng, đi thẳng hoặc rẽ, dừng đèn đỏ. Có 4 camera đặt trên cột đèn. Một chương trình Python bên ngoài điều khiển mô phỏng qua TCP (giống CARLA): đổi pha đèn, lưu lượng xe, giờ trong ngày, thời tiết, và lấy ảnh camera (ví dụ để chạy YOLO).

---

## 1. Tải bản build

Vào [Releases](https://github.com/vietdai-bk/traffic_sim/releases/latest) và tải:

| Hệ điều hành | File |
|---|---|
| Windows 10/11 x64 | `TrafficSim-Windows-x64.zip` |
| Linux x64 (Ubuntu 22.04) | `TrafficSim-Linux-x64.tar.gz` |

Cần card đồ họa rời hoặc iGPU đời mới. Card yếu thì ảnh camera về chậm hơn.

## 2. Chạy mô phỏng

### Windows
1. Giải nén `TrafficSim-Windows-x64.zip`.
2. Mở thư mục `Windows`, chạy `TrafficSim.exe`.
3. Lần đầu chạy, nếu Windows Firewall hỏi thì bấm **Allow**. Server cần mở cổng 9000 để Python kết nối.

Muốn truyền tham số (xem [mục 4](#4-tham-số-dòng-lệnh)), mở PowerShell trong thư mục đó:
```powershell
.\TrafficSim.exe -port 9000 -sync -seed 1
```

### Linux
```bash
tar xzf TrafficSim-Linux-x64.tar.gz
./run_sim.sh                 # mở cửa sổ, realtime, cổng 9000
./run_sim.sh --headless      # không mở cửa sổ, camera vẫn render
./run_sim.sh -sync -seed 1   # chế độ sync
```
`run_sim.sh` bật GPU NVIDIA trên laptop có 2 GPU (PRIME). Máy chỉ có một GPU thì chạy thẳng `Builds/Linux/TrafficSim.x86_64` cũng được.

Cửa sổ mô phỏng hiện ngã tư và một bảng thông tin (pha đèn, hàng chờ). Đóng cửa sổ là tắt server.

## 3. Kết nối bằng Python

Python client nằm trong thư mục `python/` của repo này. Cần Python 3.9 trở lên.

```bash
git clone https://github.com/vietdai-bk/traffic_sim.git
cd traffic_sim/python
python -m venv .venv
# Windows:  .venv\Scripts\activate
# Linux:    source .venv/bin/activate
pip install -r requirements.txt
```

Mở mô phỏng trước (mục 2), rồi chạy:

```bash
python examples/test_api.py                 # thử nhanh mọi lệnh
python examples/view_stream.py --camera all # xem 4 camera (lưới 2x2)
```

Phím trong `view_stream.py`: `q`/`Esc` thoát, `1`–`4` chọn camera, `0` lưới 2x2, `n` cho Bắc–Nam xanh, `e` cho Đông–Tây xanh, `a` về chế độ tự động, `s` lưu ảnh.

### Dùng trong code
```python
from trafficsim import TrafficSimClient

with TrafficSimClient(port=9000) as sim:
    sim.reset(seed=1, spawn_rate={"N": 0.3, "S": 0.3, "E": 0.2, "W": 0.2})
    sim.set_weather(preset="rain")
    sim.set_time_of_day(hour=18.5)

    img = sim.get_frame("N")        # numpy BGR, dùng ngay với OpenCV
    imgs = sim.get_frames()         # {"Cam_N": img, "Cam_S": ..., ...}
    state = sim.get_state()
    print(state["phase"], state["queue"]["N"])

    sim.set_phase("EW_GREEN")       # tự chuyển sang điều khiển ngoài, có chèn vàng + đỏ
    sim.set_mode("auto")            # trả lại chu kỳ cố định
```

Ở chế độ sync (mở app với `-sync`), mô phỏng đứng yên cho tới khi gọi `sim.step(dt)`. Cùng seed và cùng chuỗi lệnh thì cho đúng cùng một kết quả và cùng ảnh.

### Các script ví dụ khác
| Script | Làm gì |
|---|---|
| `examples/yolo_stream.py --model best.pt --show` | Chạy YOLO trên 4 camera (cần `pip install ultralytics`). File chạy độc lập, copy sang project khác được. |
| `examples/export_yolo.py --count 2000` | Xuất dataset YOLO (ảnh + nhãn + `data.yaml` + `.zip`) để đưa lên Roboflow. App phải chạy `-sync`. `--preview 12` để vẽ hộp xem thử. |

## 4. Tham số dòng lệnh

| Tham số | Ý nghĩa | Mặc định |
|---|---|---|
| `-port N` | Cổng TCP | 9000 |
| `-sync` | Chế độ sync: chỉ chạy khi Python gọi `step` | tắt (realtime) |
| `-seed N` | Seed ngẫu nhiên | |
| `-width W -height H` | Độ phân giải ảnh camera | 1280x720 |
| `-hour H` | Giờ trong ngày (0–24) | |
| `-dayspeed S` | Số giờ trôi qua mỗi giây mô phỏng | |
| `-weather P` | `clear`, `cloudy`, `light_rain`, `rain`, `storm`, `fog` | |
| `-rain`, `-fog`, `-clouds` | Chỉnh riêng từng thứ (0–1) | |
| `-screen-width W -screen-height H` | Kích thước cửa sổ (tham số của Unity) | 1280x720 |
| `-batchmode` | Không mở cửa sổ (trên Linux dùng `--headless`) | |

Chạy nhiều mô phỏng cùng lúc được, miễn mỗi cái một `-port`.

## 5. Lệnh API

Mỗi message gồm 4 byte độ dài (uint32 big-endian) và payload JSON `{"cmd": ..., ...}`. Lệnh chính: `ping`, `reset`, `set_mode`, `set_phase`, `set_spawn_rate`, `step`, `get_state`, `get_cameras`, `set_time_of_day`, `set_weather`, `get_frame`, `get_frames`. Mô tả đầy đủ tham số và dữ liệu trả về nằm trong [CLAUDE.md](CLAUDE.md#server-python-api).

## 6. Lỗi thường gặp

- **Python báo `ConnectionRefusedError`:** mô phỏng chưa mở, sai cổng, hoặc tường lửa chặn. Đợi cửa sổ mô phỏng hiện lên rồi chạy lại.
- **Lần lấy ảnh đầu tiên chậm vài giây:** bình thường, GPU đang biên dịch shader lần đầu.
- **Ảnh về chậm:** mỗi ảnh JPEG mất khoảng 13 ms CPU. Lấy ít camera hơn (`get_frames(["Cam_N"])`) hoặc giảm `-width/-height`.
- **Linux: lỗi `No valid fbconfig` hoặc chạy chậm trên laptop 2 GPU:** chạy bằng `./run_sim.sh` để dùng GPU NVIDIA.

## 7. Build từ source

1. Cài Unity **6000.3.27f2** kèm module *Windows Build Support (Mono)* và/hoặc *Linux Build Support (Mono)*.
2. Mở thư mục repo bằng Unity Hub.
3. Menu `TrafficSim/Build Intersection` (sinh lại ngã tư nếu cần), rồi `TrafficSim/Build Windows` hoặc `TrafficSim/Build Linux`. Kết quả nằm trong `Builds/`.

Dòng lệnh (Editor phải đóng):
```bash
Unity -batchmode -quit -projectPath . -executeMethod TrafficSim.EditorTools.LinuxBuilder.BuildWindowsCli
Unity -batchmode -quit -projectPath . -executeMethod TrafficSim.EditorTools.LinuxBuilder.BuildCli
```
Lần build đầu mất khoảng 5–10 phút để biên dịch shader.

## Giấy phép asset
Texture, model và HDRI lấy từ [Poly Haven](https://polyhaven.com) (CC0), nằm trong `Assets/ThirdParty/PolyHaven/` và `Assets/Textures/HDRI/Source/`.
