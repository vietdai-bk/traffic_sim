#!/usr/bin/env bash
# Chạy app TrafficSim đã build trên GPU NVIDIA (PRIME render offload).
#
#   ./run_sim.sh                         # realtime, port 9000, cửa sổ 1280x720
#   ./run_sim.sh -sync -seed 1           # chế độ sync (Python gọi step)
#   ./run_sim.sh -port 9001 -width 1920 -height 1080
#   ./run_sim.sh --headless              # không mở cửa sổ (-batchmode), camera vẫn render
#   ./run_sim.sh --log                   # in log của Unity ra terminal
#
# Mọi tham số khác được chuyển nguyên cho app: -port, -width, -height (độ phân giải camera), -sync, -seed,
# cùng tham số của Unity như -screen-width 960 -screen-height 540 (kích thước cửa sổ).
set -e
DIR="$(cd "$(dirname "$0")" && pwd)"
APP="${TRAFFICSIM_APP:-$DIR/Builds/Linux/TrafficSim.x86_64}"
[ -x "$APP" ] || { echo "Không thấy $APP. Build trước: Unity menu TrafficSim/Build Linux" >&2; exit 1; }

export __NV_PRIME_RENDER_OFFLOAD=1
export __GLX_VENDOR_LIBRARY_NAME=nvidia
export __VK_LAYER_NV_optimus=NVIDIA_only

ARGS=()
for a in "$@"; do
  case "$a" in
    --headless) ARGS+=(-batchmode) ;;
    --log) ARGS+=(-logFile -) ;;
    *) ARGS+=("$a") ;;
  esac
done

# Ring buffer lệnh GPU (byte); mặc định quá nhỏ khi render 4 camera, Vulkan báo "Ran out of Graphics Ring Buffer space".
GFX_RING_BUFFER_SIZE="${GFX_RING_BUFFER_SIZE:-67108864}"   # 64 MB

exec "$APP" -gfx-ring-buffer-size "$GFX_RING_BUFFER_SIZE" "${ARGS[@]}"
