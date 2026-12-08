#include "HostCandidate.h"

#include <cstdio>
#include <cstring>
#include <string>

namespace Meifeng {

namespace {

using GetBandFn = BOOL(WINAPI*)(HWND, PDWORD);

std::wstring MappingName(long long clientKey) {
    return L"Local\\MeifengWubi.HostRender." + std::to_wstring(clientKey);
}

std::wstring EventName(long long clientKey) {
    return L"Local\\MeifengWubi.HostRenderEvt." + std::to_wstring(clientKey);
}

struct BandEnumData {
    DWORD pid = 0;
    GetBandFn getBand = nullptr;
    DWORD best = 0;
};

BOOL CALLBACK BandEnumProc(HWND hwnd, LPARAM lParam) {
    auto* data = reinterpret_cast<BandEnumData*>(lParam);
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != data->pid) return TRUE;
    DWORD band = 0;
    if (data->getBand(hwnd, &band) && band > data->best) data->best = band;
    return TRUE;
}

// 每进程注册一次，类名带 PID，避免与其它实例冲突
ATOM EnsureHostClass() {
    static ATOM atom = 0;
    if (atom) return atom;
    wchar_t name[80];
    swprintf_s(name, L"MeifengWubiHostCandidate.%lu", GetCurrentProcessId());
    WNDCLASSEXW wc = {sizeof(wc)};
    wc.lpfnWndProc = HostCandidate::WndProc;
    wc.hInstance = g_hInst;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.lpszClassName = name;
    atom = RegisterClassExW(&wc);
    return atom;
}

}  // namespace

HostCandidate::~HostCandidate() { Stop(); }

bool HostCandidate::ResolveApis() {
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    if (!user32) return false;
    createInBand_ = reinterpret_cast<CreateWindowInBandFn>(
        reinterpret_cast<void*>(GetProcAddress(user32, "CreateWindowInBand")));
    getBand_ = reinterpret_cast<GetWindowBandFn>(
        reinterpret_cast<void*>(GetProcAddress(user32, "GetWindowBand")));
    return createInBand_ && getBand_;
}

DWORD HostCandidate::QueryProcessBand() {
    static GetBandFn getBand = reinterpret_cast<GetBandFn>(
        reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"user32.dll"), "GetWindowBand")));
    if (!getBand) return 0;

    DWORD pid = GetCurrentProcessId();
    DWORD band = 0;
    HWND fg = GetForegroundWindow();
    if (fg) {
        DWORD fgPid = 0;
        GetWindowThreadProcessId(fg, &fgPid);
        if (fgPid == pid && getBand(fg, &band) && band > 1) return band;
    }
    BandEnumData data{pid, getBand, 0};
    EnumWindows(BandEnumProc, reinterpret_cast<LPARAM>(&data));
    return data.best;
}

bool HostCandidate::IsShellHostProcess() {
    wchar_t path[MAX_PATH] = {};
    if (!GetModuleFileNameW(nullptr, path, MAX_PATH)) return false;
    const wchar_t* base = wcsrchr(path, L'\\');
    base = base ? base + 1 : path;
    return _wcsicmp(base, L"SearchHost.exe") == 0 ||
           _wcsicmp(base, L"StartMenuExperienceHost.exe") == 0 ||
           _wcsicmp(base, L"ShellExperienceHost.exe") == 0;
}

bool HostCandidate::Start(long long clientKey, HWND messageHwnd) {
    if (!ResolveApis()) return false;
    // 普通程序不需要宿主贴图线程
    if (!IsShellHostProcess() && QueryProcessBand() <= 1) return false;
    messageHwnd_ = messageHwnd;
    clientKey_ = clientKey;
    if (!hitLockInit_) {
        InitializeCriticalSection(&hitLock_);
        hitLockInit_ = true;
    }
    // 共享内存由服务进程稍后创建；线程里轮询 Open
    return EnsureThread();
}

void HostCandidate::Stop() {
    StopThread();
    DestroyBandWindow();
    CloseShared();
    if (hitLockInit_) {
        DeleteCriticalSection(&hitLock_);
        hitLockInit_ = false;
    }
    messageHwnd_ = nullptr;
    clientKey_ = 0;
}

