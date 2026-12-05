# TrafficSim — Mô phỏng ngã tư 4 hướng có đèn tín hiệu

## Mục tiêu
Mô phỏng ngã tư 4 hướng (Bắc, Nam, Đông, Tây) trong Unity 6.3 LTS (URP):
- Xe sinh ra từ 4 hướng, chạy theo làn, dừng ở vạch khi đèn đỏ hoặc vàng, giữ khoảng cách với xe trước.
- Đèn giao thông điều khiển theo pha, chạy được ở chế độ tự động (chu kỳ cố định) hoặc do Python điều khiển.
- Camera đặt trên cột đèn nhìn xuống ngã tư, stream frame ra ngoài.
- Build thành app Linux độc lập, có Python API (giống cách CARLA hoạt động).

Phạm vi: chỉ là môi trường mô phỏng — xe di chuyển qua ngã tư và lấy được luồng camera từ bên ngoài (ví dụ để chạy YOLO). Không làm Gymnasium env / DRL.

## Môi trường
- Ubuntu 22.04, Unity 6000.3.27f2 (6.3 LTS), URP, template Universal 3D.
- Project: `~/traffic_sim`.
- Claude Code điều khiển Unity Editor qua MCP for Unity (CoplayDev, v10.x, HTTP `http://127.0.0.1:8080`). Khởi động lại Unity thì Claude Code không tự kết nối lại: gõ `/mcp` → `unityMCP` → Reconnect.
- Package có sẵn: AI Navigation, Input System, Newtonsoft Json.
- GPU: laptop lai Intel UHD + **NVIDIA RTX 3050** (driver 595), `prime-select on-demand`. App mở bình thường sẽ chạy trên Intel.
  - Mở Editor bằng `./run_unity_nvidia.sh` (đặt `__NV_PRIME_RENDER_OFFLOAD=1`, `__GLX_VENDOR_LIBRARY_NAME=nvidia`, `__VK_LAYER_NV_optimus=NVIDIA_only`). Mở từ Unity Hub sẽ chạy trên Intel và chậm khoảng 3 lần.
  - Trên NVIDIA qua PRIME, OpenGL Core không khởi tạo được (`No valid fbconfig`) nên Unity dùng **Vulkan**.
  - Trước khi đo hiệu năng, kiểm tra `SystemInfo.graphicsDeviceName` phải là RTX 3050.

## Quy ước
- Code C# đặt trong `Assets/Scripts/`, chia thư mục con: `Traffic/`, `Vehicles/`, `Camera/`, `Server/`, `World/`, `Editor/`.
- Namespace: `TrafficSim.*` (ví dụ `TrafficSim.Traffic`, `TrafficSim.Server`). Riêng thư mục `Camera/` dùng `TrafficSim.CameraSystem`: đặt `TrafficSim.Camera` sẽ trùng tên với `UnityEngine.Camera`.
- Scene chính: `Assets/Scenes/Intersection.unity`.
- Prefab: `Assets/Prefabs/`. Material: `Assets/Materials/`.
- Hệ tọa độ: tâm ngã tư ở gốc (0,0,0). Trục Z+ là hướng Bắc, X+ là hướng Đông. Đơn vị mét.
- Giao thông đi bên phải (theo luật Việt Nam).
- Mọi tham số (số làn, độ rộng làn, thời gian pha, lưu lượng) để public hoặc dùng ScriptableObject, không hard-code.

## Quy tắc làm việc
- Ưu tiên viết **Editor script** (`Assets/Scripts/Editor/IntersectionBuilder.cs`, menu `TrafficSim/Build Intersection`) để sinh hình học ngã tư bằng code, thay vì tạo từng object thủ công qua MCP. Như vậy có thể chạy lại khi đổi tham số.
- Dùng MCP để: chạy menu item, kiểm tra Hierarchy, đọc Console, vào Play mode test.
- Sau mỗi thay đổi script: đợi Unity biên dịch xong, đọc Console, sửa hết lỗi rồi mới làm tiếp.
- Không sửa nội dung trong `Packages/`.
- Làm từng giai đoạn bên dưới. Hết mỗi giai đoạn, test trong Play mode rồi báo kết quả trước khi sang giai đoạn sau.

