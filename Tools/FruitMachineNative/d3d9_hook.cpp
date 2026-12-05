#include "d3d9_hook.h"
#include "arad_native.h"
#include "fruit_ui.h"
#include "dragon_ui.h"
#include <d3d9.h>
#include <cstdio>
#include <cstring>
#include <atomic>
#include <cstdint>

namespace {

using FnDirect3DCreate9 = IDirect3D9* (WINAPI*)(UINT);
using FnReset           = HRESULT (STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRESENT_PARAMETERS*);
using FnPresent         = HRESULT (STDMETHODCALLTYPE*)(IDirect3DDevice9*, CONST RECT*, CONST RECT*, HWND, CONST RGNDATA*);

FnDirect3DCreate9 g_origDirect3DCreate9 = nullptr;
FnReset           g_origReset           = nullptr;
FnPresent         g_origPresent         = nullptr;
void**            g_patchedVtable       = nullptr;

IDirect3DStateBlock9* g_sbSaved   = nullptr;
IDirect3DStateBlock9* g_sbOverlay = nullptr;

HWND g_gameHwnd = nullptr;
WNDPROC g_origWndProc = nullptr;
std::atomic<bool> g_uiStarted{false};
std::atomic<bool> g_nativeInited{false};
std::atomic<bool> g_loggedFirstDraw{false};
std::atomic<bool> g_disableD3DOverlay{false};

bool g_cachedInTown = false;
DWORD g_lastTickMs = 0;
int g_cachedBbW = 0;
int g_cachedBbH = 0;

// 轻量帧率遥测：每 2 秒汇总一次到 %TEMP%\dnf95_fps_diag.log（上限 180 行）
LARGE_INTEGER g_qpcFreq{};
LARGE_INTEGER g_fpsWindowStart{};
int g_fpsFrames = 0;
double g_presentAccumMs = 0.0;
double g_overlayAccumUs = 0.0;
int g_fpsLogLines = 0;

void AppendLogFile(const char* fileName, const char* msg) {
    char path[MAX_PATH]{};
    DWORD n = GetTempPathA(MAX_PATH - 48, path);
    if (n == 0) return;
    strcat(path, fileName);
    FILE* f = fopen(path, "a");
    if (!f) return;
    SYSTEMTIME st{};
    GetLocalTime(&st);
    fprintf(f, "[%02d:%02d:%02d.%03d] %s\n", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, msg);
    fclose(f);
}

void LogNative(const char* msg) {
    AppendLogFile("dnf95_fruit_native.log", msg);
}

bool ReadDisableD3DOverlayIni() {
    wchar_t iniPath[MAX_PATH]{};
    DWORD n = GetModuleFileNameW(nullptr, iniPath, MAX_PATH);
    if (n == 0) return false;
    wchar_t* slash = wcsrchr(iniPath, L'\\');
    if (!slash) return false;
    wcscpy(slash + 1, L"FruitMachine.ini");
    return GetPrivateProfileIntW(L"Overlay", L"DisableD3DHook", 0, iniPath) != 0;
}

LRESULT CALLBACK HookedWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    if (g_cachedInTown) {
        if (FruitUiHandleWndProc(hwnd, msg, wParam, lParam)) {
            return 0;
        }
        if (DragonUiHandleWndProc(hwnd, msg, wParam, lParam)) {
            return 0;
        }
    }
    return CallWindowProcW(g_origWndProc, hwnd, msg, wParam, lParam);
}

void EnsureWndProcHooked(HWND hwnd) {
    if (!hwnd || !IsWindow(hwnd)) return;
    if (g_gameHwnd == hwnd && g_origWndProc) return;
    if (g_gameHwnd && g_origWndProc && IsWindow(g_gameHwnd)) {
        SetWindowLongPtrW(g_gameHwnd, GWLP_WNDPROC, (LONG_PTR)g_origWndProc);
    }
    g_gameHwnd = hwnd;
    g_origWndProc = (WNDPROC)SetWindowLongPtrW(hwnd, GWLP_WNDPROC, (LONG_PTR)HookedWndProc);
    char buf[128];
    snprintf(buf, sizeof(buf), "Hooked ARAD WndProc hwnd=0x%p orig=0x%p", (void*)hwnd, (void*)g_origWndProc);
    LogNative(buf);
}

