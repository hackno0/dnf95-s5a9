#include "dragon_ui.h"
#include "fruit_ui.h"
#include "fruit_net.h"
#include <gdiplus.h>
#include <atomic>
#include <cstring>
#include <algorithm>
#include <vector>
#include <string>
#include <cmath>

using namespace Gdiplus;

namespace {

constexpr int kTexW = 128;
constexpr int kTexH = 64;
constexpr int kCellPitch = 64;

struct ScreenVertex {
    float x, y, z, rhw;
    DWORD color;
    float u, v;
};
constexpr DWORD kVertexFvf = D3DFVF_XYZRHW | D3DFVF_DIFFUSE | D3DFVF_TEX1;

struct DragonRuntime {
    std::atomic<bool> dirty{true};
    bool inTown = false;
    DWORD lastPollTick = 0;

    int backbufW = 1600;
    int backbufH = 900;
    int btnPx = 39;
    RECT rcLeft{0, 0, 0, 0};
    RECT rcRight{0, 0, 0, 0};

    int hoverBtn = 0;   // 0=none, 1=left, 2=right
    int pressedBtn = 0; // 0=none, 1=left, 2=right

    ULONG_PTR gdiToken = 0;
    bool ownGdi = false;
    Bitmap* canvas = nullptr;
    IDirect3DTexture9* tex = nullptr;
    IDirect3DVertexBuffer9* vb = nullptr;
    int vbBbW = 0;
    int vbBbH = 0;
    int vbBtnPx = 0;
    bool texUploaded = false;
};

DragonRuntime g_dr;

void EnsureGdi() {
    if (!g_dr.canvas) {
        GdiplusStartupInput si;
        if (GdiplusStartup(&g_dr.gdiToken, &si, nullptr) == Ok) {
            g_dr.ownGdi = true;
        }
        g_dr.canvas = new Bitmap(kTexW, kTexH, PixelFormat32bppARGB);
    }
}

void UpdateButtonRects(int W, int H) {
    g_dr.backbufW = W;
    g_dr.backbufH = H;
    float scale = std::min((float)W / 800.0f, (float)H / 600.0f);
    float hudLeft = ((float)W - 800.0f * scale) * 0.5f;
    int btnPx = std::clamp((int)std::lround(26.0f * scale), 24, 60);
    int gapPx = std::max(2, (int)std::lround(2.0f * scale));
    int x1 = (int)std::lround(hudLeft + 62.0f * scale);
    int x2 = x1 + btnPx + gapPx;
    int y  = (int)std::lround(500.0f * scale);
    g_dr.rcLeft  = { x1, y, x1 + btnPx, y + btnPx };
    g_dr.rcRight = { x2, y, x2 + btnPx, y + btnPx };
    if (g_dr.btnPx != btnPx) {
        g_dr.btnPx = btnPx;
        g_dr.dirty.store(true);
    }
}

void DrawOfficialBevelButton(Graphics& g, int ox, int oy, int sz, const std::wstring& label,
                             bool active, bool hovered, bool pressed, bool busy) {
    // 精确复刻国服 DNF 暗金双层切角小方钮（按分辨率等比缩放）
    float x = (float)ox + (pressed ? 0.5f : 0.0f);
    float y = (float)oy + (pressed ? 0.5f : 0.0f);
    float w = (float)sz;
    float h = (float)sz;

    // 外层深青铜倒角底（四角各留 1px 切角透明）
    SolidBrush outerBg(hovered ? Color(255, 58, 47, 30) : Color(255, 34, 28, 19));
    g.FillRectangle(&outerBg, (float)ox + 1.0f, (float)oy, w - 2.0f, h);
    g.FillRectangle(&outerBg, (float)ox, (float)oy + 1.0f, w, h - 2.0f);

    // 暗金金属主框（上亮下暗微渐变）
    Color goldTop = hovered ? Color(255, 212, 184, 118)
                            : (active ? Color(255, 162, 138, 88) : Color(255, 128, 110, 74));
    Color goldBot = hovered ? Color(255, 150, 126, 78)
                            : (active ? Color(255, 108, 92, 56) : Color(255, 86, 73, 46));
    LinearGradientBrush frameBr(PointF(x, y + 1.0f), PointF(x, y + h - 1.0f), goldTop, goldBot);
    Pen framePen(&frameBr, 1.0f);
    g.DrawRectangle(&framePen, (float)ox + 1.5f, (float)oy + 1.5f, w - 3.0f, h - 3.0f);

    // 内层暗褐黑衬底
    LinearGradientBrush innerFill(
        PointF(x, y + 2.0f),
        PointF(x, y + h - 2.0f),
        pressed ? Color(255, 12, 11, 9) : (active ? Color(255, 28, 24, 17) : Color(255, 22, 20, 16)),
        pressed ? Color(255, 20, 17, 13) : Color(255, 10, 9, 8));
    g.FillRectangle(&innerFill, (float)ox + 2.0f, (float)oy + 2.0f, w - 4.0f, h - 4.0f);

    // 内高光边线（模拟官方斜切金属质感）
    Pen innerHi(active ? Color(130, 186, 154, 90) : Color(95, 120, 102, 66), 1.0f);
    g.DrawRectangle(&innerHi, (float)ox + 2.5f, (float)oy + 2.5f, w - 5.0f, h - 5.0f);

    if (busy) {
        SolidBrush dimBr(Color(75, 0, 0, 0));
        g.FillRectangle(&dimBr, (float)ox + 2.0f, (float)oy + 2.0f, w - 4.0f, h - 4.0f);
    }

    // 拆分换行：单行2字居中 / 两行四字（解除\n召唤 / 解除\n骑乘 / 解除\n变身）
    size_t nl = label.find(L'\n');
    Color txtCol = hovered ? Color(255, 255, 240, 186)
                           : (active ? Color(255, 226, 206, 148) : Color(255, 206, 189, 138));
    Color shdCol(240, 0, 0, 0);

    StringFormat sf(StringFormat::GenericTypographic());
    sf.SetAlignment(StringAlignmentCenter);
    sf.SetLineAlignment(StringAlignmentCenter);
    sf.SetFormatFlags(StringFormatFlagsNoWrap | StringFormatFlagsNoClip);

    SolidBrush shdBr(shdCol);
    SolidBrush txtBr(txtCol);

    if (nl == std::wstring::npos) {
        float pxSize = w * 0.34f;
        Font font(L"Microsoft YaHei", pxSize, FontStyleBold, UnitPixel);
        RectF rcShd(x + 1.0f, y + 1.5f, w, h);
        RectF rcTxt(x,        y + 0.5f, w, h);
        g.DrawString(label.c_str(), -1, &font, rcShd, &sf, &shdBr);
        g.DrawString(label.c_str(), -1, &font, rcTxt, &sf, &txtBr);
    } else {
        std::wstring top = label.substr(0, nl);
        std::wstring bot = label.substr(nl + 1);
        float pxSize = w * 0.31f;
        Font font(L"Microsoft YaHei", pxSize, FontStyleBold, UnitPixel);
        float topY = y + h * 0.08f;
        float botY = y + h * 0.48f;
        float lineH = h * 0.42f;
        RectF rcTopShd(x + 1.0f, topY + 1.0f, w, lineH);
        RectF rcTopTxt(x,        topY,        w, lineH);
        RectF rcBotShd(x + 1.0f, botY + 1.0f, w, lineH);
        RectF rcBotTxt(x,        botY,        w, lineH);
        g.DrawString(top.c_str(), -1, &font, rcTopShd, &sf, &shdBr);
        g.DrawString(top.c_str(), -1, &font, rcTopTxt, &sf, &txtBr);
        g.DrawString(bot.c_str(), -1, &font, rcBotShd, &sf, &shdBr);
        g.DrawString(bot.c_str(), -1, &font, rcBotTxt, &sf, &txtBr);
    }
}

void RepaintDragonCanvas(const FruitSharedState::DragonState& ds) {
    EnsureGdi();
    if (!g_dr.canvas) return;
    Graphics g(g_dr.canvas);
    g.Clear(Color(0, 0, 0, 0));
    g.SetSmoothingMode(SmoothingModeNone);
    g.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);

