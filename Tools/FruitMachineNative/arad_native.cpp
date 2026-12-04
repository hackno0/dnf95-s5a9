#include "arad_native.h"
#include "fruit_ui.h"
#include <cstdint>
#include <cstring>
#include <cstdio>
#include <atomic>

namespace {

constexpr uintptr_t kDefaultImageBase         = 0x00400000u;
constexpr uintptr_t kVaGetGameStateManager    = 0x02330FF0u;
constexpr uintptr_t kVaGetCurrentScene        = 0x028FBEC0u;
constexpr uintptr_t kVaEventBarFindButton     = 0x02623CE0u;
constexpr uintptr_t kVaEventBarSetButton      = 0x026268F0u;
constexpr uintptr_t kVaBtn1186ClickHandler    = 0x0262B950u;
constexpr uintptr_t kVaEventBarSingleton      = 0x062D9CA0u;
constexpr uintptr_t kVaEventBarInitFlag       = 0x062D9D8Cu;
constexpr uint32_t  kFruitHudButtonId         = 1186u;

using FnGetGameStateManager = void* (__cdecl*)();
using FnGetCurrentScene     = int (__attribute__((thiscall)) *)(void* mgr);
using FnFindButton          = void* (__attribute__((thiscall)) *)(void* bar, uint32_t id);
using FnSetButton           = void (__attribute__((thiscall)) *)(void* bar, uint32_t show, uint32_t id);

std::atomic<bool> g_aradReady{false};
std::atomic<bool> g_btnHookInstalled{false};
uintptr_t g_slide = 0;
BYTE g_origBtnBytes[5]{};

void LogNativeLine(const char* msg) {
    char path[MAX_PATH]{};
    DWORD n = GetTempPathA(MAX_PATH - 40, path);
    if (n == 0) return;
    strcat(path, "dnf95_fruit_native.log");
    FILE* f = fopen(path, "a");
    if (!f) return;
    SYSTEMTIME st{};
    GetLocalTime(&st);
    fprintf(f, "[%02d:%02d:%02d.%03d] [arad_native] %s\n", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, msg);
    fclose(f);
}

bool IsCurrentProcessArad() {
    wchar_t path[MAX_PATH]{};
    DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (n == 0) return false;
    const wchar_t* base = wcsrchr(path, L'\\');
    base = base ? base + 1 : path;
    return _wcsicmp(base, L"ARAD.exe") == 0;
}

bool CheckBytes(uintptr_t addr, const BYTE* expected, size_t len) {
    MEMORY_BASIC_INFORMATION mbi{};
    if (!VirtualQuery(reinterpret_cast<const void*>(addr), &mbi, sizeof(mbi))) return false;
    if (mbi.State != MEM_COMMIT) return false;
    if ((mbi.Protect & (PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_READONLY | PAGE_READWRITE)) == 0) return false;
    if (reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize < addr + len) return false;
    return memcmp(reinterpret_cast<const void*>(addr), expected, len) == 0;
}

void __cdecl HookedBtn1186Click() {
    FruitUiToggle();
}

} // namespace