void ReleaseStateBlocks() {
    if (g_sbSaved)   { g_sbSaved->Release();   g_sbSaved = nullptr; }
    if (g_sbOverlay) { g_sbOverlay->Release(); g_sbOverlay = nullptr; }
}

bool EnsureStateBlocks(IDirect3DDevice9* dev) {
    if (!dev) return false;
    if (!g_sbSaved) {
        if (FAILED(dev->CreateStateBlock(D3DSBT_ALL, &g_sbSaved)) || !g_sbSaved) {
            return false;
        }
    }
    if (!g_sbOverlay) {
        if (FAILED(dev->BeginStateBlock())) {
            return false;
        }
        dev->SetVertexShader(nullptr);
        dev->SetPixelShader(nullptr);
        dev->SetVertexDeclaration(nullptr);
        dev->SetRenderState(D3DRS_ZENABLE, D3DZB_FALSE);
        dev->SetRenderState(D3DRS_ZWRITEENABLE, FALSE);
        dev->SetRenderState(D3DRS_CULLMODE, D3DCULL_NONE);
        dev->SetRenderState(D3DRS_LIGHTING, FALSE);
        dev->SetRenderState(D3DRS_FOGENABLE, FALSE);
        dev->SetRenderState(D3DRS_SCISSORTESTENABLE, FALSE);
        dev->SetRenderState(D3DRS_ALPHATESTENABLE, FALSE);
        dev->SetRenderState(D3DRS_SRGBWRITEENABLE, FALSE);
        dev->SetRenderState(D3DRS_ALPHABLENDENABLE, TRUE);
        dev->SetRenderState(D3DRS_SRCBLEND, D3DBLEND_SRCALPHA);
        dev->SetRenderState(D3DRS_DESTBLEND, D3DBLEND_INVSRCALPHA);
        dev->SetRenderState(D3DRS_SEPARATEALPHABLENDENABLE, FALSE);
        dev->SetRenderState(D3DRS_COLORWRITEENABLE, 0x0Fu);
        dev->SetRenderState(D3DRS_BLENDOP, D3DBLENDOP_ADD);
        dev->SetRenderState(D3DRS_STENCILENABLE, FALSE);
        dev->SetTextureStageState(0, D3DTSS_COLOROP, D3DTOP_MODULATE);
        dev->SetTextureStageState(0, D3DTSS_COLORARG1, D3DTA_TEXTURE);
        dev->SetTextureStageState(0, D3DTSS_COLORARG2, D3DTA_DIFFUSE);
        dev->SetTextureStageState(0, D3DTSS_ALPHAOP, D3DTOP_MODULATE);
        dev->SetTextureStageState(0, D3DTSS_ALPHAARG1, D3DTA_TEXTURE);
        dev->SetTextureStageState(0, D3DTSS_ALPHAARG2, D3DTA_DIFFUSE);
        dev->SetTextureStageState(0, D3DTSS_TEXCOORDINDEX, 0);
        dev->SetTextureStageState(0, D3DTSS_TEXTURETRANSFORMFLAGS, D3DTTFF_DISABLE);
        dev->SetTextureStageState(1, D3DTSS_COLOROP, D3DTOP_DISABLE);
        dev->SetTextureStageState(1, D3DTSS_ALPHAOP, D3DTOP_DISABLE);
        dev->SetSamplerState(0, D3DSAMP_MINFILTER, D3DTEXF_LINEAR);
        dev->SetSamplerState(0, D3DSAMP_MAGFILTER, D3DTEXF_LINEAR);
        dev->SetSamplerState(0, D3DSAMP_MIPFILTER, D3DTEXF_NONE);
        dev->SetSamplerState(0, D3DSAMP_ADDRESSU, D3DTADDRESS_CLAMP);
        dev->SetSamplerState(0, D3DSAMP_ADDRESSV, D3DTADDRESS_CLAMP);
        dev->SetStreamSourceFreq(0, 1);
        if (FAILED(dev->EndStateBlock(&g_sbOverlay)) || !g_sbOverlay) {
            return false;
        }
    }
    return true;
}