## Kiến trúc

### Traffic
- `TrafficLightController` (một instance cho cả ngã tư): máy trạng thái các pha
  `NS_GREEN → NS_YELLOW → ALL_RED → EW_GREEN → EW_YELLOW → ALL_RED → ...`
  - Chế độ `Auto`: thời gian pha cố định (mặc định xanh 20s, vàng 3s, đỏ toàn phần 2s).
  - Chế độ `External`: chỉ đổi pha khi nhận lệnh từ API (vẫn tự chèn vàng và đỏ toàn phần khi chuyển pha).
  - Phát event `OnPhaseChanged`.
- `TrafficLight` (4 cột, mỗi hướng một cột): hiển thị đèn đỏ, vàng, xanh bằng emissive material.
- `StopLine`: vị trí vạch dừng của từng hướng, xe hỏi trạng thái đèn tại đây.

### Vehicles
- `VehicleSpawner`: mỗi hướng có `spawnRate` (xe/giây, sinh theo phân phối Poisson), random loại xe và màu.
- `Vehicle`: chạy theo waypoint của làn (đi thẳng, rẽ trái, rẽ phải theo tỷ lệ cấu hình), mô hình bám xe đơn giản (IDM hoặc tương đương), dừng ở vạch khi đèn không xanh, tự hủy khi ra khỏi vùng mô phỏng.
- Đèn xanh áp dụng cho cả ba ngả (thẳng, phải, trái); vàng thì dừng, trừ xe không phanh kịp; đỏ thì thẳng và trái dừng.
- Rẽ phải khi đèn không xanh (`VehicleSpawner.rightOnRed`, `rightOnRedGap`): xe dừng ở vạch, chỉ đi khi không xe nào khác hướng sắp vào cùng nhánh ra trong `rightOnRedGap` giây.
- Không chặn ngã tư: xe chưa qua vạch mà chưa được cấp đường đi hết ngã tư (`junctionCommitted`) thì đứng ở vạch, không nhích vào lòng ngã tư. Cho nhích vào từng gây kẹt cứng khi lưu lượng ≥ 0.3 xe/s mỗi hướng.
- Rẽ trái theo cam kết (`VehicleSpawner.OncomingBlocks`, `OncomingGap`): xe không chờ dòng ngược chiều trống mà chỉ có hai trạng thái, đứng ở điểm chờ an toàn (`leftWaitS`) hoặc đã cam kết và đi một mạch.
  - Được cam kết khi đường phía trước thông và mọi xe ngược chiều còn phanh kịp với `leftCommitDecel`; khi đó xe ngược chiều phải nhường.
  - Bị xe cùng hướng chắn trước khi lấn sang làn ngược chiều (`leftCrossS`) thì hủy cam kết, nếu không sẽ tạo vòng chờ giữa các xe.
  - Xe rẽ trái không được dừng giữa dòng ngược chiều: mọi cách cho phép điều đó đều đã gây va chạm hoặc kẹt cứng khi thử.
  - Cấp đường qua ngã tư (`VehicleSpawner.Passage.cs`): xe chưa qua vạch thì xe đi thẳng/rẽ phải được xét trước xe rẽ trái. Không bắt rẽ trái chờ khoảng trống trong dòng ngược chiều: thử chờ trống 3 s thì rẽ trái phải chờ tới 240 s và chặn cả làn.
- `LaneManager`: định nghĩa waypoint cho các làn và hướng rẽ.
- Ban đầu xe là khối hộp có màu. Có model thật thì thay sau.