    std::wstring leftLabel = ds.summonActive ? ds.leftActiveLabel : ds.leftIdleLabel;
    std::wstring rightLabel = ds.rideActive ? ds.rightActiveLabel : ds.rightIdleLabel;
    if (leftLabel.empty()) leftLabel = ds.summonActive ? L"解除\n召唤" : L"召唤";
    if (rightLabel.empty()) rightLabel = ds.rideActive ? L"解除\n骑乘" : L"骑乘";

    int sz = std::clamp(g_dr.btnPx, 24, 60);
    DrawOfficialBevelButton(g, 0,          0, sz, leftLabel,  ds.summonActive, g_dr.hoverBtn == 1, g_dr.pressedBtn == 1, ds.actionInFlight);
    DrawOfficialBevelButton(g, kCellPitch, 0, sz, rightLabel, ds.rideActive,   g_dr.hoverBtn == 2, g_dr.pressedBtn == 2, ds.actionInFlight);
}

bool UploadDragonCanvas(IDirect3DDevice9* dev) {
    if (!dev || !g_dr.canvas) return false;
    if (!g_dr.tex) {
        if (FAILED(dev->CreateTexture(kTexW, kTexH, 1, D3DUSAGE_DYNAMIC, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &g_dr.tex, nullptr)))
            return false;
    }
    BitmapData bd{};
    Rect lockRc(0, 0, kTexW, kTexH);
    if (g_dr.canvas->LockBits(&lockRc, ImageLockModeRead, PixelFormat32bppARGB, &bd) != Ok)
        return false;

    D3DLOCKED_RECT lr{};
    bool ok = false;
    if (SUCCEEDED(g_dr.tex->LockRect(0, &lr, nullptr, D3DLOCK_DISCARD))) {
        const BYTE* src = static_cast<const BYTE*>(bd.Scan0);
        BYTE* dst = static_cast<BYTE*>(lr.pBits);
        for (int y = 0; y < kTexH; ++y) {
            memcpy(dst + y * lr.Pitch, src + y * bd.Stride, kTexW * 4);
        }
        g_dr.tex->UnlockRect(0);
        ok = true;
    }
    g_dr.canvas->UnlockBits(&bd);
    return ok;
}

