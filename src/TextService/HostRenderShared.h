#pragma once

#include <cstdint>

// 服务进程 ↔ 宿主进程内候选窗的共享内存布局（与 C# HostRenderBridge 一致）
namespace Meifeng::HostRender {

constexpr uint32_t kMagic = 0x5248464Du;  // 'MFHR'
constexpr uint32_t kVersion = 1;
constexpr uint32_t kFlagVisible = 1u;
// 像素区上限：约 8MB BGRA，开始菜单候选条远小于此
constexpr uint32_t kMaxBufferBytes = 8u * 1024u * 1024u;
constexpr uint32_t kMaxHits = 32;

#pragma pack(push, 1)
struct HitRect {
    int32_t x;
    int32_t y;
    int32_t w;
    int32_t h;
};

struct Header {
    uint32_t magic;
    uint32_t version;
    uint32_t sequence;
    uint32_t flags;
    int32_t x;
    int32_t y;
    int32_t width;
    int32_t height;
    uint32_t stride;
    uint32_t hitCount;
};
#pragma pack(pop)

inline constexpr size_t MaxPayloadBytes() {
    return sizeof(Header) + sizeof(HitRect) * kMaxHits + kMaxBufferBytes;
}

}  // namespace Meifeng::HostRender