### Metrics
- `TrafficMetrics`: theo từng hướng tính số xe đang chờ (queue length), thời gian chờ trung bình, số xe đã qua ngã tư (throughput).

### Camera
- 1–4 camera trên cột đèn cao khoảng 6–8 m, nhìn xuống ngã tư.
- `CameraCapture` (trên `Cam_N/S/E/W`): camera để disabled, render ra RenderTexture (mặc định 1280x720), đọc về bằng `AsyncGPUReadback`, mã hóa JPEG bằng `ImageConversion.EncodeArrayToJPG` trên thread pool.
  - Realtime: camera đang có client lấy ảnh thì tự render liên tục ở nền (tối đa `streamMaxFps`, readback bất đồng bộ). Không ai lấy trong `streamIdleTimeout` giây thì ngừng.
  - Sync: render theo từng yêu cầu. Render hết các camera rồi mới readback, GPU chỉ phải chờ một lần.
- Ảnh phải tất định (cùng trạng thái mô phỏng thì ra cùng ảnh từng pixel). Không dùng hiệu ứng có nhiễu đổi theo frame: film grain, TAA, SSAO kiểu BlueNoise. `IntersectionBuilder.ConfigureRendererFeatures()` đặt SSAO = InterleavedGradient.

### World (ngày/đêm, thời tiết; thư mục `World/`, namespace `TrafficSim.World`)
Không đặt namespace `TrafficSim.Environment`: trong `TrafficSim.*`, tên đó sẽ che mất `System.Environment`.
- `TimeOfDay`: `hour` (0..24) và `speed` (số giờ trôi qua mỗi giây mô phỏng). Giờ trôi theo `Tick(dt)` nên sync vẫn tất định. Mặt trời mọc 6h ở hướng Đông, lặn 18h ở hướng Tây, quỹ đạo nghiêng về phía Nam theo `latitude`.
- `Weather`: `rain`, `fog`, `clouds`, `wetness` (0..1; `wetness` < 0 thì tự theo mưa). Có các preset `clear`, `cloudy`, `light_rain`, `rain`, `storm`, `fog`.
  - Mưa dùng ParticleSystem với seed cố định: một vùng thưa phủ cả cảnh, cộng một vùng dày trước mỗi camera (cách ống kính `focusNear` m).
  - Đổi lượng mưa thì hệ hạt được chạy lại ngay tới trạng thái ổn định, nên chụp ngay sau lệnh đã đúng thời tiết.
  - Sync: hạt chỉ rơi khi `step`.
- `WorldLighting` áp giờ và thời tiết lên cảnh. Material được nhân bản lúc chạy, asset không bị sửa.
  - Mặt trời luôn là main light (quyết định màu trời procedural), cường độ về ~0 khi lặn. Mặt trăng là directional phụ, bị che khi nhiều mây.
  - Ánh sáng môi trường lấy ambient SH gốc nhân theo ngày/đêm; sương mù nội suy theo thang log.
  - Ban đêm bật đèn đường (spot do `IntersectionBuilder` tạo), cửa sổ nhà (emission map 4x4 ô sáng ngẫu nhiên) và đèn xe (gắn lúc xe sinh ra). Đèn xe cũng bật khi mưa hoặc sương mù dày.
  - Mặt đường ướt thì tối và bóng hơn. Ban đêm cộng thêm EV qua một volume runtime.
  - Đèn đường: dọc các nhánh, cộng 4 đèn gắn chung cột đèn tín hiệu, có cần 4.5 m chiếu nghiêng vào lòng ngã tư (`JunctionLight_*`).