bool EnsureAndUploadDragonVb(IDirect3DDevice9* dev, int bbW, int bbH, int sz) {
    if (!dev) return false;
    if (!g_dr.vb) {
        if (FAILED(dev->CreateVertexBuffer(sizeof(ScreenVertex) * 8,
                                           D3DUSAGE_DYNAMIC | D3DUSAGE_WRITEONLY,
                                           kVertexFvf, D3DPOOL_DEFAULT, &g_dr.vb, nullptr))) {
            return false;
        }
        g_dr.vbBbW = 0;
    }
    if (g_dr.vbBbW != bbW || g_dr.vbBbH != bbH || g_dr.vbBtnPx != sz) {
        ScreenVertex* verts = nullptr;
        if (FAILED(g_dr.vb->Lock(0, sizeof(ScreenVertex) * 8, reinterpret_cast<void**>(&verts), D3DLOCK_DISCARD)) || !verts)
            return false;
        auto fillQuad = [&](int idx, const RECT& rc, int srcX, int srcY) {
            float x0 = (float)rc.left - 0.5f;
            float y0 = (float)rc.top - 0.5f;
            float x1 = (float)rc.right - 0.5f;
            float y1 = (float)rc.bottom - 0.5f;
            float u0 = (float)srcX / (float)kTexW;
            float v0 = (float)srcY / (float)kTexH;
            float u1 = (float)(srcX + sz) / (float)kTexW;
            float v1 = (float)(srcY + sz) / (float)kTexH;
            verts[idx + 0] = { x0, y0, 0.0f, 1.0f, 0xFFFFFFFF, u0, v0 };
            verts[idx + 1] = { x1, y0, 0.0f, 1.0f, 0xFFFFFFFF, u1, v0 };
            verts[idx + 2] = { x0, y1, 0.0f, 1.0f, 0xFFFFFFFF, u0, v1 };
            verts[idx + 3] = { x1, y1, 0.0f, 1.0f, 0xFFFFFFFF, u1, v1 };
        };
        fillQuad(0, g_dr.rcLeft,  0,          0);
        fillQuad(4, g_dr.rcRight, kCellPitch, 0);
        g_dr.vb->Unlock();
        g_dr.vbBbW = bbW;
        g_dr.vbBbH = bbH;
        g_dr.vbBtnPx = sz;
    }
    return true;
}

