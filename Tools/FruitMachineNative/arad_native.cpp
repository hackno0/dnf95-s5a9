#include "arad_native.h"
#include "dragon_ani_table.h"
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

// 安徒恩团队频道入口卡片（Channel 19, type 0x17）前置任务检查跳转与锁定提示弹窗补丁
constexpr uintptr_t kVaAntonRaidFilter        = 0x01713566u;
constexpr uintptr_t kDefault95JpBase          = 0x10000000u;
constexpr uintptr_t kRva95JpAntonElseJmp      = 0x0001E678u;
constexpr uintptr_t kVaAntonGetStrPopup       = 0x017147C3u;
constexpr uintptr_t kVaAntonLoopContinue      = 0x017147DCu;
// 变身外形加载 & 紫烟特效派发（抑制龙袍变身/解除紫烟并直接挂接全职业原生 transition .ani）
constexpr uintptr_t kVaLoadDisguiseFormA      = 0x02A94A00u;
constexpr uintptr_t kVaLoadDisguiseFormB      = 0x02A94D30u;
constexpr uintptr_t kVaSpawnDisguiseSmoke     = 0x02A9A030u;
constexpr uintptr_t kVaLoadAni                = 0x01948ED0u;
constexpr uintptr_t kVaCopySharedAni          = 0x02601130u;
constexpr uintptr_t kVaSharedAniDtor          = 0x03A1ADC0u;
constexpr uintptr_t kVaResetAni               = 0x03A70430u;

struct SharedAni {
    void* raw;
    void* ctrl;
};

using FnGetGameStateManager = void* (__cdecl*)();
using FnGetCurrentScene     = int (__attribute__((thiscall)) *)(void* mgr);
using FnFindButton          = void* (__attribute__((thiscall)) *)(void* bar, uint32_t id);
using FnSetButton           = void (__attribute__((thiscall)) *)(void* bar, uint32_t show, uint32_t id);
using FnLoadDisguiseForm    = void* (__attribute__((thiscall)) *)(void* renderObj, void* out, int type, int id);
using FnSpawnDisguiseSmoke  = void (__attribute__((thiscall)) *)(void* renderObj);
using FnLoadAni             = SharedAni* (__cdecl *)(SharedAni* out, const wchar_t* path, int unk1, int unk2);
using FnResetAni            = void (__attribute__((thiscall)) *)(void* aniRaw, int resetFlag);
using FnCopySharedAni       = SharedAni* (__attribute__((thiscall)) *)(SharedAni* dst, const SharedAni* src);
using FnSharedAniDtor       = void (__attribute__((thiscall)) *)(SharedAni* p);
using FnAddParticle         = void (__attribute__((thiscall)) *)(
    void* renderObj, uint32_t kind, void* aniRaw, void* aniCtrl,
    uint32_t a4, uint32_t a5, uint32_t a6, uint32_t a7,
    uint32_t a8, uint32_t a9, uint32_t a10, uint32_t a11,
    float scale, uint32_t a13);

struct DragonRenderSlot {
    void*    renderObj;
    uint32_t pendingId;
    DWORD    pendingTick;
    uint32_t activeId;
    uint32_t lastDragonId;
    DWORD    lastUsedTick;
};

std::atomic<bool> g_aradReady{false};
std::atomic<bool> g_btnHookInstalled{false};
std::atomic<bool> g_antonPatched{false};
std::atomic<bool> g_antonPopupPatched{false};
std::atomic<bool> g_dragonHooksInstalled{false};
uintptr_t g_slide = 0;
BYTE g_origBtnBytes[5]{};
BYTE g_origAntonByte = 0x75;
uintptr_t g_antonPopupPtrAddr = 0;
uintptr_t g_origAntonPopupTarget = 0;
BYTE g_origLoadFormABytes[5]{};
BYTE g_origLoadFormBBytes[5]{};
BYTE g_origSmokeBytes[5]{};
BYTE* g_trampPage = nullptr;
FnLoadDisguiseForm g_origLoadFormA = nullptr;
FnLoadDisguiseForm g_origLoadFormB = nullptr;
FnSpawnDisguiseSmoke g_origSpawnDisguiseSmoke = nullptr;
bool g_dragonCsReady = false;
CRITICAL_SECTION g_dragonCs{};
DragonRenderSlot g_dragonSlots[64]{};
std::atomic<int> g_dragonLogCount{0};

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