- Bầu trời HDRI (`Editor/SkyBuilder.cs`, shader `Assets/Shaders/SkyHDRI.shader`):
  - Nguồn: 2 ảnh pure sky của Poly Haven (CC0) trong `Assets/Textures/HDRI/Source/`, `kloofendal_48d_partly_cloudy_puresky` (trời quang) và `kloofendal_overcast_puresky` (âm u). Thiếu file thì tự quay về bầu trời procedural.
  - SkyBuilder xóa mặt trời trong ảnh, chuẩn hóa độ sáng, ghi `*_sky.exr`, import thành cubemap (specular convolution). Ánh sáng môi trường được tính thành SH từ chính điểm ảnh rồi lưu vào `WorldLighting.baseAmbientSH` / `overcastAmbientSH`. Lý do: bản build không có sẵn ambient probe lúc Awake, nên phải lưu sẵn thì Editor và build mới cho ảnh giống nhau.
  - Muốn đổi HDRI: xóa file `*_sky.exr` tương ứng rồi chạy lại Build Intersection.
  - Shader trộn ảnh quang/âm u theo mây, nhuộm cam lúc mặt trời thấp, chuyển sang trời đêm, tự vẽ đĩa mặt trời đúng hướng, hòa vào sương mù.
  - Phản chiếu mặc định là cubemap HDRI (đổi sang ảnh âm u khi mây ≥ 0.5), cường độ giảm về ban đêm.
- Asset thật (Poly Haven, CC0) trong `Assets/ThirdParty/PolyHaven/`, xử lý bằng `Editor/PropBuilder.cs`. Thiếu file thì tự quay về hình/texture procedural.
  - Texture bề mặt (2k): `asphalt_02` (mặt đường, nhuộm tối 0.58), `large_floor_tiles_02` (vỉa hè), `concrete_floor_02` (bó vỉa), `painted_plaster_wall` (detail map vữa trát chồng lên mặt tiền).
  - Bề mặt chỉ dùng màu, normal và AO; độ bóng để hằng số vì `WorldLighting` chỉnh `_Smoothness` khi ướt.
  - Prop (FBX 1k, prefab ở `Assets/Prefabs/Props/`, menu `TrafficSim/Build Props (Poly Haven)`): `potted_plant_02`, `planter_box_01` (sát mặt tiền), `metal_trash_can` (sát mép đường, đã bỏ nắp), `rollershutter_door` (ghép 3 tấm cho mỗi ô cửa 4 m tầng trệt, đóng theo `shutterClosedRatio`).
  - Bật/tắt bằng `IntersectionConfig.props` / `shutters`. Vị trí dùng RNG riêng nên bố cục nhà không đổi.
  - Cây trên Poly Haven quá nặng (0.3–4.7 triệu polygon), nên cây vẫn là procedural. Muốn dùng cây thật cần giảm polygon (vd. bằng Blender) trước.
  - Tải thêm asset: `https://api.polyhaven.com/files/<id>` → FBX 1k + các file trong `include` (giữ đường dẫn `textures/…`).
- Post-processing (`IntersectionBuilder.EnsurePostProcessing`, profile `Assets/Settings/IntersectionVolume.asset`): ACES, bloom, chỉnh màu, white balance, vignette 0.2, chromatic aberration 0.06.

### Server (Python API)
- `SimServer`: TCP server, port mặc định 9000 (đọc từ tham số dòng lệnh `-port`).
- Giao thức: mỗi message gồm 4 byte độ dài (uint32 big-endian) + payload. Request là JSON `{"cmd": ..., ...params}`. Response là JSON, lỗi thì trả `{"ok": false, "error": ...}`. Frame ảnh trả về gồm một message JSON header, theo sau là N message JPEG theo đúng thứ tự trong header.
- Lệnh:
  | cmd | params | trả về |
  |---|---|---|
  | `ping` | – | `{"ok": true}` |
  | `reset` | `seed`, `spawn_rate` {N,S,E,W}, `vehicle_weights` {car, suv, motorbike, bus, truck} | state |
  | `set_mode` | `mode`: `"auto"` hoặc `"external"` | ok |
  | `set_phase` | `phase`: `"NS_GREEN"` hoặc `"EW_GREEN"` (tự chuyển sang external) | ok |
  | `set_spawn_rate` | `spawn_rate` {N,S,E,W} | ok |
  | `step` | `dt` (giây, chỉ dùng ở chế độ sync) | state |
  | `get_state` | – | state |
  | `get_cameras` | – | `cameras` [{name, width, height}] |
  | `set_time_of_day` | `hour` (0..24), `speed` (giờ / giây mô phỏng) | `time_of_day` |
  | `set_weather` | `preset`, `rain`, `fog`, `clouds`, `wetness` (0..1; `wetness` < 0 hoặc null = theo mưa) | `weather` |
  | `get_frame` | `camera` (tên hoặc viết tắt `N`), `quality`, `state` (bool) | header + 1 JPEG |
  | `get_frames` | `cameras` (list, bỏ trống = tất cả), `quality`, `state` (bool), `boxes` (bool, chỉ sync) | header `{"frames": [...]}` + N JPEG |