void RenderOverlaysInPresent(IDirect3DDevice9* dev, bool drawDragon, bool drawFruit) {
    IDirect3DSurface9* bb = nullptr;
    if (SUCCEEDED(dev->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &bb)) && bb) {
        if (g_cachedBbW < 320 || g_cachedBbH < 240) {
            D3DSURFACE_DESC desc{};
            if (SUCCEEDED(bb->GetDesc(&desc))) {
                g_cachedBbW = (int)desc.Width;
                g_cachedBbH = (int)desc.Height;
            }
        }
    }
    if (g_cachedBbW < 320 || g_cachedBbH < 240 || !EnsureStateBlocks(dev)) {
        if (bb) bb->Release();
        return;
    }

    IDirect3DSurface9* curRt = nullptr;
    bool switchedRt = false;
    if (bb) {
        if (SUCCEEDED(dev->GetRenderTarget(0, &curRt)) && curRt != bb) {
            if (SUCCEEDED(dev->SetRenderTarget(0, bb))) {
                switchedRt = true;
            }
        }
    }

    if (SUCCEEDED(dev->BeginScene())) {
        g_sbSaved->Capture();
        g_sbOverlay->Apply();

        D3DVIEWPORT9 fullVp{ 0, 0, (DWORD)g_cachedBbW, (DWORD)g_cachedBbH, 0.0f, 1.0f };
        dev->SetViewport(&fullVp);

        if (drawDragon) DragonUiRender(dev, g_cachedBbW, g_cachedBbH);
        if (drawFruit)  FruitUiRender(dev, g_cachedBbW, g_cachedBbH);

        g_sbSaved->Apply();
        dev->EndScene();

        if (!g_loggedFirstDraw.exchange(true)) {
            char buf[160];
            snprintf(buf, sizeof(buf),
                     "First Present StateBlock+VB overlay drawn! backbuf=%dx%d dragon=%d fruit=%d",
                     g_cachedBbW, g_cachedBbH, (int)drawDragon, (int)drawFruit);
            LogNative(buf);
        }
    }

    if (switchedRt && curRt) {
        dev->SetRenderTarget(0, curRt);
    }
    if (curRt) curRt->Release();
    if (bb) bb->Release();
}

void UnhookDeviceVtableOnly() {
    if (g_patchedVtable && g_origReset && g_origPresent) {
        DWORD oldProt = 0;
        if (VirtualProtect(&g_patchedVtable[16], sizeof(void*) * 4, PAGE_EXECUTE_READWRITE, &oldProt)) {
            g_patchedVtable[16] = reinterpret_cast<void*>(g_origReset);
            g_patchedVtable[17] = reinterpret_cast<void*>(g_origPresent);
            VirtualProtect(&g_patchedVtable[16], sizeof(void*) * 4, oldProt, &oldProt);
        }
        g_patchedVtable = nullptr;
    }
}

