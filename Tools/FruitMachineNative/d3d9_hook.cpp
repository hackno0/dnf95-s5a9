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
using FnEndScene        = HRESULT (STDMETHODCALLTYPE*)(IDirect3DDevice9*);

FnDirect3DCreate9 g_origDirect3DCreate9 = nullptr;
FnReset           g_origReset           = nullptr;
FnEndScene        g_origEndScene        = nullptr;
void**            g_patchedVtable       = nullptr;

HWND g_gameHwnd = nullptr;
WNDPROC g_origWndProc = nullptr;
std::atomic<bool> g_uiStarted{false};
std::atomic<bool> g_nativeInited{false};
std::atomic<bool> g_loggedFirstDraw{false};

bool g_cachedInTown = false;
DWORD g_lastTickMs = 0;

void LogNative(const char* msg) {
    char path[MAX_PATH]{};
    DWORD n = GetTempPathA(MAX_PATH - 40, path);
    if (n == 0) return;
    strcat(path, "dnf95_fruit_native.log");
    FILE* f = fopen(path, "a");
    if (!f) return;
    SYSTEMTIME st{};
    GetLocalTime(&st);
    fprintf(f, "[%02d:%02d:%02d.%03d] %s\n", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, msg);
    fclose(f);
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

void RenderOverlaysInScene(IDirect3DDevice9* dev, int bbW, int bbH, bool drawDragon, bool drawFruit) {
    // 保存本函数会修改的状态；注意 D3D9 DrawPrimitiveUP 会清空 StreamSource(0) 与 Indices，必须显式保存恢复
    DWORD oldFvf = 0;
    IDirect3DVertexShader9* oldVs = nullptr;
    IDirect3DPixelShader9* oldPs = nullptr;
    IDirect3DVertexDeclaration9* oldDecl = nullptr;
    IDirect3DBaseTexture9* oldTex = nullptr;
    IDirect3DVertexBuffer9* oldVb = nullptr;
    UINT oldVbOffset = 0, oldVbStride = 0;
    UINT oldVbFreq = 1;
    IDirect3DIndexBuffer9* oldIb = nullptr;

    dev->GetFVF(&oldFvf);
    dev->GetVertexShader(&oldVs);
    dev->GetPixelShader(&oldPs);
    dev->GetVertexDeclaration(&oldDecl);
    dev->GetTexture(0, &oldTex);
    dev->GetStreamSource(0, &oldVb, &oldVbOffset, &oldVbStride);
    dev->GetStreamSourceFreq(0, &oldVbFreq);
    dev->GetIndices(&oldIb);

    DWORD rsZ = D3DZB_TRUE, rsZw = TRUE, rsCull = D3DCULL_CCW, rsLight = TRUE;
    DWORD rsFog = FALSE, rsScissor = FALSE, rsAlphaTest = FALSE, rsSrgb = FALSE;
    DWORD rsAlphaBlend = FALSE, rsSrc = D3DBLEND_ONE, rsDst = D3DBLEND_ZERO, rsSepAlpha = FALSE;
    DWORD rsColorWrite = 0x0Fu, rsBlendOp = D3DBLENDOP_ADD, rsStencil = FALSE;
    dev->GetRenderState(D3DRS_ZENABLE, &rsZ);
    dev->GetRenderState(D3DRS_ZWRITEENABLE, &rsZw);
    dev->GetRenderState(D3DRS_CULLMODE, &rsCull);
    dev->GetRenderState(D3DRS_LIGHTING, &rsLight);
    dev->GetRenderState(D3DRS_FOGENABLE, &rsFog);
    dev->GetRenderState(D3DRS_SCISSORTESTENABLE, &rsScissor);
    dev->GetRenderState(D3DRS_ALPHATESTENABLE, &rsAlphaTest);
    dev->GetRenderState(D3DRS_SRGBWRITEENABLE, &rsSrgb);
    dev->GetRenderState(D3DRS_ALPHABLENDENABLE, &rsAlphaBlend);
    dev->GetRenderState(D3DRS_SRCBLEND, &rsSrc);
    dev->GetRenderState(D3DRS_DESTBLEND, &rsDst);
    dev->GetRenderState(D3DRS_SEPARATEALPHABLENDENABLE, &rsSepAlpha);
    dev->GetRenderState(D3DRS_COLORWRITEENABLE, &rsColorWrite);
    dev->GetRenderState(D3DRS_BLENDOP, &rsBlendOp);
    dev->GetRenderState(D3DRS_STENCILENABLE, &rsStencil);

    DWORD t0Cop = 0, t0Ca1 = 0, t0Ca2 = 0, t0Aop = 0, t0Aa1 = 0, t0Aa2 = 0, t1Cop = 0, t1Aop = 0;
    DWORD t0Tci = 0, t0Ttf = 0;
    dev->GetTextureStageState(0, D3DTSS_COLOROP, &t0Cop);
    dev->GetTextureStageState(0, D3DTSS_COLORARG1, &t0Ca1);
    dev->GetTextureStageState(0, D3DTSS_COLORARG2, &t0Ca2);
    dev->GetTextureStageState(0, D3DTSS_ALPHAOP, &t0Aop);
    dev->GetTextureStageState(0, D3DTSS_ALPHAARG1, &t0Aa1);
    dev->GetTextureStageState(0, D3DTSS_ALPHAARG2, &t0Aa2);
    dev->GetTextureStageState(0, D3DTSS_TEXCOORDINDEX, &t0Tci);
    dev->GetTextureStageState(0, D3DTSS_TEXTURETRANSFORMFLAGS, &t0Ttf);
    dev->GetTextureStageState(1, D3DTSS_COLOROP, &t1Cop);
    dev->GetTextureStageState(1, D3DTSS_ALPHAOP, &t1Aop);

    DWORD s0Min = 0, s0Mag = 0, s0Mip = 0, s0U = 0, s0V = 0;
    dev->GetSamplerState(0, D3DSAMP_MINFILTER, &s0Min);
    dev->GetSamplerState(0, D3DSAMP_MAGFILTER, &s0Mag);
    dev->GetSamplerState(0, D3DSAMP_MIPFILTER, &s0Mip);
    dev->GetSamplerState(0, D3DSAMP_ADDRESSU, &s0U);
    dev->GetSamplerState(0, D3DSAMP_ADDRESSV, &s0V);

    D3DVIEWPORT9 oldVp{};
    bool changedVp = false;
    if (SUCCEEDED(dev->GetViewport(&oldVp)) && (oldVp.X != 0 || oldVp.Y != 0 || (int)oldVp.Width != bbW || (int)oldVp.Height != bbH)) {
        D3DVIEWPORT9 fullVp{ 0, 0, (DWORD)bbW, (DWORD)bbH, 0.0f, 1.0f };
        dev->SetViewport(&fullVp);
        changedVp = true;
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

    if (drawDragon) DragonUiRender(dev, bbW, bbH);
    if (drawFruit)  FruitUiRender(dev, bbW, bbH);

    if (changedVp) dev->SetViewport(&oldVp);
    dev->SetSamplerState(0, D3DSAMP_MINFILTER, s0Min);
    dev->SetSamplerState(0, D3DSAMP_MAGFILTER, s0Mag);
    dev->SetSamplerState(0, D3DSAMP_MIPFILTER, s0Mip);
    dev->SetSamplerState(0, D3DSAMP_ADDRESSU, s0U);
    dev->SetSamplerState(0, D3DSAMP_ADDRESSV, s0V);
    dev->SetTextureStageState(0, D3DTSS_COLOROP, t0Cop);
    dev->SetTextureStageState(0, D3DTSS_COLORARG1, t0Ca1);
    dev->SetTextureStageState(0, D3DTSS_COLORARG2, t0Ca2);
    dev->SetTextureStageState(0, D3DTSS_ALPHAOP, t0Aop);
    dev->SetTextureStageState(0, D3DTSS_ALPHAARG1, t0Aa1);
    dev->SetTextureStageState(0, D3DTSS_ALPHAARG2, t0Aa2);
    dev->SetTextureStageState(0, D3DTSS_TEXCOORDINDEX, t0Tci);
    dev->SetTextureStageState(0, D3DTSS_TEXTURETRANSFORMFLAGS, t0Ttf);
    dev->SetTextureStageState(1, D3DTSS_COLOROP, t1Cop);
    dev->SetTextureStageState(1, D3DTSS_ALPHAOP, t1Aop);
    dev->SetRenderState(D3DRS_ZENABLE, rsZ);
    dev->SetRenderState(D3DRS_ZWRITEENABLE, rsZw);
    dev->SetRenderState(D3DRS_CULLMODE, rsCull);
    dev->SetRenderState(D3DRS_LIGHTING, rsLight);
    dev->SetRenderState(D3DRS_FOGENABLE, rsFog);
    dev->SetRenderState(D3DRS_SCISSORTESTENABLE, rsScissor);
    dev->SetRenderState(D3DRS_ALPHATESTENABLE, rsAlphaTest);
    dev->SetRenderState(D3DRS_SRGBWRITEENABLE, rsSrgb);
    dev->SetRenderState(D3DRS_ALPHABLENDENABLE, rsAlphaBlend);
    dev->SetRenderState(D3DRS_SRCBLEND, rsSrc);
    dev->SetRenderState(D3DRS_DESTBLEND, rsDst);
    dev->SetRenderState(D3DRS_SEPARATEALPHABLENDENABLE, rsSepAlpha);
    dev->SetRenderState(D3DRS_COLORWRITEENABLE, rsColorWrite);
    dev->SetRenderState(D3DRS_BLENDOP, rsBlendOp);
    dev->SetRenderState(D3DRS_STENCILENABLE, rsStencil);

    dev->SetStreamSource(0, oldVb, oldVbOffset, oldVbStride);
    dev->SetStreamSourceFreq(0, oldVbFreq);
    dev->SetIndices(oldIb);
    if (oldVb) oldVb->Release();
    if (oldIb) oldIb->Release();

    dev->SetTexture(0, oldTex);
    if (oldFvf != 0) {
        dev->SetFVF(oldFvf);
    } else {
        dev->SetVertexDeclaration(oldDecl);
    }
    if (oldDecl) oldDecl->Release();

    dev->SetVertexShader(oldVs);
    dev->SetPixelShader(oldPs);
    if (oldTex) oldTex->Release();
    if (oldVs) oldVs->Release();
    if (oldPs) oldPs->Release();

    if (!g_loggedFirstDraw.exchange(true)) {
        char buf[256];
        snprintf(buf, sizeof(buf),
                 "First fast EndScene overlay drawn! backbuf=%dx%d dragon=%d fruit=%d oldVb=0x%p stride=%u oldIb=0x%p oldFvf=0x%lx oldDecl=0x%p oldVs=0x%p oldPs=0x%p",
                 bbW, bbH, (int)drawDragon, (int)drawFruit,
                 (void*)oldVb, oldVbStride, (void*)oldIb, (unsigned long)oldFvf,
                 (void*)oldDecl, (void*)oldVs, (void*)oldPs);
        LogNative(buf);
    }
}

static int g_cachedBbW = 0;
static int g_cachedBbH = 0;

HRESULT STDMETHODCALLTYPE Hooked_EndScene(IDirect3DDevice9* dev) {
    if (!g_uiStarted.exchange(true)) {
        FruitUiInit();
        DragonUiInit();
    }
    if (!g_nativeInited.exchange(true)) {
        AradNativeInit();
    }

    // 零开销快路径：当面板关闭且无龙袍按钮可显示时，直接放行原生 EndScene
    bool drawFruit  = g_cachedInTown && FruitUiIsPanelOpen();
    bool drawDragon = g_cachedInTown && DragonUiShouldRender();
    if (drawFruit || drawDragon) {
        IDirect3DSurface9* bb = nullptr;
        IDirect3DSurface9* curRt = nullptr;
        if (SUCCEEDED(dev->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &bb)) && bb) {
            if (SUCCEEDED(dev->GetRenderTarget(0, &curRt)) && curRt == bb) {
                if (g_cachedBbW < 320 || g_cachedBbH < 240) {
                    D3DSURFACE_DESC desc{};
                    if (SUCCEEDED(bb->GetDesc(&desc))) {
                        g_cachedBbW = (int)desc.Width;
                        g_cachedBbH = (int)desc.Height;
                    }
                }
                if (g_cachedBbW >= 320 && g_cachedBbH >= 240) {
                    RenderOverlaysInScene(dev, g_cachedBbW, g_cachedBbH, drawDragon, drawFruit);
                }
            }
            if (curRt) curRt->Release();
            bb->Release();
        }
    }

    HRESULT hr = g_origEndScene(dev);

    // 场景外每 250ms 轮询城镇状态并同步活动栏图标，避免在 BeginScene..EndScene 内触发表格/贴图创建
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

    return hr;
}

HRESULT STDMETHODCALLTYPE Hooked_Reset(IDirect3DDevice9* dev, D3DPRESENT_PARAMETERS* pPresentationParameters) {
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
    if (VirtualProtect(&vtable[16], sizeof(void*) * 30, PAGE_EXECUTE_READWRITE, &oldProt)) {
        if (!g_origReset)    g_origReset    = reinterpret_cast<FnReset>(vtable[16]);
        if (!g_origEndScene) g_origEndScene = reinterpret_cast<FnEndScene>(vtable[42]);
        vtable[16] = reinterpret_cast<void*>(&Hooked_Reset);
        vtable[42] = reinterpret_cast<void*>(&Hooked_EndScene);
        VirtualProtect(&vtable[16], sizeof(void*) * 30, oldProt, &oldProt);
        g_patchedVtable = vtable;
        LogNative("Patched real IDirect3DDevice9 vtable[16]=Reset & vtable[42]=EndScene (no proxy wrapper).");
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
        DWORD safeFlags = flags & ~D3DCREATE_PUREDEVICE;
        HRESULT hr = real_->CreateDevice(adapter, devType, hFocusWindow, safeFlags, pp, &realDev);
        if (SUCCEEDED(hr) && realDev && ppDev) {
            if (pp && pp->BackBufferWidth >= 320 && pp->BackBufferHeight >= 240) {
                g_cachedBbW = (int)pp->BackBufferWidth;
                g_cachedBbH = (int)pp->BackBufferHeight;
            } else {
                g_cachedBbW = 0;
                g_cachedBbH = 0;
            }
            HWND targetHwnd = (pp && pp->hDeviceWindow) ? pp->hDeviceWindow : hFocusWindow;
            EnsureWndProcHooked(targetHwnd);
            InstallDeviceVtableHooks(realDev);
            *ppDev = realDev;
            char buf[160];
            snprintf(buf, sizeof(buf), "CreateDevice direct realDev hooked! hwnd=0x%p backbuf=%ux%u windowed=%d",
                     (void*)targetHwnd, pp ? pp->BackBufferWidth : 0, pp ? pp->BackBufferHeight : 0, pp ? (int)pp->Windowed : -1);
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
    HMODULE mainMod = GetModuleHandleW(nullptr);
    bool ok = PatchIat(mainMod, "d3d9.dll", "Direct3DCreate9",
                       reinterpret_cast<void*>(&Hook_Direct3DCreate9),
                       reinterpret_cast<void**>(&g_origDirect3DCreate9));
    LogNative(ok ? "Installed IAT hook on ARAD.exe -> d3d9.dll!Direct3DCreate9"
                 : "FAILED to find d3d9.dll!Direct3DCreate9 in ARAD.exe IAT");
}

void UninstallD3D9Hook() {
    if (g_patchedVtable && g_origReset && g_origEndScene) {
        DWORD oldProt = 0;
        if (VirtualProtect(&g_patchedVtable[16], sizeof(void*) * 30, PAGE_EXECUTE_READWRITE, &oldProt)) {
            g_patchedVtable[16] = reinterpret_cast<void*>(g_origReset);
            g_patchedVtable[42] = reinterpret_cast<void*>(g_origEndScene);
            VirtualProtect(&g_patchedVtable[16], sizeof(void*) * 30, oldProt, &oldProt);
        }
        g_patchedVtable = nullptr;
    }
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