- state gồm: `phase`, `phase_time`, `phase_remaining` (null khi external và không có lệnh đổi pha), `mode`, `sync`. Theo từng hướng {N,S,E,W}: `queue`, `wait` (thời gian chờ của xe đang đứng), `avg_wait`, `throughput`, `flow` (xe/giờ), `spawn_rate`. Tổng: `avg_wait_all`, `throughput_all`, `vehicles`, `sim_time`. Môi trường: `time_of_day` {hour, speed, sun_elevation, daylight, lights_on} và `weather` {rain, fog, clouds, wetness}.
- Lệnh của mỗi client được xử lý và trả lời đúng thứ tự gửi.
- Chế độ **sync** (`-sync`): `Time.timeScale = 0`, mỗi lần `step(dt)` thì mô phỏng chạy đúng dt rồi dừng (chạy tất định, chụp frame đồng bộ với bước mô phỏng).
- Chế độ **realtime**: mô phỏng chạy liên tục, API đọc trạng thái hoặc frame bất kỳ lúc nào.
- Tham số dòng lệnh: `-port`, `-width`, `-height`, `-sync`, `-seed`, `-hour`, `-dayspeed`, `-weather <preset>`, `-rain`, `-fog`, `-clouds`.
- Xử lý network trên thread riêng, đưa lệnh vào hàng đợi rồi thực thi trên main thread.

### Python client (thư mục `python/` ở gốc project, ngoài `Assets/`)
- `python/trafficsim/client.py`: class `TrafficSimClient` bọc các lệnh trên. `get_frame()` trả numpy array (BGR, dùng được ngay với OpenCV). `get_frames()` trả dict `{tên camera: ảnh}`, các ảnh được giải mã song song.
- `python/examples/view_stream.py`: hiển thị stream camera bằng OpenCV (`--camera all` cho lưới 2x2, `--dt` cho chế độ sync), kèm thông tin pha đèn và queue.
- `python/examples/test_api.py`: test nhanh mọi lệnh (`--sync` để kiểm tra chạy tất định).
- `python/examples/export_yolo.py`: xuất dataset YOLO (ảnh + nhãn, `data.yaml`, `.zip`) cho Roboflow; `--preview N` để vẽ hộp xem thử. Nhãn lấy từ `boxes` của `get_frames`, do `Camera/BoxLabeler.cs` tính bằng cách chiếu đỉnh mesh xe (model xe phải bật Read/Write). Hộp là cả thân xe cắt theo khung ảnh; xe bị xe khác che quá `--min-visible` thì bỏ. Chưa xét cây, cột che khuất.
- Môi trường Python: `python/.venv` (numpy, opencv-python; xem `python/requirements.txt`).