DragonRenderSlot* FindOrAllocSlot(void* renderObj, bool createIfMissing) {
    DWORD now = GetTickCount();
    DragonRenderSlot* oldest = nullptr;
    for (auto& s : g_dragonSlots) {
        if (s.renderObj == renderObj) {
            s.lastUsedTick = now;
            return &s;
        }
        if (s.renderObj == nullptr && (!oldest || oldest->renderObj != nullptr)) {
            oldest = &s;
        } else if (oldest && oldest->renderObj != nullptr && (now - s.lastUsedTick) > (now - oldest->lastUsedTick)) {
            oldest = &s;
        }
    }
    if (!createIfMissing) return nullptr;
    if (!oldest) oldest = &g_dragonSlots[0];
    *oldest = DragonRenderSlot{ renderObj, 0, 0, 0, 0, now };
    return oldest;
}

void RecordPendingDisguise(void* renderObj, int type, int id) {
    if (!g_dragonCsReady || !renderObj || type != 2) return;
    const DragonTransitionEntry* entry = FindDragonTransition(static_cast<uint32_t>(id));
    EnterCriticalSection(&g_dragonCs);
    if (entry) {
        if (DragonRenderSlot* slot = FindOrAllocSlot(renderObj, true)) {
            slot->pendingId = static_cast<uint32_t>(id);
            slot->pendingTick = GetTickCount();
            slot->lastDragonId = static_cast<uint32_t>(id);
        }
    } else if (DragonRenderSlot* slot = FindOrAllocSlot(renderObj, false)) {
        slot->pendingId = 0;
    }
    LeaveCriticalSection(&g_dragonCs);
}

void* __attribute__((thiscall)) HookedLoadDisguiseFormA(void* renderObj, void* out, int type, int id) {
    RecordPendingDisguise(renderObj, type, id);
    return g_origLoadFormA(renderObj, out, type, id);
}

void* __attribute__((thiscall)) HookedLoadDisguiseFormB(void* renderObj, void* out, int type, int id) {
    RecordPendingDisguise(renderObj, type, id);
    return g_origLoadFormB(renderObj, out, type, id);
}

bool IsReadablePtr(const void* ptr, size_t len) {
    MEMORY_BASIC_INFORMATION mbi{};
    if (!ptr || !VirtualQuery(ptr, &mbi, sizeof(mbi))) return false;
    if (mbi.State != MEM_COMMIT) return false;
    if ((mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) != 0) return false;
    return reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize >= reinterpret_cast<uintptr_t>(ptr) + len;
}

