#pragma once

#include "Globals.h"
#include "HostRenderShared.h"

#include <vector>

namespace Meifeng {

// 开始菜单 / 任务栏搜索等壳层 Band 高于普通顶置窗：候选必须在宿主进程内用 CreateWindowInBand 画
// 服务进程把预乘 Alpha 位图写入共享内存，本类在本进程建 Band 分层窗贴上去
class HostCandidate {
public:
    HostCandidate() = default;
    ~HostCandidate();

    HostCandidate(const HostCandidate&) = delete;
    HostCandidate& operator=(const HostCandidate&) = delete;

    // 激活时启动消费线程；共享内存由服务进程创建（带 AppContainer ACL），本侧只 Open
    bool Start(long long clientKey, HWND messageHwnd);
    void Stop();

    // 查询当前进程窗口的最高 Band（>1 表示需要宿主渲染）
    static DWORD QueryProcessBand();
    // 开始菜单 / 搜索等壳层进程：即使 Band 暂时读到 0 也走宿主贴图
    static bool IsShellHostProcess();

    static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

private:
    using CreateWindowInBandFn = HWND(WINAPI*)(DWORD, ATOM, LPCWSTR, DWORD, int, int, int, int, HWND, HMENU,
                                               HINSTANCE, LPVOID, DWORD);
    using GetWindowBandFn = BOOL(WINAPI*)(HWND, PDWORD);

    bool ResolveApis();
    bool TryOpenShared();
    void CloseShared();
    bool EnsureThread();
    void StopThread();
    static DWORD WINAPI ThreadMain(void* param);
    void ThreadLoop();
    void ApplyFrame();
    void HideWindow();
    bool EnsureWindow(DWORD band);
    void DestroyBandWindow();
    void OnClick(int x, int y);

    CreateWindowInBandFn createInBand_ = nullptr;
    GetWindowBandFn getBand_ = nullptr;
    ATOM classAtom_ = 0;
    long long clientKey_ = 0;

    HANDLE mapping_ = nullptr;
    void* view_ = nullptr;
    HANDLE frameEvent_ = nullptr;
    HANDLE stopEvent_ = nullptr;
    HANDLE thread_ = nullptr;
    DWORD threadId_ = 0;

    HWND messageHwnd_ = nullptr;
    HWND hwnd_ = nullptr;
    DWORD currentBand_ = 0;
    uint32_t lastSequence_ = 0;

    HDC hdcMem_ = nullptr;
    HBITMAP dib_ = nullptr;
    void* dibBits_ = nullptr;
    int dibW_ = 0;
    int dibH_ = 0;

    CRITICAL_SECTION hitLock_{};
    bool hitLockInit_ = false;
    std::vector<HostRender::HitRect> hits_;
    int frameX_ = 0;
    int frameY_ = 0;
};

// 候选点击：wParam = 页内序号，由消息窗转到管道
constexpr UINT WM_MEIFENG_HOST_CLICK = WM_APP + 0x4D47;

}  // namespace Meifeng
