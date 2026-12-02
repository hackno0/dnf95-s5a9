#include "d3d9_hook.h"
#include "fruit_ui.h"
#include <d3d9.h>
#include <cstdio>
#include <cstring>
#include <atomic>

namespace {

using FnDirect3DCreate9 = IDirect3D9* (WINAPI*)(UINT);
FnDirect3DCreate9 g_origDirect3DCreate9 = nullptr;

HWND g_gameHwnd = nullptr;
WNDPROC g_origWndProc = nullptr;
std::atomic<bool> g_uiStarted{false};
std::atomic<int> g_presentCount{0};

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
    if (FruitUiHandleWndProc(hwnd, msg, wParam, lParam)) {
        return 0;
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

void DrawOverlayOnDevice(IDirect3DDevice9* realDev, IDirect3DStateBlock9*& stateBlock) {
    if (!realDev) return;
    if (!g_uiStarted.exchange(true)) {
        FruitUiInit();
    }

    IDirect3DSurface9* backBuf = nullptr;
    if (FAILED(realDev->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &backBuf)) || !backBuf) return;
    D3DSURFACE_DESC desc{};
    if (FAILED(backBuf->GetDesc(&desc)) || desc.Width < 320 || desc.Height < 240) {
        backBuf->Release();
        return;
    }

    if (!stateBlock) {
        realDev->CreateStateBlock(D3DSBT_ALL, &stateBlock);
    }
    if (stateBlock) stateBlock->Capture();

    IDirect3DSurface9* oldRt = nullptr;
    realDev->GetRenderTarget(0, &oldRt);
    realDev->SetRenderTarget(0, backBuf);

    D3DVIEWPORT9 vp{};
    vp.X = 0; vp.Y = 0; vp.Width = desc.Width; vp.Height = desc.Height; vp.MinZ = 0.0f; vp.MaxZ = 1.0f;
    realDev->SetViewport(&vp);

    if (SUCCEEDED(realDev->BeginScene())) {
        realDev->SetVertexShader(nullptr);
        realDev->SetPixelShader(nullptr);
        realDev->SetVertexDeclaration(nullptr);
        realDev->SetRenderState(D3DRS_ZENABLE, D3DZB_FALSE);
        realDev->SetRenderState(D3DRS_ZWRITEENABLE, FALSE);
        realDev->SetRenderState(D3DRS_CULLMODE, D3DCULL_NONE);
        realDev->SetRenderState(D3DRS_LIGHTING, FALSE);
        realDev->SetRenderState(D3DRS_FOGENABLE, FALSE);
        realDev->SetRenderState(D3DRS_SCISSORTESTENABLE, FALSE);
        realDev->SetRenderState(D3DRS_ALPHATESTENABLE, FALSE);
        realDev->SetRenderState(D3DRS_SRGBWRITEENABLE, FALSE);
        realDev->SetRenderState(D3DRS_ALPHABLENDENABLE, TRUE);
        realDev->SetRenderState(D3DRS_SRCBLEND, D3DBLEND_SRCALPHA);
        realDev->SetRenderState(D3DRS_DESTBLEND, D3DBLEND_INVSRCALPHA);
        realDev->SetRenderState(D3DRS_SEPARATEALPHABLENDENABLE, FALSE);
        realDev->SetTextureStageState(0, D3DTSS_COLOROP, D3DTOP_MODULATE);
        realDev->SetTextureStageState(0, D3DTSS_COLORARG1, D3DTA_TEXTURE);
        realDev->SetTextureStageState(0, D3DTSS_COLORARG2, D3DTA_DIFFUSE);
        realDev->SetTextureStageState(0, D3DTSS_ALPHAOP, D3DTOP_MODULATE);
        realDev->SetTextureStageState(0, D3DTSS_ALPHAARG1, D3DTA_TEXTURE);
        realDev->SetTextureStageState(0, D3DTSS_ALPHAARG2, D3DTA_DIFFUSE);
        realDev->SetTextureStageState(1, D3DTSS_COLOROP, D3DTOP_DISABLE);
        realDev->SetTextureStageState(1, D3DTSS_ALPHAOP, D3DTOP_DISABLE);
        realDev->SetSamplerState(0, D3DSAMP_MINFILTER, D3DTEXF_LINEAR);
        realDev->SetSamplerState(0, D3DSAMP_MAGFILTER, D3DTEXF_LINEAR);
        realDev->SetSamplerState(0, D3DSAMP_MIPFILTER, D3DTEXF_NONE);
        realDev->SetSamplerState(0, D3DSAMP_ADDRESSU, D3DTADDRESS_CLAMP);
        realDev->SetSamplerState(0, D3DSAMP_ADDRESSV, D3DTADDRESS_CLAMP);

        FruitUiRender(realDev, (int)desc.Width, (int)desc.Height);
        realDev->EndScene();
    }

    if (oldRt) {
        realDev->SetRenderTarget(0, oldRt);
        oldRt->Release();
    }
    if (stateBlock) stateBlock->Apply();
    backBuf->Release();

    int cnt = g_presentCount.fetch_add(1);
    if (cnt == 0) {
        char buf[128];
        snprintf(buf, sizeof(buf), "First D3D9 Present overlay drawn! backbuffer=%ux%u", desc.Width, desc.Height);
        LogNative(buf);
    }
}

class ProxySwapChain9 final : public IDirect3DSwapChain9 {
    IDirect3DSwapChain9* real_;
    IDirect3DDevice9* realDev_;
    IDirect3DStateBlock9*& stateBlock_;
public:
    ProxySwapChain9(IDirect3DSwapChain9* sc, IDirect3DDevice9* dev, IDirect3DStateBlock9*& sb)
        : real_(sc), realDev_(dev), stateBlock_(sb) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override { return real_->QueryInterface(riid, ppv); }
    ULONG STDMETHODCALLTYPE AddRef() override { return real_->AddRef(); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG r = real_->Release();
        if (r == 0) delete this;
        return r;
    }
    HRESULT STDMETHODCALLTYPE Present(CONST RECT* pSrc, CONST RECT* pDst, HWND hDst, CONST RGNDATA* pDirty, DWORD flags) override {
        if (hDst) EnsureWndProcHooked(hDst);
        DrawOverlayOnDevice(realDev_, stateBlock_);
        return real_->Present(pSrc, pDst, hDst, pDirty, flags);
    }
    HRESULT STDMETHODCALLTYPE GetFrontBufferData(IDirect3DSurface9* pDest) override { return real_->GetFrontBufferData(pDest); }
    HRESULT STDMETHODCALLTYPE GetBackBuffer(UINT i, D3DBACKBUFFER_TYPE t, IDirect3DSurface9** pp) override { return real_->GetBackBuffer(i, t, pp); }
    HRESULT STDMETHODCALLTYPE GetRasterStatus(D3DRASTER_STATUS* p) override { return real_->GetRasterStatus(p); }
    HRESULT STDMETHODCALLTYPE GetDisplayMode(D3DDISPLAYMODE* p) override { return real_->GetDisplayMode(p); }
    HRESULT STDMETHODCALLTYPE GetDevice(IDirect3DDevice9** pp) override { return real_->GetDevice(pp); }
    HRESULT STDMETHODCALLTYPE GetPresentParameters(D3DPRESENT_PARAMETERS* p) override { return real_->GetPresentParameters(p); }
};

class ProxyDirect3DDevice9 final : public IDirect3DDevice9 {
    IDirect3DDevice9* real_;
    IDirect3DStateBlock9* stateBlock_ = nullptr;
public:
    explicit ProxyDirect3DDevice9(IDirect3DDevice9* d) : real_(d) {}
    ~ProxyDirect3DDevice9() {
        if (stateBlock_) { stateBlock_->Release(); stateBlock_ = nullptr; }
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override { return real_->QueryInterface(riid, ppv); }
    ULONG STDMETHODCALLTYPE AddRef() override { return real_->AddRef(); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG r = real_->Release();
        if (r == 0) {
            if (stateBlock_) { stateBlock_->Release(); stateBlock_ = nullptr; }
            FruitUiOnLostDevice();
            delete this;
        }
        return r;
    }

    HRESULT STDMETHODCALLTYPE TestCooperativeLevel() override { return real_->TestCooperativeLevel(); }
    UINT STDMETHODCALLTYPE GetAvailableTextureMem() override { return real_->GetAvailableTextureMem(); }
    HRESULT STDMETHODCALLTYPE EvictManagedResources() override { return real_->EvictManagedResources(); }
    HRESULT STDMETHODCALLTYPE GetDirect3D(IDirect3D9** pp) override { return real_->GetDirect3D(pp); }
    HRESULT STDMETHODCALLTYPE GetDeviceCaps(D3DCAPS9* p) override { return real_->GetDeviceCaps(p); }
    HRESULT STDMETHODCALLTYPE GetDisplayMode(UINT i, D3DDISPLAYMODE* p) override { return real_->GetDisplayMode(i, p); }
    HRESULT STDMETHODCALLTYPE GetCreationParameters(D3DDEVICE_CREATION_PARAMETERS* p) override { return real_->GetCreationParameters(p); }
    HRESULT STDMETHODCALLTYPE SetCursorProperties(UINT x, UINT y, IDirect3DSurface9* s) override { return real_->SetCursorProperties(x, y, s); }
    void STDMETHODCALLTYPE SetCursorPosition(int x, int y, DWORD f) override { real_->SetCursorPosition(x, y, f); }
    BOOL STDMETHODCALLTYPE ShowCursor(BOOL b) override { return real_->ShowCursor(b); }
    HRESULT STDMETHODCALLTYPE CreateAdditionalSwapChain(D3DPRESENT_PARAMETERS* p, IDirect3DSwapChain9** pp) override {
        return real_->CreateAdditionalSwapChain(p, pp);
    }
    HRESULT STDMETHODCALLTYPE GetSwapChain(UINT i, IDirect3DSwapChain9** pp) override {
        IDirect3DSwapChain9* sc = nullptr;
        HRESULT hr = real_->GetSwapChain(i, &sc);
        if (SUCCEEDED(hr) && sc && i == 0) {
            *pp = new ProxySwapChain9(sc, real_, stateBlock_);
            return hr;
        }
        if (pp) *pp = sc;
        return hr;
    }
    UINT STDMETHODCALLTYPE GetNumberOfSwapChains() override { return real_->GetNumberOfSwapChains(); }

    HRESULT STDMETHODCALLTYPE Reset(D3DPRESENT_PARAMETERS* p) override {
        if (stateBlock_) { stateBlock_->Release(); stateBlock_ = nullptr; }
        FruitUiOnLostDevice();
        HRESULT hr = real_->Reset(p);
        if (SUCCEEDED(hr) && p && p->hDeviceWindow) EnsureWndProcHooked(p->hDeviceWindow);
        return hr;
    }

    HRESULT STDMETHODCALLTYPE Present(CONST RECT* pSrc, CONST RECT* pDst, HWND hDst, CONST RGNDATA* pDirty) override {
        if (hDst) EnsureWndProcHooked(hDst);
        DrawOverlayOnDevice(real_, stateBlock_);
        return real_->Present(pSrc, pDst, hDst, pDirty);
    }

    HRESULT STDMETHODCALLTYPE GetBackBuffer(UINT i, UINT b, D3DBACKBUFFER_TYPE t, IDirect3DSurface9** pp) override { return real_->GetBackBuffer(i, b, t, pp); }
    HRESULT STDMETHODCALLTYPE GetRasterStatus(UINT i, D3DRASTER_STATUS* p) override { return real_->GetRasterStatus(i, p); }
    HRESULT STDMETHODCALLTYPE SetDialogBoxMode(BOOL b) override { return real_->SetDialogBoxMode(b); }
    void STDMETHODCALLTYPE SetGammaRamp(UINT i, DWORD f, CONST D3DGAMMARAMP* p) override { real_->SetGammaRamp(i, f, p); }
    void STDMETHODCALLTYPE GetGammaRamp(UINT i, D3DGAMMARAMP* p) override { real_->GetGammaRamp(i, p); }
    HRESULT STDMETHODCALLTYPE CreateTexture(UINT w, UINT h, UINT l, DWORD u, D3DFORMAT f, D3DPOOL pl, IDirect3DTexture9** pp, HANDLE* sh) override { return real_->CreateTexture(w, h, l, u, f, pl, pp, sh); }
    HRESULT STDMETHODCALLTYPE CreateVolumeTexture(UINT w, UINT h, UINT d, UINT l, DWORD u, D3DFORMAT f, D3DPOOL pl, IDirect3DVolumeTexture9** pp, HANDLE* sh) override { return real_->CreateVolumeTexture(w, h, d, l, u, f, pl, pp, sh); }
    HRESULT STDMETHODCALLTYPE CreateCubeTexture(UINT e, UINT l, DWORD u, D3DFORMAT f, D3DPOOL pl, IDirect3DCubeTexture9** pp, HANDLE* sh) override { return real_->CreateCubeTexture(e, l, u, f, pl, pp, sh); }
    HRESULT STDMETHODCALLTYPE CreateVertexBuffer(UINT len, DWORD u, DWORD fvf, D3DPOOL pl, IDirect3DVertexBuffer9** pp, HANDLE* sh) override { return real_->CreateVertexBuffer(len, u, fvf, pl, pp, sh); }
    HRESULT STDMETHODCALLTYPE CreateIndexBuffer(UINT len, DWORD u, D3DFORMAT f, D3DPOOL pl, IDirect3DIndexBuffer9** pp, HANDLE* sh) override { return real_->CreateIndexBuffer(len, u, f, pl, pp, sh); }
    HRESULT STDMETHODCALLTYPE CreateRenderTarget(UINT w, UINT h, D3DFORMAT f, D3DMULTISAMPLE_TYPE ms, DWORD mq, BOOL lock, IDirect3DSurface9** pp, HANDLE* sh) override { return real_->CreateRenderTarget(w, h, f, ms, mq, lock, pp, sh); }
    HRESULT STDMETHODCALLTYPE CreateDepthStencilSurface(UINT w, UINT h, D3DFORMAT f, D3DMULTISAMPLE_TYPE ms, DWORD mq, BOOL disc, IDirect3DSurface9** pp, HANDLE* sh) override { return real_->CreateDepthStencilSurface(w, h, f, ms, mq, disc, pp, sh); }
    HRESULT STDMETHODCALLTYPE UpdateSurface(IDirect3DSurface9* s, CONST RECT* sr, IDirect3DSurface9* d, CONST POINT* dp) override { return real_->UpdateSurface(s, sr, d, dp); }
    HRESULT STDMETHODCALLTYPE UpdateTexture(IDirect3DBaseTexture9* s, IDirect3DBaseTexture9* d) override { return real_->UpdateTexture(s, d); }
    HRESULT STDMETHODCALLTYPE GetRenderTargetData(IDirect3DSurface9* s, IDirect3DSurface9* d) override { return real_->GetRenderTargetData(s, d); }
    HRESULT STDMETHODCALLTYPE GetFrontBufferData(UINT i, IDirect3DSurface9* d) override { return real_->GetFrontBufferData(i, d); }
    HRESULT STDMETHODCALLTYPE StretchRect(IDirect3DSurface9* s, CONST RECT* sr, IDirect3DSurface9* d, CONST RECT* dr, D3DTEXTUREFILTERTYPE f) override { return real_->StretchRect(s, sr, d, dr, f); }
    HRESULT STDMETHODCALLTYPE ColorFill(IDirect3DSurface9* s, CONST RECT* r, D3DCOLOR c) override { return real_->ColorFill(s, r, c); }
    HRESULT STDMETHODCALLTYPE CreateOffscreenPlainSurface(UINT w, UINT h, D3DFORMAT f, D3DPOOL pl, IDirect3DSurface9** pp, HANDLE* sh) override { return real_->CreateOffscreenPlainSurface(w, h, f, pl, pp, sh); }
    HRESULT STDMETHODCALLTYPE SetRenderTarget(DWORD i, IDirect3DSurface9* s) override { return real_->SetRenderTarget(i, s); }
    HRESULT STDMETHODCALLTYPE GetRenderTarget(DWORD i, IDirect3DSurface9** pp) override { return real_->GetRenderTarget(i, pp); }
    HRESULT STDMETHODCALLTYPE SetDepthStencilSurface(IDirect3DSurface9* s) override { return real_->SetDepthStencilSurface(s); }
    HRESULT STDMETHODCALLTYPE GetDepthStencilSurface(IDirect3DSurface9** pp) override { return real_->GetDepthStencilSurface(pp); }
    HRESULT STDMETHODCALLTYPE BeginScene() override { return real_->BeginScene(); }
    HRESULT STDMETHODCALLTYPE EndScene() override { return real_->EndScene(); }
    HRESULT STDMETHODCALLTYPE Clear(DWORD c, CONST D3DRECT* r, DWORD f, D3DCOLOR col, float z, DWORD st) override { return real_->Clear(c, r, f, col, z, st); }
    HRESULT STDMETHODCALLTYPE SetTransform(D3DTRANSFORMSTATETYPE t, CONST D3DMATRIX* m) override { return real_->SetTransform(t, m); }
    HRESULT STDMETHODCALLTYPE GetTransform(D3DTRANSFORMSTATETYPE t, D3DMATRIX* m) override { return real_->GetTransform(t, m); }
    HRESULT STDMETHODCALLTYPE MultiplyTransform(D3DTRANSFORMSTATETYPE t, CONST D3DMATRIX* m) override { return real_->MultiplyTransform(t, m); }
    HRESULT STDMETHODCALLTYPE SetViewport(CONST D3DVIEWPORT9* vp) override { return real_->SetViewport(vp); }
    HRESULT STDMETHODCALLTYPE GetViewport(D3DVIEWPORT9* vp) override { return real_->GetViewport(vp); }
    HRESULT STDMETHODCALLTYPE SetMaterial(CONST D3DMATERIAL9* m) override { return real_->SetMaterial(m); }
    HRESULT STDMETHODCALLTYPE GetMaterial(D3DMATERIAL9* m) override { return real_->GetMaterial(m); }
    HRESULT STDMETHODCALLTYPE SetLight(DWORD i, CONST D3DLIGHT9* l) override { return real_->SetLight(i, l); }
    HRESULT STDMETHODCALLTYPE GetLight(DWORD i, D3DLIGHT9* l) override { return real_->GetLight(i, l); }
    HRESULT STDMETHODCALLTYPE LightEnable(DWORD i, BOOL e) override { return real_->LightEnable(i, e); }
    HRESULT STDMETHODCALLTYPE GetLightEnable(DWORD i, BOOL* e) override { return real_->GetLightEnable(i, e); }
    HRESULT STDMETHODCALLTYPE SetClipPlane(DWORD i, CONST float* p) override { return real_->SetClipPlane(i, p); }
    HRESULT STDMETHODCALLTYPE GetClipPlane(DWORD i, float* p) override { return real_->GetClipPlane(i, p); }
    HRESULT STDMETHODCALLTYPE SetRenderState(D3DRENDERSTATETYPE s, DWORD v) override { return real_->SetRenderState(s, v); }
    HRESULT STDMETHODCALLTYPE GetRenderState(D3DRENDERSTATETYPE s, DWORD* v) override { return real_->GetRenderState(s, v); }
    HRESULT STDMETHODCALLTYPE CreateStateBlock(D3DSTATEBLOCKTYPE t, IDirect3DStateBlock9** pp) override { return real_->CreateStateBlock(t, pp); }
    HRESULT STDMETHODCALLTYPE BeginStateBlock() override { return real_->BeginStateBlock(); }
    HRESULT STDMETHODCALLTYPE EndStateBlock(IDirect3DStateBlock9** pp) override { return real_->EndStateBlock(pp); }
    HRESULT STDMETHODCALLTYPE SetClipStatus(CONST D3DCLIPSTATUS9* p) override { return real_->SetClipStatus(p); }
    HRESULT STDMETHODCALLTYPE GetClipStatus(D3DCLIPSTATUS9* p) override { return real_->GetClipStatus(p); }
    HRESULT STDMETHODCALLTYPE GetTexture(DWORD s, IDirect3DBaseTexture9** pp) override { return real_->GetTexture(s, pp); }
    HRESULT STDMETHODCALLTYPE SetTexture(DWORD s, IDirect3DBaseTexture9* t) override { return real_->SetTexture(s, t); }
    HRESULT STDMETHODCALLTYPE GetTextureStageState(DWORD s, D3DTEXTURESTAGESTATETYPE t, DWORD* v) override { return real_->GetTextureStageState(s, t, v); }
    HRESULT STDMETHODCALLTYPE SetTextureStageState(DWORD s, D3DTEXTURESTAGESTATETYPE t, DWORD v) override { return real_->SetTextureStageState(s, t, v); }
    HRESULT STDMETHODCALLTYPE GetSamplerState(DWORD s, D3DSAMPLERSTATETYPE t, DWORD* v) override { return real_->GetSamplerState(s, t, v); }
    HRESULT STDMETHODCALLTYPE SetSamplerState(DWORD s, D3DSAMPLERSTATETYPE t, DWORD v) override { return real_->SetSamplerState(s, t, v); }
    HRESULT STDMETHODCALLTYPE ValidateDevice(DWORD* p) override { return real_->ValidateDevice(p); }
    HRESULT STDMETHODCALLTYPE SetPaletteEntries(UINT n, CONST PALETTEENTRY* e) override { return real_->SetPaletteEntries(n, e); }
    HRESULT STDMETHODCALLTYPE GetPaletteEntries(UINT n, PALETTEENTRY* e) override { return real_->GetPaletteEntries(n, e); }
    HRESULT STDMETHODCALLTYPE SetCurrentTexturePalette(UINT n) override { return real_->SetCurrentTexturePalette(n); }
    HRESULT STDMETHODCALLTYPE GetCurrentTexturePalette(UINT* n) override { return real_->GetCurrentTexturePalette(n); }
    HRESULT STDMETHODCALLTYPE SetScissorRect(CONST RECT* r) override { return real_->SetScissorRect(r); }
    HRESULT STDMETHODCALLTYPE GetScissorRect(RECT* r) override { return real_->GetScissorRect(r); }
    HRESULT STDMETHODCALLTYPE SetSoftwareVertexProcessing(BOOL b) override { return real_->SetSoftwareVertexProcessing(b); }
    BOOL STDMETHODCALLTYPE GetSoftwareVertexProcessing() override { return real_->GetSoftwareVertexProcessing(); }
    HRESULT STDMETHODCALLTYPE SetNPatchMode(float n) override { return real_->SetNPatchMode(n); }
    float STDMETHODCALLTYPE GetNPatchMode() override { return real_->GetNPatchMode(); }
    HRESULT STDMETHODCALLTYPE DrawPrimitive(D3DPRIMITIVETYPE t, UINT sv, UINT pc) override { return real_->DrawPrimitive(t, sv, pc); }
    HRESULT STDMETHODCALLTYPE DrawIndexedPrimitive(D3DPRIMITIVETYPE t, INT bvi, UINT mi, UINT nv, UINT si, UINT pc) override { return real_->DrawIndexedPrimitive(t, bvi, mi, nv, si, pc); }
    HRESULT STDMETHODCALLTYPE DrawPrimitiveUP(D3DPRIMITIVETYPE t, UINT pc, CONST void* d, UINT s) override { return real_->DrawPrimitiveUP(t, pc, d, s); }
    HRESULT STDMETHODCALLTYPE DrawIndexedPrimitiveUP(D3DPRIMITIVETYPE t, UINT mi, UINT nv, UINT pc, CONST void* id, D3DFORMAT idf, CONST void* vd, UINT vs) override { return real_->DrawIndexedPrimitiveUP(t, mi, nv, pc, id, idf, vd, vs); }
    HRESULT STDMETHODCALLTYPE ProcessVertices(UINT s, UINT d, UINT vc, IDirect3DVertexBuffer9* db, IDirect3DVertexDeclaration9* vd, DWORD f) override { return real_->ProcessVertices(s, d, vc, db, vd, f); }
    HRESULT STDMETHODCALLTYPE CreateVertexDeclaration(CONST D3DVERTEXELEMENT9* e, IDirect3DVertexDeclaration9** pp) override { return real_->CreateVertexDeclaration(e, pp); }
    HRESULT STDMETHODCALLTYPE SetVertexDeclaration(IDirect3DVertexDeclaration9* d) override { return real_->SetVertexDeclaration(d); }
    HRESULT STDMETHODCALLTYPE GetVertexDeclaration(IDirect3DVertexDeclaration9** pp) override { return real_->GetVertexDeclaration(pp); }
    HRESULT STDMETHODCALLTYPE SetFVF(DWORD f) override { return real_->SetFVF(f); }
    HRESULT STDMETHODCALLTYPE GetFVF(DWORD* f) override { return real_->GetFVF(f); }
    HRESULT STDMETHODCALLTYPE CreateVertexShader(CONST DWORD* f, IDirect3DVertexShader9** pp) override { return real_->CreateVertexShader(f, pp); }
    HRESULT STDMETHODCALLTYPE SetVertexShader(IDirect3DVertexShader9* s) override { return real_->SetVertexShader(s); }
    HRESULT STDMETHODCALLTYPE GetVertexShader(IDirect3DVertexShader9** pp) override { return real_->GetVertexShader(pp); }
    HRESULT STDMETHODCALLTYPE SetVertexShaderConstantF(UINT s, CONST float* d, UINT c) override { return real_->SetVertexShaderConstantF(s, d, c); }
    HRESULT STDMETHODCALLTYPE GetVertexShaderConstantF(UINT s, float* d, UINT c) override { return real_->GetVertexShaderConstantF(s, d, c); }
    HRESULT STDMETHODCALLTYPE SetVertexShaderConstantI(UINT s, CONST int* d, UINT c) override { return real_->SetVertexShaderConstantI(s, d, c); }
    HRESULT STDMETHODCALLTYPE GetVertexShaderConstantI(UINT s, int* d, UINT c) override { return real_->GetVertexShaderConstantI(s, d, c); }
    HRESULT STDMETHODCALLTYPE SetVertexShaderConstantB(UINT s, CONST BOOL* d, UINT c) override { return real_->SetVertexShaderConstantB(s, d, c); }
    HRESULT STDMETHODCALLTYPE GetVertexShaderConstantB(UINT s, BOOL* d, UINT c) override { return real_->GetVertexShaderConstantB(s, d, c); }
    HRESULT STDMETHODCALLTYPE SetStreamSource(UINT n, IDirect3DVertexBuffer9* d, UINT o, UINT s) override { return real_->SetStreamSource(n, d, o, s); }
    HRESULT STDMETHODCALLTYPE GetStreamSource(UINT n, IDirect3DVertexBuffer9** pp, UINT* o, UINT* s) override { return real_->GetStreamSource(n, pp, o, s); }
    HRESULT STDMETHODCALLTYPE SetStreamSourceFreq(UINT n, UINT d) override { return real_->SetStreamSourceFreq(n, d); }
    HRESULT STDMETHODCALLTYPE GetStreamSourceFreq(UINT n, UINT* d) override { return real_->GetStreamSourceFreq(n, d); }
    HRESULT STDMETHODCALLTYPE SetIndices(IDirect3DIndexBuffer9* d) override { return real_->SetIndices(d); }
    HRESULT STDMETHODCALLTYPE GetIndices(IDirect3DIndexBuffer9** pp) override { return real_->GetIndices(pp); }
    HRESULT STDMETHODCALLTYPE CreatePixelShader(CONST DWORD* f, IDirect3DPixelShader9** pp) override { return real_->CreatePixelShader(f, pp); }
    HRESULT STDMETHODCALLTYPE SetPixelShader(IDirect3DPixelShader9* s) override { return real_->SetPixelShader(s); }
    HRESULT STDMETHODCALLTYPE GetPixelShader(IDirect3DPixelShader9** pp) override { return real_->GetPixelShader(pp); }
    HRESULT STDMETHODCALLTYPE SetPixelShaderConstantF(UINT s, CONST float* d, UINT c) override { return real_->SetPixelShaderConstantF(s, d, c); }
    HRESULT STDMETHODCALLTYPE GetPixelShaderConstantF(UINT s, float* d, UINT c) override { return real_->GetPixelShaderConstantF(s, d, c); }
    HRESULT STDMETHODCALLTYPE SetPixelShaderConstantI(UINT s, CONST int* d, UINT c) override { return real_->SetPixelShaderConstantI(s, d, c); }
    HRESULT STDMETHODCALLTYPE GetPixelShaderConstantI(UINT s, int* d, UINT c) override { return real_->GetPixelShaderConstantI(s, d, c); }
    HRESULT STDMETHODCALLTYPE SetPixelShaderConstantB(UINT s, CONST BOOL* d, UINT c) override { return real_->SetPixelShaderConstantB(s, d, c); }
    HRESULT STDMETHODCALLTYPE GetPixelShaderConstantB(UINT s, BOOL* d, UINT c) override { return real_->GetPixelShaderConstantB(s, d, c); }
    HRESULT STDMETHODCALLTYPE DrawRectPatch(UINT h, CONST float* n, CONST D3DRECTPATCH_INFO* i) override { return real_->DrawRectPatch(h, n, i); }
    HRESULT STDMETHODCALLTYPE DrawTriPatch(UINT h, CONST float* n, CONST D3DTRIPATCH_INFO* i) override { return real_->DrawTriPatch(h, n, i); }
    HRESULT STDMETHODCALLTYPE DeletePatch(UINT h) override { return real_->DeletePatch(h); }
    HRESULT STDMETHODCALLTYPE CreateQuery(D3DQUERYTYPE t, IDirect3DQuery9** pp) override { return real_->CreateQuery(t, pp); }
};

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
            HWND targetHwnd = (pp && pp->hDeviceWindow) ? pp->hDeviceWindow : hFocusWindow;
            EnsureWndProcHooked(targetHwnd);
            *ppDev = new ProxyDirect3DDevice9(realDev);
            char buf[160];
            snprintf(buf, sizeof(buf), "CreateDevice wrapped! hwnd=0x%p backbuf=%ux%u windowed=%d",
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
    if (g_gameHwnd && g_origWndProc && IsWindow(g_gameHwnd)) {
        SetWindowLongPtrW(g_gameHwnd, GWLP_WNDPROC, (LONG_PTR)g_origWndProc);
        g_origWndProc = nullptr;
        g_gameHwnd = nullptr;
    }
    if (g_uiStarted.exchange(false)) {
        FruitUiShutdown();
    }
}