void SpawnNativeDetachedAni(void* renderObj, const wchar_t* aniPathW) {
    if (!renderObj || !aniPathW || !aniPathW[0]) return;
    if (!IsReadablePtr(renderObj, sizeof(void*))) return;
    void** vtable = *reinterpret_cast<void***>(renderObj);
    if (!IsReadablePtr(vtable, 0x1A0u)) return;
    void* fnRawAdd = vtable[0x19Cu / sizeof(void*)];
    if (!fnRawAdd) return;

    auto fnLoadAni       = reinterpret_cast<FnLoadAni>(kVaLoadAni + g_slide);
    auto fnResetAni      = reinterpret_cast<FnResetAni>(kVaResetAni + g_slide);
    auto fnCopySharedAni = reinterpret_cast<FnCopySharedAni>(kVaCopySharedAni + g_slide);
    auto fnSharedAniDtor = reinterpret_cast<FnSharedAniDtor>(kVaSharedAniDtor + g_slide);
    auto fnAddParticle   = reinterpret_cast<FnAddParticle>(fnRawAdd);

    SharedAni loaded{ nullptr, nullptr };
    fnLoadAni(&loaded, aniPathW, 0, 0);
    if (loaded.raw != nullptr) {
        fnResetAni(loaded.raw, 1);
        SharedAni argCopy{ nullptr, nullptr };
        fnCopySharedAni(&argCopy, &loaded);
        fnAddParticle(renderObj, 0x2710u, argCopy.raw, argCopy.ctrl,
                      0u, 0u, 0u, 0u, 1u, 0u, 0u, 1u, 1.0f, 0u);
    }
    if (g_dragonLogCount.load() < 12) {
        g_dragonLogCount.fetch_add(1);
        char buf[160];
        snprintf(buf, sizeof(buf), "SpawnNativeDetachedAni renderObj=0x%p raw=0x%p ctrl=0x%p",
                 renderObj, loaded.raw, loaded.ctrl);
        LogNativeLine(buf);
    }
    if (loaded.ctrl != nullptr) {
        fnSharedAniDtor(&loaded);
    }
}

void __attribute__((thiscall)) HookedSpawnDisguiseSmoke(void* renderObj) {
    if (!renderObj || !g_dragonCsReady || !IsReadablePtr(renderObj, 0x13ECu)) {
        if (g_origSpawnDisguiseSmoke) g_origSpawnDisguiseSmoke(renderObj);
        return;
    }

    uint32_t curType = *reinterpret_cast<const volatile uint32_t*>(reinterpret_cast<const BYTE*>(renderObj) + 0x13E4u);
    uint32_t curId   = *reinterpret_cast<const volatile uint32_t*>(reinterpret_cast<const BYTE*>(renderObj) + 0x13E8u);
    DWORD now = GetTickCount();

    uint32_t applyId = 0;
    uint32_t activeId = 0;
    uint32_t lastDragonId = 0;
    EnterCriticalSection(&g_dragonCs);
    DragonRenderSlot* slot = FindOrAllocSlot(renderObj, false);
    if (slot) {
        if (slot->pendingId != 0 && (now - slot->pendingTick) < 2000u) {
            applyId = slot->pendingId;
            slot->pendingId = 0;
            slot->activeId = applyId;
        }
        activeId = slot->activeId;
        lastDragonId = slot->lastDragonId;
    }
    LeaveCriticalSection(&g_dragonCs);

    if (applyId != 0) {
        if (const DragonTransitionEntry* entry = FindDragonTransition(applyId)) {
            SpawnNativeDetachedAni(renderObj, entry->applyAniW);
            return;
        }
    }

    if (curType == 0) {
        const DragonTransitionEntry* cancelEntry = FindDragonTransition(curId);
        if (!cancelEntry && activeId != 0) {
            cancelEntry = FindDragonTransition(activeId);
        }
        if (!cancelEntry && lastDragonId != 0) {
            cancelEntry = FindDragonTransition(lastDragonId);
        }
        if (cancelEntry) {
            EnterCriticalSection(&g_dragonCs);
            if (DragonRenderSlot* s = FindOrAllocSlot(renderObj, false)) {
                s->activeId = 0;
                s->pendingId = 0;
                s->lastDragonId = 0;
            }
            LeaveCriticalSection(&g_dragonCs);
            SpawnNativeDetachedAni(renderObj, cancelEntry->cancelAniW);
            return;
        }
    }

    if (curType == 2 && FindDragonTransition(curId) != nullptr) {
        EnterCriticalSection(&g_dragonCs);
        if (DragonRenderSlot* s = FindOrAllocSlot(renderObj, true)) {
            s->activeId = curId;
        }
        LeaveCriticalSection(&g_dragonCs);
        return;
    }

    EnterCriticalSection(&g_dragonCs);
    if (DragonRenderSlot* s = FindOrAllocSlot(renderObj, false)) {
        s->activeId = 0;
    }
    LeaveCriticalSection(&g_dragonCs);

    if (g_origSpawnDisguiseSmoke) {
        g_origSpawnDisguiseSmoke(renderObj);
    }
}