bool HostCandidate::TryOpenShared() {
    if (mapping_ && view_ && frameEvent_) return true;
    CloseShared();
    const size_t bytes = HostRender::MaxPayloadBytes();
    // 只 Open：服务端用 AppContainer ACL 创建，壳层进程才能看到
    mapping_ = OpenFileMappingW(FILE_MAP_READ, FALSE, MappingName(clientKey_).c_str());
    if (!mapping_) return false;
    view_ = MapViewOfFile(mapping_, FILE_MAP_READ, 0, 0, bytes);
    if (!view_) {
        CloseHandle(mapping_);
        mapping_ = nullptr;
        return false;
    }
    frameEvent_ = OpenEventW(SYNCHRONIZE, FALSE, EventName(clientKey_).c_str());
    if (!frameEvent_) {
        CloseShared();
        return false;
    }
    return true;
}

void HostCandidate::CloseShared() {
    if (view_) {
        UnmapViewOfFile(view_);
        view_ = nullptr;
    }
    if (mapping_) {
        CloseHandle(mapping_);
        mapping_ = nullptr;
    }
    if (frameEvent_) {
        CloseHandle(frameEvent_);
        frameEvent_ = nullptr;
    }
}

bool HostCandidate::EnsureThread() {
    if (thread_) return true;
    stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!stopEvent_) return false;
    thread_ = CreateThread(nullptr, 0, ThreadMain, this, 0, &threadId_);
    if (!thread_) {
        CloseHandle(stopEvent_);
        stopEvent_ = nullptr;
        return false;
    }
    return true;
}

void HostCandidate::StopThread() {
    if (!thread_) return;
    SetEvent(stopEvent_);
    // 唤醒可能卡在 GetMessage 的线程
    if (threadId_) PostThreadMessageW(threadId_, WM_QUIT, 0, 0);
    WaitForSingleObject(thread_, 3000);
    CloseHandle(thread_);
    thread_ = nullptr;
    threadId_ = 0;
    if (stopEvent_) {
        CloseHandle(stopEvent_);
        stopEvent_ = nullptr;
    }
}

DWORD WINAPI HostCandidate::ThreadMain(void* param) {
    auto* self = static_cast<HostCandidate*>(param);
    self->ThreadLoop();
    return 0;
}

void HostCandidate::ThreadLoop() {
    // 本线程建窗，消息泵与帧事件同线程处理
    MSG msg = {};
    PeekMessageW(&msg, nullptr, 0, 0, PM_NOREMOVE);

    // 等服务进程建好带 ACL 的共享内存
    while (!TryOpenShared()) {
        if (WaitForSingleObject(stopEvent_, 50) == WAIT_OBJECT_0) return;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) return;
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    HANDLE waits[] = {stopEvent_, frameEvent_};
    for (;;) {
        DWORD wr = MsgWaitForMultipleObjects(2, waits, FALSE, INFINITE, QS_ALLINPUT);
        if (wr == WAIT_OBJECT_0) break;
        if (wr == WAIT_OBJECT_0 + 1) ApplyFrame();
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) return;
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    HideWindow();
    DestroyBandWindow();
}