### Build và chạy
- `Editor/LinuxBuilder.cs`: menu `TrafficSim/Build Linux` (thêm bản Development), hoặc dòng lệnh `-batchmode -quit -executeMethod TrafficSim.EditorTools.LinuxBuilder.BuildCli`. Kết quả ra `Builds/Linux/TrafficSim.x86_64`. Builder cũng đặt Player Settings: chạy cả khi mất focus, cửa sổ 1280x720, Vulkan trước OpenGL, Mono.
- `./run_sim.sh [--headless] [--log] [-sync] [-seed N] [-port N] [-width W -height H]`: chạy app trên RTX 3050. `--headless` = `-batchmode`, không mở cửa sổ nhưng camera vẫn render. Chạy nhiều instance được nếu mỗi cái dùng port khác nhau.
- Tốc độ đo được trên RTX 3050 với camera 720p: 1 camera ~30 fps, 4 camera ~25 lượt/s (realtime) và ~17 lượt/s (sync, gồm cả step). Giới hạn chính là CPU nén JPEG (~13 ms mỗi ảnh).

## Lộ trình
Giai đoạn 1–6 đã xong (đã test trong Editor và bằng bản build Linux). Giai đoạn 7 (tùy chọn): đã làm ngày/đêm, thời tiết, bầu trời HDRI, post-processing, texture PBR và prop thật; cây vẫn procedural.

1. **Hình học ngã tư:** Editor script sinh mặt đường 4 nhánh (mặc định 2 làn vào + 2 làn ra mỗi nhánh, tham số hóa trong `IntersectionConfig`), vạch kẻ, vạch dừng, vỉa hè, 4 cột đèn, camera trên cột. Lưu scene `Intersection.unity`.
2. **Đèn tín hiệu:** `TrafficLightController` và `TrafficLight`, chạy chế độ Auto trong Play mode.
3. **Xe:** `LaneManager`, `VehicleSpawner`, `Vehicle`. Xe chạy, dừng đèn đỏ, không va chạm, có rẽ.
4. **Metrics:** `TrafficMetrics` và overlay debug (UI) hiển thị pha và queue.
5. **Camera và Server:** `CameraCapture`, `SimServer`, Python client cùng `view_stream.py`. Test trong Editor Play mode.
6. **Build Linux:** cấu hình build, test app độc lập với Python.
7. **Đồ họa:** asset thật, HDRI, post-processing, ngày/đêm, thời tiết (tùy chọn).

## Lưu ý đã biết
- Scene view bị ám đỏ hồng là do Editor chạy OpenGL 4.5 trên driver Mesa của Intel iGPU. Mở Editor bằng `run_unity_nvidia.sh` (RTX 3050 + Vulkan) thì hết. Nếu lỗi này xuất hiện lại, nghĩa là Editor đang chạy trên Intel.
- Lần build đầu mất khoảng 5 phút để biên dịch shader Vulkan và OpenGL, các lần sau khoảng 10 giây nhờ cache.
- Lần đầu lấy ảnh sau khi app khởi động có thể chậm vài giây vì Vulkan phải biên dịch pipeline.
- Hiệu năng mô phỏng xe: lưu lượng vượt sức chứa ngã tư (khoảng 0.4 xe/s mỗi hướng với pha 20/3/2) thì hàng chờ dài tới `maxVehicles`. Scene mặc định 0.42 xe/s mỗi hướng, `maxVehicles` = 120: vẫn ùn nhưng không quá đông cho YOLO. Ở 300 xe, mỗi bước 0.05 s mất khoảng 12 ms (Editor), trước khi tối ưu là khoảng 50 ms. Editor đạt ~30 fps ở 300 xe.
  - Cửa sổ `TrafficSim/Camera Preview` render lại 4 camera 720p mỗi lần cập nhật, nên giới hạn ở ô `FPS` (mặc định 10). Để render mỗi frame thì Editor từng tụt còn ~11 fps. `Maximum Allowed Timestep` = 0.1 (ProjectSettings/TimeManager) để tránh vòng xoáy: frame chậm → nhiều bước con → frame chậm hơn (từng tụt còn 3 fps). Đổi lại, khi quá tải thì thời gian mô phỏng chạy chậm hơn thời gian thực.