bool InstallDetour5(uintptr_t addr, void* detourFn, BYTE* origBytes, BYTE* trampSlot, void** outOrigFn) {
    DWORD oldProt = 0;
    if (!VirtualProtect(reinterpret_cast<void*>(addr), 5, PAGE_EXECUTE_READWRITE, &oldProt)) {
        return false;
    }
    memcpy(origBytes, reinterpret_cast<const void*>(addr), 5);
    memcpy(trampSlot, origBytes, 5);
    uintptr_t resumeAddr = addr + 5u;
    int32_t trampRel = static_cast<int32_t>(resumeAddr - (reinterpret_cast<uintptr_t>(trampSlot) + 10u));
    trampSlot[5] = 0xE9;
    memcpy(&trampSlot[6], &trampRel, 4);

    int32_t hookRel = static_cast<int32_t>(reinterpret_cast<uintptr_t>(detourFn) - (addr + 5u));
    BYTE jmp[5] = { 0xE9, 0, 0, 0, 0 };
    memcpy(&jmp[1], &hookRel, 4);
    memcpy(reinterpret_cast<void*>(addr), jmp, 5);
    VirtualProtect(reinterpret_cast<void*>(addr), 5, oldProt, &oldProt);
    FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<const void*>(addr), 5);
    FlushInstructionCache(GetCurrentProcess(), trampSlot, 10);
    *outOrigFn = trampSlot;
    return true;
}

