#!/usr/bin/env bash
# Mở Unity Editor cho project này trên GPU NVIDIA (PRIME render offload).
# Máy đang ở chế độ prime-select "on-demand": mặc định mọi app chạy trên Intel iGPU,
# chỉ app được đặt các biến dưới đây mới dùng RTX 3050.
set -e
UNITY="${UNITY:-$HOME/Unity/Hub/Editor/6000.3.27f2/Editor/Unity}"
PROJECT="$(cd "$(dirname "$0")" && pwd)"

export __NV_PRIME_RENDER_OFFLOAD=1            # OpenGL + Vulkan: render trên NVIDIA
export __GLX_VENDOR_LIBRARY_NAME=nvidia       # OpenGL (GLX) dùng driver NVIDIA
export __VK_LAYER_NV_optimus=NVIDIA_only      # Vulkan chỉ thấy GPU NVIDIA

# Ring buffer lệnh GPU (byte); mặc định quá nhỏ khi render 4 camera, Vulkan báo "Ran out of Graphics Ring Buffer space".
GFX_RING_BUFFER_SIZE="${GFX_RING_BUFFER_SIZE:-67108864}"   # 64 MB

exec "$UNITY" -projectPath "$PROJECT" -gfx-ring-buffer-size "$GFX_RING_BUFFER_SIZE" "$@"