HRESULT STDMETHODCALLTYPE Hooked_Present(IDirect3DDevice9* dev, CONST RECT* pSourceRect, CONST RECT* pDestRect,
                                         HWND hDestWindowOverride, CONST RGNDATA* pDirtyRegion) {
    if (!g_uiStarted.exchange(true)) {
        QueryPerformanceFrequency(&g_qpcFreq);
        QueryPerformanceCounter(&g_fpsWindowStart);
        FruitUiInit();
        DragonUiInit();
    }
    if (!g_nativeInited.exchange(true)) {
        AradNativeInit();
    }

    if (g_disableD3DOverlay.load(std::memory_order_relaxed)) {
        FnPresent orig = g_origPresent;
        UnhookDeviceVtableOnly();
        return orig(dev, pSourceRect, pDestRect, hDestWindowOverride, pDirtyRegion);
    }

    DWORD now = GetTickCount();
    if (g_lastTickMs == 0 || now - g_lastTickMs >= 250) {
        g_lastTickMs = now;
        bool inTown = AradIsInTown();
        g_cachedInTown = inTown;
        if (!inTown) {
            FruitUiCloseIfOpen();
        } else {
            AradSyncFruitHudButton(FruitUiIsEnabled());
        }
        DragonUiTick(inTown);
    }

    // 零开销快路径：当面板关闭且无龙袍按钮可显示时，完全不触碰 D3D9 状态或 COM 对象
    bool drawFruit  = g_cachedInTown && FruitUiIsPanelOpen();
    bool drawDragon = g_cachedInTown && DragonUiShouldRender();

    LARGE_INTEGER t0{}, t1{};
    if (g_qpcFreq.QuadPart > 0) QueryPerformanceCounter(&t0);

    if (drawFruit || drawDragon) {
        RenderOverlaysInPresent(dev, drawDragon, drawFruit);
    }

    LARGE_INTEGER tOv{};
    if (g_qpcFreq.QuadPart > 0) {
        QueryPerformanceCounter(&tOv);
        g_overlayAccumUs += (double)(tOv.QuadPart - t0.QuadPart) * 1e6 / (double)g_qpcFreq.QuadPart;
    }

    HRESULT hr = g_origPresent(dev, pSourceRect, pDestRect, hDestWindowOverride, pDirtyRegion);

    if (g_qpcFreq.QuadPart > 0) {
        QueryPerformanceCounter(&t1);
        g_presentAccumMs += (double)(t1.QuadPart - tOv.QuadPart) * 1e3 / (double)g_qpcFreq.QuadPart;
        g_fpsFrames++;
        double winSec = (double)(t1.QuadPart - g_fpsWindowStart.QuadPart) / (double)g_qpcFreq.QuadPart;
        if (winSec >= 2.0) {
            if (g_fpsLogLines < 180) {
                double fps = (winSec > 0.0) ? ((double)g_fpsFrames / winSec) : 0.0;
                double avgPresMs = (g_fpsFrames > 0) ? (g_presentAccumMs / g_fpsFrames) : 0.0;
                double avgOvUs   = (g_fpsFrames > 0) ? (g_overlayAccumUs / g_fpsFrames) : 0.0;
                char buf[160];
                snprintf(buf, sizeof(buf),
                         "fps=%.1f present_ms=%.2f overlay_us=%.1f inTown=%d dragon=%d fruit=%d bb=%dx%d",
                         fps, avgPresMs, avgOvUs, (int)g_cachedInTown, (int)drawDragon, (int)drawFruit,
                         g_cachedBbW, g_cachedBbH);
                AppendLogFile("dnf95_fps_diag.log", buf);
                g_fpsLogLines++;
            }
            g_fpsWindowStart = t1;
            g_fpsFrames = 0;
            g_presentAccumMs = 0.0;
            g_overlayAccumUs = 0.0;
        }
    }

    return hr;
}

HRESULT STDMETHODCALLTYPE Hooked_Reset(IDirect3DDevice9* dev, D3DPRESENT_PARAMETERS* pPresentationParameters) {
    ReleaseStateBlocks();
    FruitUiOnLostDevice();
    DragonUiOnLostDevice();
    g_cachedBbW = 0;
    g_cachedBbH = 0;
    HRESULT hr = g_origReset(dev, pPresentationParameters);
    if (SUCCEEDED(hr) && pPresentationParameters) {
        if (pPresentationParameters->BackBufferWidth >= 320 && pPresentationParameters->BackBufferHeight >= 240) {
            g_cachedBbW = (int)pPresentationParameters->BackBufferWidth;
            g_cachedBbH = (int)pPresentationParameters->BackBufferHeight;
        }
        if (pPresentationParameters->hDeviceWindow) {
            EnsureWndProcHooked(pPresentationParameters->hDeviceWindow);
        }
    }
    return hr;
}

void InstallDeviceVtableHooks(IDirect3DDevice9* realDev) {
    void** vtable = *reinterpret_cast<void***>(realDev);
    if (!vtable || g_patchedVtable == vtable) return;

    DWORD oldProt = 0;
    if (VirtualProtect(&vtable[16], sizeof(void*) * 4, PAGE_EXECUTE_READWRITE, &oldProt)) {
        if (!g_origReset)   g_origReset   = reinterpret_cast<FnReset>(vtable[16]);
        if (!g_origPresent) g_origPresent = reinterpret_cast<FnPresent>(vtable[17]);
        vtable[16] = reinterpret_cast<void*>(&Hooked_Reset);
        vtable[17] = reinterpret_cast<void*>(&Hooked_Present);
        VirtualProtect(&vtable[16], sizeof(void*) * 4, oldProt, &oldProt);
        g_patchedVtable = vtable;
        LogNative("Patched real IDirect3DDevice9 vtable[16]=Reset & vtable[17]=Present (EndScene untouched, StateBlock+VB).");
    } else {
        LogNative("FAILED VirtualProtect on real IDirect3DDevice9 vtable.");
    }
}