void RestorePatchBytes(uintptr_t addr, const BYTE* origBytes, size_t len) {
    DWORD oldProt = 0;
    if (VirtualProtect(reinterpret_cast<void*>(addr), len, PAGE_EXECUTE_READWRITE, &oldProt)) {
        memcpy(reinterpret_cast<void*>(addr), origBytes, len);
        VirtualProtect(reinterpret_cast<void*>(addr), len, oldProt, &oldProt);
        FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<const void*>(addr), len);
    }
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

    // 1) 安徒恩团队频道入口（Channel 19）取消未做完前置任务的隐藏限制
    static const BYTE kExpAntonFilter[7] = { 0x84, 0xDB, 0x75, 0x47, 0x83, 0xEC, 0x0C };
    uintptr_t antonFilterAddr = kVaAntonRaidFilter + g_slide;
    if (CheckBytes(antonFilterAddr, kExpAntonFilter, sizeof(kExpAntonFilter))) {
        uintptr_t jnzAddr = antonFilterAddr + 2u;
        DWORD oldProt2 = 0;
        if (VirtualProtect(reinterpret_cast<void*>(jnzAddr), 1, PAGE_EXECUTE_READWRITE, &oldProt2)) {
            g_origAntonByte = *reinterpret_cast<const BYTE*>(jnzAddr);
            *reinterpret_cast<BYTE*>(jnzAddr) = 0xEB;
            VirtualProtect(reinterpret_cast<void*>(jnzAddr), 1, oldProt2, &oldProt2);
            FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<const void*>(jnzAddr), 1);
            g_antonPatched.store(true);
            LogNativeLine("Patched Anton Raid Channel 19 visibility jump at 0x01713568.");
        } else {
            LogNativeLine("VirtualProtect failed on 0x01713568 (Anton Raid).");
        }
    } else {
        LogNativeLine("Anton Raid Channel 19 bytes mismatch; skipping patch.");
    }

    // 2) 龙袍变身/解除紫烟抑制 & 即时原生变身过渡特效（不打断移动）
    static const BYTE kProPushEbpStd[6] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68 };
    uintptr_t vaFormA = kVaLoadDisguiseFormA + g_slide;
    uintptr_t vaFormB = kVaLoadDisguiseFormB + g_slide;
    uintptr_t vaSmoke = kVaSpawnDisguiseSmoke + g_slide;
    if (CheckBytes(vaFormA, kProPushEbpStd, sizeof(kProPushEbpStd)) &&
        CheckBytes(vaFormB, kProPushEbpStd, sizeof(kProPushEbpStd)) &&
        CheckBytes(vaSmoke, kProPushEbpStd, sizeof(kProPushEbpStd)) &&
        CheckBytes(kVaLoadAni + g_slide, kProPushEbpStd, sizeof(kProPushEbpStd))) {
        if (!g_dragonCsReady) {
            InitializeCriticalSection(&g_dragonCs);
            g_dragonCsReady = true;
        }
        g_trampPage = reinterpret_cast<BYTE*>(VirtualAlloc(nullptr, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
        if (g_trampPage) {
            bool okA = InstallDetour5(vaFormA, reinterpret_cast<void*>(&HookedLoadDisguiseFormA), g_origLoadFormABytes, g_trampPage + 0, reinterpret_cast<void**>(&g_origLoadFormA));
            bool okB = InstallDetour5(vaFormB, reinterpret_cast<void*>(&HookedLoadDisguiseFormB), g_origLoadFormBBytes, g_trampPage + 16, reinterpret_cast<void**>(&g_origLoadFormB));
            bool okS = InstallDetour5(vaSmoke, reinterpret_cast<void*>(&HookedSpawnDisguiseSmoke), g_origSmokeBytes, g_trampPage + 32, reinterpret_cast<void**>(&g_origSpawnDisguiseSmoke));
            if (okA && okB && okS) {
                g_dragonHooksInstalled.store(true);
                LogNativeLine("Installed native Dragon Robe transition hooks (0x02A94A00, 0x02A94D30, 0x02A9A030).");

                // 3) 修复 95JP.dll 未完成安徒恩前置任务点击安徒恩卡片静默丢弃的问题，改为复用原生弹窗提示 0xB720
                HMODULE mod95 = GetModuleHandleW(L"95JP.dll");
                if (mod95) {
                    uintptr_t base95 = reinterpret_cast<uintptr_t>(mod95);
                    uintptr_t vaJmp = base95 + kRva95JpAntonElseJmp;
                    static const BYTE kExpIndirectJmp[2] = { 0xFF, 0x25 };
                    static const BYTE kExpPopupCall[5]   = { 0xE8, 0x28, 0x81, 0x6C, 0x02 };
                    if (CheckBytes(vaJmp, kExpIndirectJmp, 2) &&
                        CheckBytes(kVaAntonGetStrPopup + g_slide, kExpPopupCall, sizeof(kExpPopupCall))) {
                        uintptr_t ptrAddr = *reinterpret_cast<const uintptr_t*>(vaJmp + 2);
                        if (IsReadablePtr(reinterpret_cast<const void*>(ptrAddr), sizeof(uintptr_t))) {
                            uintptr_t curTarget = *reinterpret_cast<const uintptr_t*>(ptrAddr);
                            if (curTarget == (kVaAntonLoopContinue + g_slide)) {
                                BYTE* stub = g_trampPage + 64;
                                stub[0] = 0x6A; stub[1] = 0x00; // push 0
                                stub[2] = 0x68;
                                uint32_t msgId = 0x0000B720u;
                                memcpy(&stub[3], &msgId, 4);     // push 0xB720
                                stub[7] = 0xE9;
                                uintptr_t popupVa = kVaAntonGetStrPopup + g_slide;
                                int32_t relPopup = static_cast<int32_t>(popupVa - (reinterpret_cast<uintptr_t>(&stub[7]) + 5u));
                                memcpy(&stub[8], &relPopup, 4);  // jmp 0x017147C3
                                FlushInstructionCache(GetCurrentProcess(), stub, 12);

                                DWORD oldPtrProt = 0;
                                if (VirtualProtect(reinterpret_cast<void*>(ptrAddr), sizeof(uintptr_t), PAGE_READWRITE, &oldPtrProt)) {
                                    g_antonPopupPtrAddr = ptrAddr;
                                    g_origAntonPopupTarget = curTarget;
                                    *reinterpret_cast<uintptr_t*>(ptrAddr) = reinterpret_cast<uintptr_t>(stub);
                                    VirtualProtect(reinterpret_cast<void*>(ptrAddr), sizeof(uintptr_t), oldPtrProt, &oldPtrProt);
                                    g_antonPopupPatched.store(true);
                                    LogNativeLine("Patched 95JP.dll Anton locked click target -> native notice 0xB720 (0x017147C3).");
                                }
                            } else {
                                LogNativeLine("95JP.dll Anton else target mismatch; skipping notice patch.");
                            }
                        }
                    } else {
                        LogNativeLine("95JP.dll Anton branch signature mismatch; skipping notice patch.");
                    }
                } else {
                    LogNativeLine("95JP.dll not loaded during AradNativeInit; skipping Anton notice patch.");
                }
            } else {
                if (okA) RestorePatchBytes(vaFormA, g_origLoadFormABytes, 5);
                if (okB) RestorePatchBytes(vaFormB, g_origLoadFormBBytes, 5);
                if (okS) RestorePatchBytes(vaSmoke, g_origSmokeBytes, 5);
                VirtualFree(g_trampPage, 0, MEM_RELEASE);
                g_trampPage = nullptr;
                LogNativeLine("Failed installing one or more Dragon Robe hooks; rolled back.");
            }
        }
    } else {
        LogNativeLine("Prologue mismatch on Dragon Robe transition targets; purple smoke hook skipped.");
    }
}

void AradNativeShutdown() {
    if (g_antonPopupPatched.exchange(false) && g_antonPopupPtrAddr && g_origAntonPopupTarget) {
        DWORD oldPtrProt = 0;
        if (VirtualProtect(reinterpret_cast<void*>(g_antonPopupPtrAddr), sizeof(uintptr_t), PAGE_READWRITE, &oldPtrProt)) {
            *reinterpret_cast<uintptr_t*>(g_antonPopupPtrAddr) = g_origAntonPopupTarget;
            VirtualProtect(reinterpret_cast<void*>(g_antonPopupPtrAddr), sizeof(uintptr_t), oldPtrProt, &oldPtrProt);
        }
        g_antonPopupPtrAddr = 0;
        g_origAntonPopupTarget = 0;
    }
    if (g_dragonHooksInstalled.exchange(false)) {
        RestorePatchBytes(kVaLoadDisguiseFormA + g_slide, g_origLoadFormABytes, 5);
        RestorePatchBytes(kVaLoadDisguiseFormB + g_slide, g_origLoadFormBBytes, 5);
        RestorePatchBytes(kVaSpawnDisguiseSmoke + g_slide, g_origSmokeBytes, 5);
        g_origLoadFormA = nullptr;
        g_origLoadFormB = nullptr;
        g_origSpawnDisguiseSmoke = nullptr;
    }
    if (g_trampPage) {
        VirtualFree(g_trampPage, 0, MEM_RELEASE);
        g_trampPage = nullptr;
    }
    if (g_dragonCsReady) {
        DeleteCriticalSection(&g_dragonCs);
        g_dragonCsReady = false;
    }
    if (g_antonPatched.exchange(false)) {
        RestorePatchBytes(kVaAntonRaidFilter + g_slide + 2u, &g_origAntonByte, 1);
    }
    if (g_btnHookInstalled.exchange(false)) {
        RestorePatchBytes(kVaBtn1186ClickHandler + g_slide, g_origBtnBytes, 5);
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