bool ClientToBb(HWND hwnd, LPARAM lParam, int& bx, int& by) {
    RECT cr{};
    if (!GetClientRect(hwnd, &cr) || cr.right <= 0 || cr.bottom <= 0) return false;
    int cx = (short)LOWORD(lParam);
    int cy = (short)HIWORD(lParam);
    bx = (int)((long long)cx * g_dr.backbufW / cr.right);
    by = (int)((long long)cy * g_dr.backbufH / cr.bottom);
    return true;
}

int HitTestBtn(int x, int y) {
    POINT pt{x, y};
    if (PtInRect(&g_dr.rcLeft, pt)) return 1;
    if (PtInRect(&g_dr.rcRight, pt)) return 2;
    return 0;
}

int GetPngClsid(CLSID* outClsid) {
    UINT num = 0, size = 0;
    GetImageEncodersSize(&num, &size);
    if (size == 0) return -1;
    std::vector<BYTE> buf(size);
    auto info = reinterpret_cast<ImageCodecInfo*>(buf.data());
    GetImageEncoders(num, size, info);
    for (UINT i = 0; i < num; ++i) {
        if (wcscmp(info[i].MimeType, L"image/png") == 0) {
            *outClsid = info[i].Clsid;
            return (int)i;
        }
    }
    return -1;
}

} // namespace

void DragonUiInit() {
    EnsureGdi();
    FruitNetSetDragonDirty(&g_dr.dirty);
}

void DragonUiShutdown() {
    FruitNetSetDragonDirty(nullptr);
    DragonUiOnLostDevice();
    delete g_dr.canvas;
    g_dr.canvas = nullptr;
    if (g_dr.ownGdi) {
        GdiplusShutdown(g_dr.gdiToken);
        g_dr.ownGdi = false;
    }
}

void DragonUiOnLostDevice() {
    if (g_dr.tex) {
        g_dr.tex->Release();
        g_dr.tex = nullptr;
    }
    if (g_dr.vb) {
        g_dr.vb->Release();
        g_dr.vb = nullptr;
    }
    g_dr.vbBbW = 0;
    g_dr.vbBbH = 0;
    g_dr.vbBtnPx = 0;
    g_dr.texUploaded = false;
}

void DragonUiTick(bool inTown) {
    bool prevTown = g_dr.inTown;
    g_dr.inTown = inTown;
    if (!inTown) {
        if (prevTown) {
            g_dr.hoverBtn = 0;
            g_dr.pressedBtn = 0;
            g_dr.dirty.store(true);
        }
        return;
    }
    DWORD now = GetTickCount();
    if (!prevTown || g_dr.lastPollTick == 0 || now - g_dr.lastPollTick >= 2000) {
        g_dr.lastPollTick = now;
        FruitNetPollDragonState();
    }
}

bool DragonUiShouldRender() {
    if (!g_dr.inTown) return false;
    FruitSharedState* st = FruitUiGetSharedState();
    return st && st->dragonVisibleAtom.load(std::memory_order_relaxed);
}

void DragonUiRender(IDirect3DDevice9* device, int backbufW, int backbufH) {
    if (!device || !g_dr.inTown) return;
    FruitSharedState* st = FruitUiGetSharedState();
    if (!st || !st->dragonVisibleAtom.load(std::memory_order_relaxed)) return;

    UpdateButtonRects(backbufW, backbufH);
    if (g_dr.dirty.exchange(false) || !g_dr.texUploaded) {
        FruitSharedState::DragonState snap;
        {
            std::lock_guard<std::mutex> lk(st->mtx);
            if (!st->dragon.enabled || !st->dragon.eligible || !st->dragon.inTown) return;
            snap = st->dragon;
        }
        RepaintDragonCanvas(snap);
        g_dr.texUploaded = UploadDragonCanvas(device);
    }
    if (g_dr.tex && EnsureAndUploadDragonVb(device, backbufW, backbufH, g_dr.btnPx)) {
        device->SetTexture(0, g_dr.tex);
        device->SetFVF(kVertexFvf);
        device->SetStreamSource(0, g_dr.vb, 0, sizeof(ScreenVertex));
        device->DrawPrimitive(D3DPT_TRIANGLESTRIP, 0, 2);
        device->DrawPrimitive(D3DPT_TRIANGLESTRIP, 4, 2);
    }
}