void AradNativeInit() {
    if (g_aradReady.load()) return;
    if (!IsCurrentProcessArad()) return;

    HMODULE mainMod = GetModuleHandleW(nullptr);
    if (!mainMod) return;
    uintptr_t imgBase = reinterpret_cast<uintptr_t>(mainMod);
    g_slide = imgBase - kDefaultImageBase;

    static const BYTE kProGetMgr[5]     = { 0xE9, 0x0B, 0x20, 0x5C, 0x00 };
    static const BYTE kProGetScene[11]  = { 0x55, 0x8B, 0xEC, 0x83, 0xEC, 0x08, 0x56, 0x8B, 0xF1, 0x8B, 0x0D };
    static const BYTE kProFindBtn[10]   = { 0x55, 0x8B, 0xEC, 0x83, 0xEC, 0x18, 0x56, 0x8D, 0x71, 0x04 };
    static const BYTE kProSetBtn[15]    = { 0x55, 0x8B, 0xEC, 0x80, 0x7D, 0x08, 0x00, 0x74, 0x0D, 0x8B, 0x45, 0x0C, 0x50, 0xE8, 0x2E };
    static const BYTE kProClick1186[6]  = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68 };
    static const BYTE kProClickTail[7]  = { 0x64, 0xA1, 0x00, 0x00, 0x00, 0x00, 0x50 };

    if (g_slide == 0) {
        if (!CheckBytes(kVaGetGameStateManager, kProGetMgr, sizeof(kProGetMgr))) {
            LogNativeLine("Prologue mismatch at GetGameStateManager 0x02330FF0; native HUD disabled.");
            return;
        }
    }
    if (!CheckBytes(kVaGetCurrentScene + g_slide, kProGetScene, sizeof(kProGetScene)) ||
        !CheckBytes(kVaEventBarFindButton + g_slide, kProFindBtn, sizeof(kProFindBtn)) ||
        !CheckBytes(kVaEventBarSetButton + g_slide, kProSetBtn, sizeof(kProSetBtn)) ||
        !CheckBytes(kVaBtn1186ClickHandler + g_slide, kProClick1186, sizeof(kProClick1186)) ||
        !CheckBytes(kVaBtn1186ClickHandler + g_slide + 10, kProClickTail, sizeof(kProClickTail))) {
        LogNativeLine("Prologue mismatch in ARAD.exe; native HUD hooks disabled.");
        return;
    }

    uintptr_t patchAddr = kVaBtn1186ClickHandler + g_slide;
    DWORD oldProt = 0;
    if (VirtualProtect(reinterpret_cast<void*>(patchAddr), 5, PAGE_EXECUTE_READWRITE, &oldProt)) {
        memcpy(g_origBtnBytes, reinterpret_cast<const void*>(patchAddr), 5);
        uintptr_t target = reinterpret_cast<uintptr_t>(&HookedBtn1186Click);
        int32_t rel = static_cast<int32_t>(target - (patchAddr + 5));
        BYTE jmp[5] = { 0xE9, 0, 0, 0, 0 };
        memcpy(&jmp[1], &rel, 4);
        memcpy(reinterpret_cast<void*>(patchAddr), jmp, 5);
        VirtualProtect(reinterpret_cast<void*>(patchAddr), 5, oldProt, &oldProt);
        FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<const void*>(patchAddr), 5);
        g_btnHookInstalled.store(true);
        LogNativeLine("Verified ARAD.exe prologues & patched 1186 click handler at 0x0262B950.");
    } else {
        LogNativeLine("VirtualProtect failed on 0x0262B950.");
        return;
    }

    g_aradReady.store(true);
}

void AradNativeShutdown() {
    if (g_btnHookInstalled.exchange(false)) {
        uintptr_t patchAddr = kVaBtn1186ClickHandler + g_slide;
        DWORD oldProt = 0;
        if (VirtualProtect(reinterpret_cast<void*>(patchAddr), 5, PAGE_EXECUTE_READWRITE, &oldProt)) {
            memcpy(reinterpret_cast<void*>(patchAddr), g_origBtnBytes, 5);
            VirtualProtect(reinterpret_cast<void*>(patchAddr), 5, oldProt, &oldProt);
            FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<const void*>(patchAddr), 5);
        }
    }
    g_aradReady.store(false);
}

bool AradIsInTown() {
    if (!g_aradReady.load()) return false;
    auto fnMgr = reinterpret_cast<FnGetGameStateManager>(kVaGetGameStateManager + g_slide);
    void* mgr = fnMgr();
    if (!mgr) return false;
    auto fnScene = reinterpret_cast<FnGetCurrentScene>(kVaGetCurrentScene + g_slide);
    return fnScene(mgr) == 1;
}

void AradSyncFruitHudButton(bool wantShow) {
    if (!g_aradReady.load()) return;
    if ((*(reinterpret_cast<const volatile BYTE*>(kVaEventBarInitFlag + g_slide)) & 1) == 0) return;

    void* bar = reinterpret_cast<void*>(kVaEventBarSingleton + g_slide);
    auto fnFind = reinterpret_cast<FnFindButton>(kVaEventBarFindButton + g_slide);
    void* btn = fnFind(bar, kFruitHudButtonId);
    bool currentlyShown = (btn != nullptr) &&
        (*(reinterpret_cast<const volatile BYTE*>(reinterpret_cast<const BYTE*>(btn) + 0x10)) != 0);

    if (currentlyShown != wantShow) {
        auto fnSet = reinterpret_cast<FnSetButton>(kVaEventBarSetButton + g_slide);
        fnSet(bar, wantShow ? 1u : 0u, kFruitHudButtonId);
    }
}