class ProxyDirect3D9 final : public IDirect3D9 {
    IDirect3D9* real_;
public:
    explicit ProxyDirect3D9(IDirect3D9* d3d) : real_(d3d) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override { return real_->QueryInterface(riid, ppv); }
    ULONG STDMETHODCALLTYPE AddRef() override { return real_->AddRef(); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG r = real_->Release();
        if (r == 0) delete this;
        return r;
    }
    HRESULT STDMETHODCALLTYPE RegisterSoftwareDevice(void* p) override { return real_->RegisterSoftwareDevice(p); }
    UINT STDMETHODCALLTYPE GetAdapterCount() override { return real_->GetAdapterCount(); }
    HRESULT STDMETHODCALLTYPE GetAdapterIdentifier(UINT a, DWORD f, D3DADAPTER_IDENTIFIER9* p) override { return real_->GetAdapterIdentifier(a, f, p); }
    UINT STDMETHODCALLTYPE GetAdapterModeCount(UINT a, D3DFORMAT f) override { return real_->GetAdapterModeCount(a, f); }
    HRESULT STDMETHODCALLTYPE EnumAdapterModes(UINT a, D3DFORMAT f, UINT m, D3DDISPLAYMODE* p) override { return real_->EnumAdapterModes(a, f, m, p); }
    HRESULT STDMETHODCALLTYPE GetAdapterDisplayMode(UINT a, D3DDISPLAYMODE* p) override { return real_->GetAdapterDisplayMode(a, p); }
    HRESULT STDMETHODCALLTYPE CheckDeviceType(UINT a, D3DDEVTYPE d, D3DFORMAT f, D3DFORMAT b, BOOL w) override { return real_->CheckDeviceType(a, d, f, b, w); }
    HRESULT STDMETHODCALLTYPE CheckDeviceFormat(UINT a, D3DDEVTYPE d, D3DFORMAT f, DWORD u, D3DRESOURCETYPE r, D3DFORMAT c) override { return real_->CheckDeviceFormat(a, d, f, u, r, c); }
    HRESULT STDMETHODCALLTYPE CheckDeviceMultiSampleType(UINT a, D3DDEVTYPE d, D3DFORMAT f, BOOL w, D3DMULTISAMPLE_TYPE m, DWORD* q) override { return real_->CheckDeviceMultiSampleType(a, d, f, w, m, q); }
    HRESULT STDMETHODCALLTYPE CheckDepthStencilMatch(UINT a, D3DDEVTYPE d, D3DFORMAT af, D3DFORMAT rf, D3DFORMAT df) override { return real_->CheckDepthStencilMatch(a, d, af, rf, df); }
    HRESULT STDMETHODCALLTYPE CheckDeviceFormatConversion(UINT a, D3DDEVTYPE d, D3DFORMAT s, D3DFORMAT t) override { return real_->CheckDeviceFormatConversion(a, d, s, t); }
    HRESULT STDMETHODCALLTYPE GetDeviceCaps(UINT a, D3DDEVTYPE d, D3DCAPS9* c) override { return real_->GetDeviceCaps(a, d, c); }
    HMONITOR STDMETHODCALLTYPE GetAdapterMonitor(UINT a) override { return real_->GetAdapterMonitor(a); }

    HRESULT STDMETHODCALLTYPE CreateDevice(UINT adapter, D3DDEVTYPE devType, HWND hFocusWindow, DWORD flags,
                                           D3DPRESENT_PARAMETERS* pp, IDirect3DDevice9** ppDev) override {
        IDirect3DDevice9* realDev = nullptr;
        HRESULT hr = real_->CreateDevice(adapter, devType, hFocusWindow, flags, pp, &realDev);
        if (SUCCEEDED(hr) && realDev && ppDev) {
            if (pp && pp->BackBufferWidth >= 320 && pp->BackBufferHeight >= 240) {
                g_cachedBbW = (int)pp->BackBufferWidth;
                g_cachedBbH = (int)pp->BackBufferHeight;
            } else {
                g_cachedBbW = 0;
                g_cachedBbH = 0;
            }
            HWND targetHwnd = (pp && pp->hDeviceWindow) ? pp->hDeviceWindow : hFocusWindow;
            if (!g_disableD3DOverlay.load(std::memory_order_relaxed)) {
                EnsureWndProcHooked(targetHwnd);
            }
            InstallDeviceVtableHooks(realDev);
            *ppDev = realDev;
            char buf[192];
            snprintf(buf, sizeof(buf),
                     "CreateDevice hooked (flags=0x%lx)! hwnd=0x%p backbuf=%ux%u windowed=%d disableOverlay=%d",
                     (unsigned long)flags, (void*)targetHwnd,
                     pp ? pp->BackBufferWidth : 0, pp ? pp->BackBufferHeight : 0,
                     pp ? (int)pp->Windowed : -1, (int)g_disableD3DOverlay.load());
            LogNative(buf);
            return hr;
        }
        if (ppDev) *ppDev = realDev;
        return hr;
    }
};