bool DragonUiHandleWndProc(HWND hwnd, UINT msg, WPARAM /*wParam*/, LPARAM lParam) {
    if (!DragonUiShouldRender()) return false;
    if (msg != WM_MOUSEMOVE && msg != WM_LBUTTONDOWN && msg != WM_LBUTTONUP && msg != WM_LBUTTONDBLCLK)
        return false;

    int bx = 0, by = 0;
    if (!ClientToBb(hwnd, lParam, bx, by)) return false;
    int hit = HitTestBtn(bx, by);

    if (msg == WM_MOUSEMOVE) {
        if (g_dr.hoverBtn != hit) {
            g_dr.hoverBtn = hit;
            g_dr.dirty.store(true);
        }
        return hit != 0 || g_dr.pressedBtn != 0;
    }

    if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONDBLCLK) {
        if (hit != 0) {
            g_dr.pressedBtn = hit;
            g_dr.hoverBtn = hit;
            g_dr.dirty.store(true);
            return true;
        }
        return false;
    }

    if (msg == WM_LBUTTONUP) {
        int wasPressed = g_dr.pressedBtn;
        g_dr.pressedBtn = 0;
        if (wasPressed != 0) {
            g_dr.dirty.store(true);
            if (hit == wasPressed) {
                FruitNetTriggerDragonAction(wasPressed == 1 ? "summon" : "ride");
            }
            return true;
        }
        return hit != 0;
    }

    return false;
}

bool DragonUiDumpPreviewPng(const wchar_t* idlePngPath, const wchar_t* activePngPath) {
    EnsureGdi();
    CLSID pngClsid{};
    if (GetPngClsid(&pngClsid) < 0) return false;

    int prevBtnPx = g_dr.btnPx;
    g_dr.btnPx = 39;

    auto SaveStrip3x = [&](const FruitSharedState::DragonState& ds, const wchar_t* outPath) -> bool {
        if (!outPath) return true;
        RepaintDragonCanvas(ds);

        constexpr int kSz = 39;
        constexpr int kGap = 3;
        constexpr int kStripW = kSz * 2 + kGap; // 81
        constexpr int kStripH = kSz;            // 39
        Bitmap strip(kStripW, kStripH, PixelFormat32bppARGB);
        {
            Graphics sg(&strip);
            sg.Clear(Color(255, 212, 192, 158));
            sg.DrawImage(g_dr.canvas, Rect(0, 0, kSz, kSz), 0, 0, kSz, kSz, UnitPixel);
            sg.DrawImage(g_dr.canvas, Rect(kSz + kGap, 0, kSz, kSz), kCellPitch, 0, kSz, kSz, UnitPixel);
        }

        Bitmap zoomed(kStripW * 3, kStripH * 3, PixelFormat32bppARGB);
        Graphics zg(&zoomed);
        zg.SetInterpolationMode(InterpolationModeNearestNeighbor);
        zg.SetPixelOffsetMode(PixelOffsetModeHalf);
        zg.DrawImage(&strip, Rect(0, 0, kStripW * 3, kStripH * 3), 0, 0, kStripW, kStripH, UnitPixel);
        return zoomed.Save(outPath, &pngClsid, nullptr) == Ok;
    };

    FruitSharedState::DragonState idle;
    idle.enabled = true; idle.eligible = true; idle.inTown = true;
    idle.summonActive = false; idle.rideActive = false;
    idle.leftIdleLabel = L"召唤"; idle.rightIdleLabel = L"变身";

    FruitSharedState::DragonState act;
    act.enabled = true; act.eligible = true; act.inTown = true;
    act.summonActive = true; act.rideActive = true;
    act.leftActiveLabel = L"解除\n召唤"; act.rightActiveLabel = L"解除\n变身";

    bool ok = SaveStrip3x(idle, idlePngPath) && SaveStrip3x(act, activePngPath);
    g_dr.btnPx = prevBtnPx;
    return ok;
}