void HostCandidate::ApplyFrame() {
    if (!view_) return;
    auto* header = static_cast<HostRender::Header*>(view_);
    if (header->magic != HostRender::kMagic || header->version != HostRender::kVersion) return;
    if (header->sequence == lastSequence_ && (header->flags & HostRender::kFlagVisible)) return;
    lastSequence_ = header->sequence;

    if ((header->flags & HostRender::kFlagVisible) == 0) {
        HideWindow();
        return;
    }
    if (header->width <= 0 || header->height <= 0 || header->stride == 0) return;
    if (static_cast<uint32_t>(header->width) * 4 > header->stride) return;
    const size_t pixels = static_cast<size_t>(header->stride) * static_cast<size_t>(header->height);
    if (pixels > HostRender::kMaxBufferBytes) return;
    if (header->hitCount > HostRender::kMaxHits) return;

    DWORD band = QueryProcessBand();
    // 壳层偶发读到 0：搜索常用 13，开始菜单常用 6
    if (band <= 1) band = IsShellHostProcess() ? 13 : 1;
    if (!EnsureWindow(band) && !(band != 6 && EnsureWindow(6)) && !(band != 1 && EnsureWindow(1))) return;

    // 更新可点区域
    EnterCriticalSection(&hitLock_);
    frameX_ = header->x;
    frameY_ = header->y;
    hits_.assign(reinterpret_cast<HostRender::HitRect*>(header + 1),
                 reinterpret_cast<HostRender::HitRect*>(header + 1) + header->hitCount);
    LeaveCriticalSection(&hitLock_);

    const auto* pixelsSrc = reinterpret_cast<const BYTE*>(header + 1) + sizeof(HostRender::HitRect) * HostRender::kMaxHits;

    if (!hdcMem_ || dibW_ != header->width || dibH_ != header->height) {
        if (dib_) DeleteObject(dib_);
        if (hdcMem_) DeleteDC(hdcMem_);
        dib_ = nullptr;
        hdcMem_ = nullptr;
        dibBits_ = nullptr;
        HDC screen = GetDC(nullptr);
        hdcMem_ = CreateCompatibleDC(screen);
        ReleaseDC(nullptr, screen);
        BITMAPINFO bmi = {};
        bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = header->width;
        bmi.bmiHeader.biHeight = -header->height;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = BI_RGB;
        dib_ = CreateDIBSection(hdcMem_, &bmi, DIB_RGB_COLORS, &dibBits_, nullptr, 0);
        if (!dib_ || !dibBits_) return;
        SelectObject(hdcMem_, dib_);
        dibW_ = header->width;
        dibH_ = header->height;
    }

    for (int y = 0; y < header->height; ++y) {
        memcpy(static_cast<BYTE*>(dibBits_) + y * header->width * 4, pixelsSrc + y * header->stride,
               static_cast<size_t>(header->width) * 4);
    }

    POINT dst = {header->x, header->y};
    SIZE size = {header->width, header->height};
    POINT src = {0, 0};
    BLENDFUNCTION blend = {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
    UpdateLayeredWindow(hwnd_, nullptr, &dst, &size, hdcMem_, &src, 0, &blend, ULW_ALPHA);
    ShowWindow(hwnd_, SW_SHOWNOACTIVATE);
    // 同 Band 内再抬一次，避免被宿主自己的弹出层盖住
    SetWindowPos(hwnd_, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}

void HostCandidate::HideWindow() {
    if (hwnd_) ShowWindow(hwnd_, SW_HIDE);
}

bool HostCandidate::EnsureWindow(DWORD band) {
    if (hwnd_ && currentBand_ == band) return true;
    DestroyBandWindow();

    classAtom_ = EnsureHostClass();
    if (!classAtom_) return false;

    HWND owner = nullptr;
    HWND fg = GetForegroundWindow();
    if (fg) {
        DWORD pid = 0;
        GetWindowThreadProcessId(fg, &pid);
        if (pid == GetCurrentProcessId()) owner = fg;
    }

    const DWORD ex = WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
    hwnd_ = createInBand_(ex, classAtom_, L"", WS_POPUP, 0, 0, 1, 1, owner, nullptr, g_hInst, nullptr, band);
    // 部分宿主拒绝非 0 band，退回默认 band
    if (!hwnd_ && band != 0) {
        hwnd_ = createInBand_(ex, classAtom_, L"", WS_POPUP, 0, 0, 1, 1, owner, nullptr, g_hInst, nullptr, 0);
        band = 0;
    }
    if (!hwnd_) return false;
    SetWindowLongPtrW(hwnd_, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
    currentBand_ = band;
    return true;
}

void HostCandidate::DestroyBandWindow() {
    if (hwnd_) {
        DestroyWindow(hwnd_);
        hwnd_ = nullptr;
    }
    currentBand_ = 0;
    if (dib_) {
        DeleteObject(dib_);
        dib_ = nullptr;
    }
    if (hdcMem_) {
        DeleteDC(hdcMem_);
        hdcMem_ = nullptr;
    }
    dibBits_ = nullptr;
    dibW_ = dibH_ = 0;
}

void HostCandidate::OnClick(int x, int y) {
    int index = -1;
    EnterCriticalSection(&hitLock_);
    for (size_t i = 0; i < hits_.size(); ++i) {
        const auto& r = hits_[i];
        if (x >= r.x && x < r.x + r.w && y >= r.y && y < r.y + r.h) {
            index = static_cast<int>(i);
            break;
        }
    }
    LeaveCriticalSection(&hitLock_);
    if (index < 0 || !messageHwnd_) return;
    PostMessageW(messageHwnd_, WM_MEIFENG_HOST_CLICK, static_cast<WPARAM>(index), 0);
}

LRESULT CALLBACK HostCandidate::WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    auto* self = reinterpret_cast<HostCandidate*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if (self && msg == WM_LBUTTONUP) {
        self->OnClick(static_cast<short>(LOWORD(lParam)), static_cast<short>(HIWORD(lParam)));
        return 0;
    }
    if (self && msg == WM_SETCURSOR) {
        SetCursor(LoadCursorW(nullptr, IDC_HAND));
        return TRUE;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

}  // namespace Meifeng