IDirect3D9* WINAPI Hook_Direct3DCreate9(UINT sdkVersion) {
    LogNative("Hook_Direct3DCreate9 invoked!");
    if (!g_origDirect3DCreate9) return nullptr;
    IDirect3D9* real = g_origDirect3DCreate9(sdkVersion);
    if (!real) return nullptr;
    return new ProxyDirect3D9(real);
}

bool PatchIat(HMODULE mod, const char* dllName, const char* funcName, void* newFn, void** outOrig) {
    if (!mod) return false;
    auto base = reinterpret_cast<BYTE*>(mod);
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return false;
    auto dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return false;

    auto imp = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + dir.VirtualAddress);
    for (; imp->Name; ++imp) {
        const char* curDll = reinterpret_cast<const char*>(base + imp->Name);
        if (_stricmp(curDll, dllName) != 0) continue;

        auto origThunk = reinterpret_cast<IMAGE_THUNK_DATA*>(base + (imp->OriginalFirstThunk ? imp->OriginalFirstThunk : imp->FirstThunk));
        auto iatThunk = reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->FirstThunk);
        for (; origThunk->u1.AddressOfData; ++origThunk, ++iatThunk) {
            if (IMAGE_SNAP_BY_ORDINAL(origThunk->u1.Ordinal)) continue;
            auto ibn = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + origThunk->u1.AddressOfData);
            if (strcmp(reinterpret_cast<const char*>(ibn->Name), funcName) == 0) {
                DWORD oldProt = 0;
                if (VirtualProtect(&iatThunk->u1.Function, sizeof(void*), PAGE_READWRITE, &oldProt)) {
                    if (outOrig) *outOrig = reinterpret_cast<void*>(iatThunk->u1.Function);
                    iatThunk->u1.Function = reinterpret_cast<ULONG_PTR>(newFn);
                    VirtualProtect(&iatThunk->u1.Function, sizeof(void*), oldProt, &oldProt);
                    return true;
                }
            }
        }
    }
    return false;
}

bool IsHostAradExe() {
    wchar_t path[MAX_PATH]{};
    DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (n == 0) return false;
    const wchar_t* base = wcsrchr(path, L'\\');
    base = base ? base + 1 : path;
    return _wcsicmp(base, L"ARAD.exe") == 0;
}

} // namespace

void InstallD3D9IatHookIfArad() {
    if (!IsHostAradExe()) return;
    g_disableD3DOverlay.store(ReadDisableD3DOverlayIni(), std::memory_order_relaxed);
    HMODULE mainMod = GetModuleHandleW(nullptr);
    bool ok = PatchIat(mainMod, "d3d9.dll", "Direct3DCreate9",
                       reinterpret_cast<void*>(&Hook_Direct3DCreate9),
                       reinterpret_cast<void**>(&g_origDirect3DCreate9));
    LogNative(ok ? "Installed IAT hook on ARAD.exe -> d3d9.dll!Direct3DCreate9"
                 : "FAILED to find d3d9.dll!Direct3DCreate9 in ARAD.exe IAT");
}

void UninstallD3D9Hook() {
    UnhookDeviceVtableOnly();
    ReleaseStateBlocks();
    if (g_gameHwnd && g_origWndProc && IsWindow(g_gameHwnd)) {
        SetWindowLongPtrW(g_gameHwnd, GWLP_WNDPROC, (LONG_PTR)g_origWndProc);
        g_origWndProc = nullptr;
        g_gameHwnd = nullptr;
    }
    if (g_nativeInited.exchange(false)) {
        AradNativeShutdown();
    }
    if (g_uiStarted.exchange(false)) {
        DragonUiShutdown();
        FruitUiShutdown();
    }
}
