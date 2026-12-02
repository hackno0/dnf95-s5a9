#include "fruit_ui.h"
#include "fruit_net.h"
#include <gdiplus.h>
#include <mmsystem.h>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <algorithm>
#include <vector>
#include <string>
#include <atomic>

using namespace Gdiplus;

namespace {

constexpr int kPanelW = 840;
constexpr int kPanelH = 560;
constexpr int kBoardX = 12;
constexpr int kBoardY = 72;
constexpr int kBoardW = 414; // 6px pad + 7*56 + 6*2 + 6px pad = 416 -> 416x416
constexpr int kBoardH = 416;
constexpr int kTileSize = 56;
constexpr int kTileGap = 2;
constexpr int kBoardPad = 6;

constexpr int kSideX = 438;
constexpr int kSideY = 72;
constexpr int kSideW = 390;
constexpr int kSideH = 416;

constexpr int kBetBarY = 494;
constexpr int kBetBarH = 58;

struct ScreenVertex {
    float x, y, z, rhw;
    DWORD color;
    float u, v;
};
constexpr DWORD kVertexFvf = D3DFVF_XYZRHW | D3DFVF_DIFFUSE | D3DFVF_TEX1;

// === 内存合成复古街机音效（无需任何外部 wav 文件） ===
struct SoundBank {
    std::vector<BYTE> coin, tick, win, jackpot, lose;
    bool muted = false;

    static std::vector<BYTE> MakeWav(const std::vector<std::pair<float, float>>& notes, float vol = 0.25f) {
        const int sr = 22050;
        std::vector<short> pcm;
        for (auto [freq, sec] : notes) {
            int n = (int)(sr * sec);
            for (int i = 0; i < n; ++i) {
                float t = (float)i / sr;
                float env = 1.0f - (float)i / (float)std::max(1, n);
                env = env * env;
                float wave = sinf(6.2831853f * freq * t);
                // 加入轻微三次谐波营造街机清脆感
                wave = 0.78f * wave + 0.22f * sinf(18.8495559f * freq * t);
                int s = (int)(wave * env * vol * 32767.0f);
                pcm.push_back((short)std::clamp(s, -32767, 32767));
            }
        }
        DWORD dataBytes = (DWORD)(pcm.size() * sizeof(short));
        DWORD riffSize = 36 + dataBytes;
        std::vector<BYTE> wav(44 + dataBytes);
        memcpy(&wav[0], "RIFF", 4);
        memcpy(&wav[4], &riffSize, 4);
        memcpy(&wav[8], "WAVEfmt ", 8);
        DWORD fmtSize = 16; WORD fmtTag = 1, ch = 1, align = 2, bps = 16;
        DWORD sampleRate = sr, byteRate = sr * 2;
        memcpy(&wav[16], &fmtSize, 4);
        memcpy(&wav[20], &fmtTag, 2);
        memcpy(&wav[22], &ch, 2);
        memcpy(&wav[24], &sampleRate, 4);
        memcpy(&wav[28], &byteRate, 4);
        memcpy(&wav[32], &align, 2);
        memcpy(&wav[34], &bps, 2);
        memcpy(&wav[36], "data", 4);
        memcpy(&wav[40], &dataBytes, 4);
        if (dataBytes > 0) memcpy(&wav[44], pcm.data(), dataBytes);
        return wav;
    }

    void Init() {
        coin = MakeWav({{980.0f, 0.045f}, {1480.0f, 0.07f}}, 0.22f);
        tick = MakeWav({{660.0f, 0.032f}}, 0.14f);
        win = MakeWav({{523.25f, 0.07f}, {659.25f, 0.07f}, {783.99f, 0.07f}, {1046.5f, 0.16f}}, 0.26f);
        jackpot = MakeWav({{523.25f, 0.065f}, {659.25f, 0.065f}, {783.99f, 0.065f}, {1046.5f, 0.08f}, {1318.5f, 0.08f}, {1568.0f, 0.22f}}, 0.28f);
        lose = MakeWav({{310.0f, 0.09f}, {220.0f, 0.14f}}, 0.20f);
    }

    void Play(const std::vector<BYTE>& buf) const {
        if (muted || buf.empty()) return;
        PlaySoundW(reinterpret_cast<LPCWSTR>(buf.data()), nullptr, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
    }
};

// === 交互状态与动画状态 ===
struct UiRuntime {
    ULONG_PTR gdiToken = 0;
    bool gdiReady = false;

    FruitSharedState shared;
    std::atomic<bool> dirty{true};
    SoundBank sfx;

    bool isOpen = false;
    bool skipAnim = false;
    int activeTab = 1; // 0=本局结算, 1=排行榜

    // HUD 活动栏图标位置（像素坐标，支持 Ctrl+左键拖动微调并写入 FruitMachine.ini）
    int lastBackbufW = 1024;
    int lastBackbufH = 576;
    int iconUserDx = 0;
    int iconUserDy = 0;
    RECT iconRect{};
    bool iconHover = false;
    bool iconDragging = false;
    POINT iconDragStart{};
    int iconDragOrigDx = 0;
    int iconDragOrigDy = 0;

    // 面板屏幕映射矩形（在 backbuffer 坐标系内）
    float panelScreenX = 92.0f;
    float panelScreenY = 8.0f;
    float panelScale = 1.0f;
    bool panelUserMoved = false;
    bool panelDragging = false;
    POINT panelDragStart{};
    float panelDragOrigX = 0;
    float panelDragOrigY = 0;

    int hoverLogicalX = -1;
    int hoverLogicalY = -1;

    // 跑马灯动画状态
    bool animating = false;
    int cursorIdx = 0;
    int animStepsDone = 0;
    int animTotalSteps = 0;
    DWORD lastStepTick = 0;
    FruitSpinResponse activeAnimResult;
    bool chaseAnimating = false;
    int chaseFrame = 0;
    DWORD lastChaseTick = 0;
    std::vector<int> hitTileIndices;
    std::vector<int> chaseSlots; // 3 icons displayed in center circle

    DWORD lastJpRotateTick = 0;
    DWORD lastPulseTick = 0;
    std::wstring toastMsg;
    bool toastErr = false;
    DWORD toastUntilTick = 0;

    // GDI+ 缓存位图 & D3D9 动态纹理
    Bitmap* cachedBoardBmp = nullptr;
    Bitmap* panelBmp = nullptr;
    Bitmap* iconBmp = nullptr;
    Bitmap* tooltipBmp = nullptr;

    IDirect3DTexture9* panelTex = nullptr;
    IDirect3DTexture9* iconTex = nullptr;
    IDirect3DTexture9* tooltipTex = nullptr;
    bool iconUploaded = false;
    bool tooltipUploaded = false;
    bool panelUploaded = false;
};

UiRuntime g_ui;

std::wstring GetIniPath() {
    wchar_t path[MAX_PATH]{};
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    std::wstring dir(path);
    size_t pos = dir.find_last_of(L"\\/");
    if (pos != std::wstring::npos) dir.resize(pos + 1);
    return dir + L"FruitMachine.ini";
}

void LoadUserPrefs() {
    std::wstring ini = GetIniPath();
    g_ui.iconUserDx = GetPrivateProfileIntW(L"HudIcon", L"OffsetX", 0, ini.c_str());
    g_ui.iconUserDy = GetPrivateProfileIntW(L"HudIcon", L"OffsetY", 0, ini.c_str());
    g_ui.skipAnim = GetPrivateProfileIntW(L"Prefs", L"SkipAnim", 0, ini.c_str()) != 0;
    g_ui.sfx.muted = GetPrivateProfileIntW(L"Prefs", L"Muted", 0, ini.c_str()) != 0;
}

void SaveUserPrefs() {
    std::wstring ini = GetIniPath();
    wchar_t buf[32];
    swprintf(buf, 32, L"%d", g_ui.iconUserDx); WritePrivateProfileStringW(L"HudIcon", L"OffsetX", buf, ini.c_str());
    swprintf(buf, 32, L"%d", g_ui.iconUserDy); WritePrivateProfileStringW(L"HudIcon", L"OffsetY", buf, ini.c_str());
    WritePrivateProfileStringW(L"Prefs", L"SkipAnim", g_ui.skipAnim ? L"1" : L"0", ini.c_str());
    WritePrivateProfileStringW(L"Prefs", L"Muted", g_ui.sfx.muted ? L"1" : L"0", ini.c_str());
}

void ShowToast(const std::wstring& msg, bool err = false) {
    g_ui.toastMsg = msg;
    g_ui.toastErr = err;
    g_ui.toastUntilTick = GetTickCount() + 2600;
    g_ui.dirty.store(true);
}

std::wstring FmtComma(long long val) {
    bool neg = val < 0;
    unsigned long long u = neg ? (unsigned long long)(-val) : (unsigned long long)val;
    std::wstring raw = std::to_wstring(u);
    std::wstring out;
    int cnt = 0;
    for (int i = (int)raw.size() - 1; i >= 0; --i) {
        if (cnt > 0 && cnt % 3 == 0) out.push_back(L',');
        out.push_back(raw[i]);
        cnt++;
    }
    if (neg) out.push_back(L'-');
    std::reverse(out.begin(), out.end());
    return out;
}

// === GDI+ 绘图辅助 ===
void AddRoundRectPath(GraphicsPath& p, float x, float y, float w, float h, float r) {
    float d = r * 2.0f;
    if (d > w) d = w;
    if (d > h) d = h;
    p.AddArc(x, y, d, d, 180.0f, 90.0f);
    p.AddArc(x + w - d, y, d, d, 270.0f, 90.0f);
    p.AddArc(x + w - d, y + h - d, d, d, 0.0f, 90.0f);
    p.AddArc(x, y + h - d, d, d, 90.0f, 90.0f);
    p.CloseFigure();
}

void FillGradRoundRect(Graphics& g, float x, float y, float w, float h, float r, Color cTop, Color cBot, Color border, float borderW = 1.0f) {
    GraphicsPath path;
    AddRoundRectPath(path, x, y, w, h, r);
    LinearGradientBrush br(PointF(x, y), PointF(x, y + h), cTop, cBot);
    g.FillPath(&br, &path);
    if (borderW > 0.0f) {
        Pen pen(border, borderW);
        g.DrawPath(&pen, &path);
    }
}

void DrawTextAligned(Graphics& g, const std::wstring& txt, const Font& font, const RectF& rc, Color col,
                     StringAlignment hAlign = StringAlignmentCenter, StringAlignment vAlign = StringAlignmentCenter) {
    SolidBrush br(col);
    StringFormat sf;
    sf.SetAlignment(hAlign);
    sf.SetLineAlignment(vAlign);
    sf.SetTrimming(StringTrimmingEllipsisCharacter);
    sf.SetFormatFlags(StringFormatFlagsNoWrap);
    g.DrawString(txt.c_str(), -1, &font, rc, &sf, &br);
}

// === 高质感矢量水果图标绘制 ===
void DrawFruitSymbol(Graphics& g, const std::string& sym, bool isBigBar, float x, float y, float sz) {
    float s = sz / 48.0f;
    auto S = [&](float v) { return v * s; };

    if (sym == "bar") {
        Color border = isBigBar ? Color(255, 246, 201, 76) : Color(255, 203, 213, 225);
        Color fill = isBigBar ? Color(255, 28, 20, 10) : Color(255, 24, 31, 41);
        Color textC = isBigBar ? Color(255, 255, 228, 133) : Color(255, 241, 245, 249);
        Font barFont(L"Arial Black", std::max(5.5f, S(7.5f)), FontStyleBold, UnitPixel);
        for (int row = 0; row < 3; ++row) {
            float ry = y + S(5.5f + row * 12.8f);
            FillGradRoundRect(g, x + S(5), ry, S(38), S(10.5f), S(2.0f), fill, Color(255, 10, 12, 16), border, std::max(1.0f, S(1.6f)));
            DrawTextAligned(g, L"BAR", barFont, RectF(x + S(5), ry, S(38), S(10.5f)), textC);
        }
        return;
    }

    if (sym == "seven") {
        Font f(L"Impact", std::max(12.0f, S(28.0f)), FontStyleBold, UnitPixel);
        DrawTextAligned(g, L"77", f, RectF(x + S(1), y + S(3), S(46), S(42)), Color(255, 90, 12, 12));
        DrawTextAligned(g, L"77", f, RectF(x, y + S(1), S(46), S(42)), Color(255, 255, 228, 130));
        Font fIn(L"Impact", std::max(11.0f, S(25.5f)), FontStyleBold, UnitPixel);
        DrawTextAligned(g, L"77", fIn, RectF(x + S(0.5f), y + S(2), S(45), S(40)), Color(255, 232, 42, 42));
        return;
    }

    if (sym == "star") {
        auto drawStar = [&](float cx, float cy, float ro, float ri) {
            PointF pts[10];
            for (int i = 0; i < 10; ++i) {
                float ang = -1.5707963f + i * 0.6283185f;
                float r = (i % 2 == 0) ? ro : ri;
                pts[i] = PointF(cx + cosf(ang) * r, cy + sinf(ang) * r);
            }
            LinearGradientBrush br(PointF(cx, cy - ro), PointF(cx, cy + ro), Color(255, 255, 248, 178), Color(255, 217, 148, 12));
            Pen pen(Color(255, 115, 62, 12), std::max(1.0f, S(1.4f)));
            g.FillPolygon(&br, pts, 10);
            g.DrawPolygon(&pen, pts, 10);
        };
        drawStar(x + S(18), y + S(19), S(13.5f), S(5.8f));
        drawStar(x + S(32), y + S(31), S(10.5f), S(4.5f));
        return;
    }

    if (sym == "watermelon") {
        // 完整圆西瓜 + 前方红瓤切片
        LinearGradientBrush rind(PointF(x + S(14), y + S(6)), PointF(x + S(34), y + S(28)), Color(255, 34, 197, 94), Color(255, 21, 128, 61));
        Pen darkP(Color(255, 5, 46, 22), std::max(1.0f, S(1.5f)));
        g.FillEllipse(&rind, x + S(13), y + S(7), S(22), S(22));
        g.DrawEllipse(&darkP, x + S(13), y + S(7), S(22), S(22));

        GraphicsPath slice;
        slice.AddPie(x + S(6), y + S(8), S(36), S(36), 0.0f, 180.0f);
        SolidBrush greenB(Color(255, 22, 163, 74));
        g.FillPath(&greenB, &slice);
        g.DrawPath(&darkP, &slice);

        GraphicsPath pith;
        pith.AddPie(x + S(9.5f), y + S(11.5f), S(29), S(29), 0.0f, 180.0f);
        SolidBrush pithB(Color(255, 220, 252, 231));
        g.FillPath(&pithB, &pith);

        GraphicsPath flesh;
        flesh.AddPie(x + S(12), y + S(14), S(24), S(24), 0.0f, 180.0f);
        SolidBrush redB(Color(255, 239, 68, 68));
        g.FillPath(&redB, &flesh);

        SolidBrush seedB(Color(255, 28, 25, 23));
        g.FillEllipse(&seedB, x + S(17), y + S(28), S(2.6f), S(3.5f));
        g.FillEllipse(&seedB, x + S(22.8f), y + S(30), S(2.6f), S(3.5f));
        g.FillEllipse(&seedB, x + S(28.5f), y + S(28), S(2.6f), S(3.5f));
        return;
    }

    if (sym == "bell") {
        SolidBrush topB(Color(255, 253, 224, 71));
        Pen rimP(Color(255, 113, 63, 18), std::max(1.0f, S(1.6f)));
        g.FillEllipse(&topB, x + S(20), y + S(5.5f), S(8), S(7));
        g.DrawEllipse(&rimP, x + S(20), y + S(5.5f), S(8), S(7));

        GraphicsPath body;
        PointF pts[] = {
            PointF(x + S(24), y + S(10)), PointF(x + S(34), y + S(12)),
            PointF(x + S(37), y + S(24)), PointF(x + S(41), y + S(33)),
            PointF(x + S(24), y + S(37)), PointF(x + S(7),  y + S(33)),
            PointF(x + S(11), y + S(24)), PointF(x + S(14), y + S(12))
        };
        body.AddClosedCurve(pts, 8, 0.35f);
        LinearGradientBrush br(PointF(x + S(10), y + S(10)), PointF(x + S(38), y + S(36)), Color(255, 254, 240, 138), Color(255, 180, 110, 12));
        g.FillPath(&br, &body);
        g.DrawPath(&rimP, &body);

        SolidBrush clapper(Color(255, 202, 138, 4));
        g.FillEllipse(&clapper, x + S(19.5f), y + S(34), S(9), S(8));
        g.DrawEllipse(&rimP, x + S(19.5f), y + S(34), S(9), S(8));
        return;
    }

    if (sym == "lemon") {
        LinearGradientBrush br(PointF(x + S(8), y + S(14)), PointF(x + S(40), y + S(38)), Color(255, 217, 249, 157), Color(255, 101, 163, 13));
        Pen pen(Color(255, 36, 62, 10), std::max(1.0f, S(1.6f)));
        g.FillEllipse(&br, x + S(7), y + S(14), S(34), S(24));
        g.DrawEllipse(&pen, x + S(7), y + S(14), S(34), S(24));
        SolidBrush leaf(Color(255, 34, 197, 94));
        g.FillEllipse(&leaf, x + S(25), y + S(7), S(12), S(7));
        SolidBrush hi(Color(115, 255, 255, 255));
        g.FillEllipse(&hi, x + S(13), y + S(18), S(10), S(4.5f));
        return;
    }

    if (sym == "orange") {
        LinearGradientBrush br(PointF(x + S(8), y + S(12)), PointF(x + S(36), y + S(40)), Color(255, 254, 215, 170), Color(255, 214, 78, 16));
        Pen pen(Color(255, 92, 32, 10), std::max(1.0f, S(1.6f)));
        g.FillEllipse(&br, x + S(8), y + S(13), S(27), S(27));
        g.DrawEllipse(&pen, x + S(8), y + S(13), S(27), S(27));
        SolidBrush leaf(Color(255, 34, 197, 94));
        g.FillEllipse(&leaf, x + S(22), y + S(7), S(12), S(6.5f));
        // 右下角橙子切片
        SolidBrush sliceOut(Color(255, 251, 146, 60));
        SolidBrush sliceIn(Color(255, 255, 237, 213));
        g.FillEllipse(&sliceOut, x + S(24), y + S(23), S(17), S(17));
        g.DrawEllipse(&pen, x + S(24), y + S(23), S(17), S(17));
        g.FillEllipse(&sliceIn, x + S(26.5f), y + S(25.5f), S(12), S(12));
        g.FillEllipse(&sliceOut, x + S(28), y + S(27), S(9), S(9));
        return;
    }

    // apple
    LinearGradientBrush br(PointF(x + S(10), y + S(12)), PointF(x + S(38), y + S(40)), Color(255, 252, 165, 165), Color(255, 185, 28, 28));
    Pen pen(Color(255, 80, 12, 12), std::max(1.0f, S(1.6f)));
    g.FillEllipse(&br, x + S(9), y + S(13), S(30), S(27));
    g.DrawEllipse(&pen, x + S(9), y + S(13), S(30), S(27));
    Pen stem(Color(255, 120, 53, 15), std::max(1.2f, S(2.2f)));
    g.DrawLine(&stem, x + S(24), y + S(14), x + S(27), y + S(6));
    SolidBrush leaf(Color(255, 34, 197, 94));
    g.FillEllipse(&leaf, x + S(25), y + S(8), S(11), S(6));
    SolidBrush hi(Color(110, 255, 255, 255));
    g.FillEllipse(&hi, x + S(14), y + S(18), S(6.5f), S(10.0f));
}

void TileToneColors(const std::string& tone, Color& cTop, Color& cBot, Color& cBorder) {
    cBorder = Color(115, 255, 255, 255);
    if (tone == "teal")            { cTop = Color(255, 27, 147, 150); cBot = Color(255, 15, 95, 104); }
    else if (tone == "green")      { cTop = Color(255, 47, 179, 92);  cBot = Color(255, 25, 116, 58); }
    else if (tone == "dark")       { cTop = Color(255, 46, 54, 66);   cBot = Color(255, 18, 22, 29);  cBorder = Color(255, 130, 148, 168); }
    else if (tone == "gold")       { cTop = Color(255, 68, 52, 22);   cBot = Color(255, 26, 20, 9);   cBorder = Color(255, 234, 179, 8); }
    else if (tone == "crimson")    { cTop = Color(255, 216, 54, 54);  cBot = Color(255, 139, 26, 26); }
    else if (tone == "rose")       { cTop = Color(255, 224, 82, 117); cBot = Color(255, 152, 37, 69); }
    else if (tone == "cyan")       { cTop = Color(255, 43, 165, 204); cBot = Color(255, 22, 104, 134); }
    else if (tone == "emerald")    { cTop = Color(255, 30, 168, 122); cBot = Color(255, 16, 101, 74); }
    else if (tone == "mint")       { cTop = Color(255, 59, 191, 139); cBot = Color(255, 29, 122, 85); }
    else if (tone == "amber")      { cTop = Color(255, 222, 147, 36); cBot = Color(255, 148, 89, 15); }
    else if (tone == "blue")       { cTop = Color(255, 41, 119, 194); cBot = Color(255, 22, 72, 122); }
    else if (tone == "scarlet")    { cTop = Color(255, 223, 69, 56);  cBot = Color(255, 148, 33, 25); }
    else if (tone == "ruby")       { cTop = Color(255, 194, 29, 45);  cBot = Color(255, 110, 13, 24); cBorder = Color(255, 248, 113, 113); }
    else if (tone == "lime")       { cTop = Color(255, 116, 185, 46); cBot = Color(255, 68, 118, 22); }
    else if (tone == "sky")        { cTop = Color(255, 41, 147, 209); cBot = Color(255, 21, 89, 134); }
    else if (tone == "luck_green") { cTop = Color(255, 74, 222, 128); cBot = Color(255, 21, 128, 61); cBorder = Color(255, 190, 242, 100); }
    else                           { cTop = Color(255, 250, 204, 21); cBot = Color(255, 185, 28, 28); cBorder = Color(255, 253, 224, 71); }
}

RectF GetTileLocalRect(int tileIdx) {
    const auto& t = kFruitBoard[tileIdx];
    float x = (float)(kBoardPad + t.col * (kTileSize + kTileGap));
    float y = (float)(kBoardPad + t.row * (kTileSize + kTileGap));
    return RectF(x, y, (float)kTileSize, (float)kTileSize);
}

void BuildStaticBoardCache() {
    delete g_ui.cachedBoardBmp;
    g_ui.cachedBoardBmp = new Bitmap(kBoardW + 2, kBoardH, PixelFormat32bppARGB);
    Graphics g(g_ui.cachedBoardBmp);
    g.SetSmoothingMode(SmoothingModeAntiAlias);
    g.SetTextRenderingHint(TextRenderingHintClearTypeGridFit);

    FillGradRoundRect(g, 0, 0, (float)(kBoardW + 1), (float)(kBoardH - 1), 4.0f,
                      Color(255, 10, 20, 29), Color(255, 7, 15, 23), Color(255, 53, 82, 115), 1.0f);

    // 中心 5x5 深青背景
    float cx = (float)(kBoardPad + (kTileSize + kTileGap));
    float cy = (float)(kBoardPad + (kTileSize + kTileGap));
    float cw = (float)(5 * kTileSize + 4 * kTileGap);
    FillGradRoundRect(g, cx, cy, cw, cw, 4.0f,
                      Color(255, 18, 42, 49), Color(255, 8, 19, 26), Color(255, 36, 64, 82), 1.0f);

    Font multFont(L"Microsoft YaHei UI", 10.5f, FontStyleBold, UnitPixel);
    Font luckFont(L"Arial Black", 10.5f, FontStyleBold, UnitPixel);

    for (int i = 0; i < 24; ++i) {
        const auto& t = kFruitBoard[i];
        RectF r = GetTileLocalRect(i);
        Color ct, cb, cbr;
        TileToneColors(t.tone, ct, cb, cbr);
        FillGradRoundRect(g, r.X, r.Y, r.Width, r.Height, 4.0f, ct, cb, cbr, 1.3f);

        if (t.isLuck) {
            DrawTextAligned(g, L"GOOD", luckFont, RectF(r.X, r.Y + 12, r.Width, 16), Color(255, 0, 0, 0));
            DrawTextAligned(g, L"GOOD", luckFont, RectF(r.X, r.Y + 11, r.Width, 16), Color(255, 255, 255, 255));
            DrawTextAligned(g, L"LUCK!", luckFont, RectF(r.X, r.Y + 28, r.Width, 16), Color(255, 0, 0, 0));
            DrawTextAligned(g, L"LUCK!", luckFont, RectF(r.X, r.Y + 27, r.Width, 16), Color(255, 255, 245, 180));
        } else {
            float isz = t.isSmall ? 33.0f : 39.0f;
            float ix = r.X + (r.Width - isz) * 0.5f;
            float iy = r.Y + (t.isSmall ? 4.0f : 1.5f);
            DrawFruitSymbol(g, t.symbol, t.multiplier >= 100, ix, iy, isz);

            SolidBrush strip(Color(215, 6, 12, 20));
            g.FillRectangle(&strip, r.X + 1.0f, r.Y + r.Height - 15.0f, r.Width - 2.0f, 14.0f);
            std::wstring mTxt = L"×" + std::to_wstring(t.multiplier);
            DrawTextAligned(g, mTxt, multFont, RectF(r.X, r.Y + r.Height - 15.5f, r.Width, 15.0f), Color(255, 255, 227, 148));
        }
    }
}

// === 构建图二风格的活动图标栏「水果机」原生态图标（64x64 超采样） ===
void BuildHudIconBitmap() {
    delete g_ui.iconBmp;
    g_ui.iconBmp = new Bitmap(64, 64, PixelFormat32bppARGB);
    Graphics g(g_ui.iconBmp);
    g.Clear(Color(0, 0, 0, 0));
    g.SetSmoothingMode(SmoothingModeAntiAlias);
    g.SetTextRenderingHint(TextRenderingHintClearTypeGridFit);

    // DNF 活动栏风格方形圆角金属微徽章（与 E / 周 / 月 同尺寸同质感）
    FillGradRoundRect(g, 3, 3, 58, 58, 10,
                      Color(255, 190, 42, 48), Color(255, 92, 16, 26), Color(255, 248, 206, 92), 3.2f);
    FillGradRoundRect(g, 7, 7, 50, 50, 7,
                      Color(110, 255, 232, 150), Color(25, 255, 180, 70), Color(90, 255, 240, 180), 1.2f);

    // 醒目双樱桃矢量图案
    Pen stem(Color(255, 110, 245, 145), 3.6f);
    stem.SetStartCap(LineCapRound); stem.SetEndCap(LineCapRound);
    g.DrawBezier(&stem, 22.0f, 34.0f, 23.0f, 15.0f, 34.0f, 13.0f, 40.0f, 12.0f);
    g.DrawBezier(&stem, 42.0f, 36.0f, 43.0f, 21.0f, 42.0f, 15.0f, 40.0f, 12.0f);

    SolidBrush leaf(Color(255, 74, 222, 128));
    g.FillEllipse(&leaf, 37.0f, 9.0f, 15.0f, 8.0f);

    LinearGradientBrush c1(PointF(10, 28), PointF(32, 52), Color(255, 255, 120, 120), Color(255, 205, 18, 28));
    LinearGradientBrush c2(PointF(30, 30), PointF(54, 54), Color(255, 255, 105, 105), Color(255, 185, 14, 24));
    Pen cRim(Color(255, 72, 6, 10), 2.2f);
    g.FillEllipse(&c1, 11.0f, 29.0f, 22.0f, 22.0f);
    g.DrawEllipse(&cRim, 11.0f, 29.0f, 22.0f, 22.0f);
    g.FillEllipse(&c2, 30.0f, 31.0f, 22.0f, 22.0f);
    g.DrawEllipse(&cRim, 30.0f, 31.0f, 22.0f, 22.0f);

    SolidBrush shine(Color(225, 255, 255, 255));
    g.FillEllipse(&shine, 15.5f, 33.5f, 6.0f, 6.0f);
    g.FillEllipse(&shine, 34.5f, 35.5f, 6.0f, 6.0f);

    // 构建悬浮 Tooltip 位图
    delete g_ui.tooltipBmp;
    g_ui.tooltipBmp = new Bitmap(168, 28, PixelFormat32bppARGB);
    Graphics tg(g_ui.tooltipBmp);
    tg.Clear(Color(0, 0, 0, 0));
    tg.SetSmoothingMode(SmoothingModeAntiAlias);
    tg.SetTextRenderingHint(TextRenderingHintClearTypeGridFit);
    FillGradRoundRect(tg, 1, 1, 166, 26, 4, Color(235, 16, 28, 44), Color(240, 9, 16, 26), Color(255, 217, 165, 62), 1.2f);
    Font tf(L"Microsoft YaHei UI", 12.0f, FontStyleBold, UnitPixel);
    DrawTextAligned(tg, L"幸运水果机 (点击打开)", tf, RectF(0, 0, 168, 28), Color(255, 255, 232, 162));
}

// === 逻辑矩形定义（绘制与点击 100% 共享） ===
RectF RcTitleBar()    { return RectF(2, 2, kPanelW - 36, 30); }
RectF RcTopClose()    { return RectF(kPanelW - 31, 6, 22, 22); }
RectF RcCharBtn()     { return RectF(396, 39, 134, 24); }
RectF RcRefreshBtn()  { return RectF(700, 39, 26, 24); }
RectF RcMuteBtn()     { return RectF(732, 39, 26, 24); }
RectF RcCloseBtn()    { return RectF(764, 39, 64, 24); }
RectF RcRepeatBtn()   { return RectF(kBoardX + 114, kBoardY + 318, 90, 26); }
RectF RcSkipBtn()     { return RectF(kBoardX + 214, kBoardY + 318, 90, 26); }
RectF RcTabSettle()   { return RectF(kSideX + 8, kSideY + 8, 184, 26); }
RectF RcTabRank()     { return RectF(kSideX + 198, kSideY + 8, 184, 26); }
RectF RcPeriod(int i) { return RectF(kSideX + 8 + i * 126.0f, kSideY + 40, 122, 23); }
RectF RcMode(int i)   { return RectF(kSideX + 8 + i * 190.0f, kSideY + 68, 184, 23); }
RectF RcBetBtn(int i) { return RectF(12.0f + i * 74.0f, (float)kBetBarY + 2, 70.0f, 54.0f); }
RectF RcStepBtn(int i){ return RectF(612.0f + i * 33.0f, (float)kBetBarY + 2, 30.0f, 19.0f); }
RectF RcClearBtn()    { return RectF(612.0f, (float)kBetBarY + 25, 76.0f, 31.0f); }
RectF RcStartBtn()    { return RectF(694.0f, (float)kBetBarY + 25, 134.0f, 31.0f); }

bool PtInRc(const RectF& r, float x, float y) {
    return x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;
}

void DrawDnfBtn(Graphics& g, const RectF& r, const std::wstring& txt, const Font& f, bool gold, bool activeToggle, bool disabled, bool hovered) {
    Color ct, cb, br, tc;
    if (gold) {
        ct = hovered && !disabled ? Color(255, 168, 118, 30) : Color(255, 139, 96, 24);
        cb = Color(255, 72, 45, 9);
        br = hovered && !disabled ? Color(255, 246, 201, 96) : Color(255, 200, 148, 52);
        tc = Color(255, 255, 243, 199);
    } else if (activeToggle) {
        ct = Color(255, 78, 58, 22);
        cb = Color(255, 48, 35, 12);
        br = Color(255, 226, 170, 59);
        tc = Color(255, 255, 220, 128);
    } else {
        ct = hovered && !disabled ? Color(255, 50, 78, 112) : Color(255, 39, 62, 90);
        cb = Color(255, 19, 32, 50);
        br = hovered && !disabled ? Color(255, 110, 158, 210) : Color(255, 68, 100, 136);
        tc = Color(255, 226, 238, 252);
    }
    if (disabled) {
        ct = Color(140, ct.GetR(), ct.GetG(), ct.GetB());
        cb = Color(140, cb.GetR(), cb.GetG(), cb.GetB());
        tc = Color(130, tc.GetR(), tc.GetG(), tc.GetB());
    }
    FillGradRoundRect(g, r.X, r.Y, r.Width, r.Height, 3.0f, ct, cb, br, 1.0f);
    DrawTextAligned(g, txt, f, r, tc);
}

// === 绘制整张 840x560 水果机面板画布 ===
void RepaintPanelCanvas() {
    if (!g_ui.panelBmp) g_ui.panelBmp = new Bitmap(kPanelW, kPanelH, PixelFormat32bppARGB);
    if (!g_ui.cachedBoardBmp) BuildStaticBoardCache();

    // 快照共享数据（尽量缩短持锁时间）
    long long ceraBal, ptsBal;
    int cpp, todayUsed, dailyLimit, totalBet = 0;
    int bets[8], lastBets[8], step;
    bool enabled, hasLastRes;
    std::wstring chName, statusText;
    int statusKind;
    std::string rankPeriod, rankMode;
    std::vector<FruitLeaderEntry> lb;
    std::vector<FruitLocalHistEntry> hist;
    std::wstring jpText;
    FruitSpinResponse lastRes;
    {
        std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
        ceraBal = g_ui.shared.ceraBalance;
        ptsBal = g_ui.shared.pointsBalance;
        cpp = g_ui.shared.ceraPerPoint;
        todayUsed = g_ui.shared.todayUsed;
        dailyLimit = g_ui.shared.dailyLimit;
        memcpy(bets, g_ui.shared.bets, sizeof(bets));
        memcpy(lastBets, g_ui.shared.lastBets, sizeof(lastBets));
        for (int i = 0; i < 8; ++i) totalBet += bets[i];
        step = g_ui.shared.betStep;
        enabled = g_ui.shared.featureEnabled;
        chName = g_ui.shared.characterName;
        statusText = g_ui.shared.statusText;
        statusKind = g_ui.shared.statusKind;
        rankPeriod = g_ui.shared.rankPeriod;
        rankMode = g_ui.shared.rankMode;
        lb = g_ui.shared.leaderboard;
        hist = g_ui.shared.localHistory;
        hasLastRes = g_ui.shared.hasLastResult;
        if (hasLastRes) lastRes = g_ui.shared.lastResult;
        if (!g_ui.shared.jackpots.empty()) {
            jpText = g_ui.shared.jackpots[g_ui.shared.jackpotCursor % g_ui.shared.jackpots.size()];
        }
    }

    Graphics g(g_ui.panelBmp);
    g.SetSmoothingMode(SmoothingModeAntiAlias);
    g.SetTextRenderingHint(TextRenderingHintClearTypeGridFit);

    // 1. DNF 经典深蓝金属外框
    FillGradRoundRect(g, 0, 0, (float)(kPanelW - 1), (float)(kPanelH - 1), 4.0f,
                      Color(252, 22, 35, 52), Color(252, 13, 21, 32), Color(255, 76, 110, 150), 2.0f);

    // 2. 标题栏
    FillGradRoundRect(g, 2, 2, (float)(kPanelW - 5), 30.0f, 3.0f,
                      Color(255, 39, 68, 106), Color(255, 17, 31, 51), Color(255, 72, 107, 148), 1.0f);
    Font fTitle(L"Microsoft YaHei UI", 14.0f, FontStyleBold, UnitPixel);
    Font f12(L"Microsoft YaHei UI", 12.0f, FontStyleRegular, UnitPixel);
    Font f12b(L"Microsoft YaHei UI", 12.0f, FontStyleBold, UnitPixel);
    Font f11(L"Microsoft YaHei UI", 11.0f, FontStyleRegular, UnitPixel);
    Font f11b(L"Microsoft YaHei UI", 11.0f, FontStyleBold, UnitPixel);
    Font f13b(L"Microsoft YaHei UI", 13.0f, FontStyleBold, UnitPixel);
    Font f9b(L"Microsoft YaHei UI", 9.0f, FontStyleBold, UnitPixel);

    DrawTextAligned(g, L"幸 运 水 果 机", fTitle, RectF(0, 2, (float)kPanelW, 30), Color(255, 236, 245, 255));
    float mx = (float)g_ui.hoverLogicalX, my = (float)g_ui.hoverLogicalY;
    DrawDnfBtn(g, RcTopClose(), L"✕", f12b, false, false, false, PtInRc(RcTopClose(), mx, my));

    // 3. 顶部状态栏
    FillGradRoundRect(g, 12, 39, 246, 24, 3, Color(255, 9, 17, 26), Color(255, 9, 17, 26), Color(255, 45, 68, 95), 1.0f);
    SolidBrush goldB(Color(255, 245, 196, 81));
    PointF d1[4] = {{21, 47}, {25, 51}, {21, 55}, {17, 51}};
    g.FillPolygon(&goldB, d1, 4);
    DrawTextAligned(g, L"余额", f12, RectF(28, 39, 34, 24), Color(255, 184, 203, 224), StringAlignmentNear);
    DrawTextAligned(g, FmtComma(ptsBal), f13b, RectF(62, 39, 76, 24), Color(255, 255, 226, 138), StringAlignmentNear);
    std::wstring subBal = FmtComma(ceraBal) + L"点券 · 1:" + std::to_wstring(cpp);
    DrawTextAligned(g, subBal, f11, RectF(132, 39, 122, 24), Color(255, 112, 140, 172), StringAlignmentFar);

    FillGradRoundRect(g, 264, 39, 126, 24, 3, Color(255, 9, 17, 26), Color(255, 9, 17, 26), Color(255, 45, 68, 95), 1.0f);
    PointF d2[4] = {{273, 47}, {277, 51}, {273, 55}, {269, 51}};
    g.FillPolygon(&goldB, d2, 4);
    std::wstring limTxt = dailyLimit > 0 ? (L"今日 " + std::to_wstring(todayUsed) + L"/" + std::to_wstring(dailyLimit)) : L"不限次数";
    DrawTextAligned(g, limTxt, f12, RectF(282, 39, 102, 24), Color(255, 206, 222, 240), StringAlignmentNear);

    DrawDnfBtn(g, RcCharBtn(), chName.empty() ? L"角色: 同步中" : (L"角色: " + chName), f11, false, false, false, PtInRc(RcCharBtn(), mx, my));
    DrawDnfBtn(g, RcRefreshBtn(), L"↻", f12b, false, false, false, PtInRc(RcRefreshBtn(), mx, my));
    DrawDnfBtn(g, RcMuteBtn(), g_ui.sfx.muted ? L"静" : L"音", f11b, false, !g_ui.sfx.muted, false, PtInRc(RcMuteBtn(), mx, my));
    DrawDnfBtn(g, RcCloseBtn(), L"关闭", f12b, false, false, false, PtInRc(RcCloseBtn(), mx, my));

    // 4. 左侧 24 格盘面（直接高速贴静态缓存图 + 动态高亮）
    g.DrawImage(g_ui.cachedBoardBmp, kBoardX, kBoardY);

    auto drawTileGlow = [&](int idx, Color borderC, float bw, Color fillOverlay) {
        if (idx < 0 || idx >= 24) return;
        RectF r = GetTileLocalRect(idx);
        r.X += kBoardX; r.Y += kBoardY;
        SolidBrush ov(fillOverlay);
        g.FillRectangle(&ov, r);
        Pen glowOuter(Color(140, borderC.GetR(), borderC.GetG(), borderC.GetB()), bw + 2.5f);
        g.DrawRectangle(&glowOuter, r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2);
        Pen glowInner(borderC, bw);
        g.DrawRectangle(&glowInner, r.X, r.Y, r.Width, r.Height);
    };

    if (g_ui.animating) {
        drawTileGlow((g_ui.cursorIdx + 22) % 24, Color(140, 255, 200, 60), 1.5f, Color(35, 255, 220, 100));
        drawTileGlow((g_ui.cursorIdx + 23) % 24, Color(210, 255, 215, 90), 2.0f, Color(65, 255, 230, 120));
        drawTileGlow(g_ui.cursorIdx, Color(255, 255, 250, 195), 2.8f, Color(110, 255, 245, 165));
    } else if (!g_ui.hitTileIndices.empty()) {
        DWORD pulse = (GetTickCount() / 320) % 2;
        Color bc = pulse ? Color(255, 255, 246, 170) : Color(255, 250, 196, 56);
        Color ov = pulse ? Color(95, 255, 240, 140) : Color(45, 255, 210, 80);
        for (int idx : g_ui.hitTileIndices) drawTileGlow(idx, bc, 2.6f, ov);
    }

    // 5. 盘面中心「幸运追奖」圆形三灯转盘
    float ringCx = kBoardX + kBoardW * 0.5f;
    float ringCy = kBoardY + 154.0f;
    float ringR = 80.0f;
    bool celebrating = g_ui.chaseAnimating || (hasLastRes && !lastRes.bonusType.empty() && !g_ui.animating);
    SolidBrush ringBg(Color(255, 12, 28, 35));
    g.FillEllipse(&ringBg, ringCx - ringR, ringCy - ringR, ringR * 2, ringR * 2);
    Pen ringOuter(celebrating ? Color(255, 255, 220, 96) : Color(255, 158, 132, 81), celebrating ? 2.6f : 2.0f);
    g.DrawEllipse(&ringOuter, ringCx - ringR, ringCy - ringR, ringR * 2, ringR * 2);
    Pen ringHalo(celebrating ? Color(120, 255, 210, 72) : Color(80, 158, 132, 81), 1.2f);
    g.DrawEllipse(&ringHalo, ringCx - ringR - 5, ringCy - ringR - 5, (ringR + 5) * 2, (ringR + 5) * 2);

    const char* fallbackChase[3] = {"apple", "watermelon", "bell"};
    for (int i = 0; i < 3; ++i) {
        float sx = ringCx - 50.0f + i * 50.0f;
        float sy = ringCy;
        bool lit = i < (int)g_ui.chaseSlots.size();
        SolidBrush sb(Color(230, 6, 14, 21));
        g.FillEllipse(&sb, sx - 22.0f, sy - 22.0f, 44.0f, 44.0f);
        Pen sp(lit ? Color(255, 248, 205, 87) : Color(255, 53, 80, 100), lit ? 2.0f : 1.3f);
        g.DrawEllipse(&sp, sx - 22.0f, sy - 22.0f, 44.0f, 44.0f);
        if (lit && g_ui.chaseSlots[i] >= 0 && g_ui.chaseSlots[i] < 24) {
            const auto& t = kFruitBoard[g_ui.chaseSlots[i]];
            DrawFruitSymbol(g, t.symbol, t.multiplier >= 100, sx - 16, sy - 16, 32);
        } else {
            DrawFruitSymbol(g, fallbackChase[i], false, sx - 16, sy - 16, 32);
        }
    }

    std::wstring centerTitle = L"幸运追奖";
    if (!g_ui.animating && hasLastRes) {
        if (!lastRes.bonusLabel.empty()) centerTitle = L"★ " + lastRes.bonusLabel + L" ★";
        else if (!lastRes.landingName.empty()) centerTitle = lastRes.landingName;
    }
    DrawTextAligned(g, centerTitle, f13b, RectF(kBoardX + 64, kBoardY + 252, 286, 22), Color(255, 245, 216, 140));
    Color msgC = statusKind == 1 ? Color(255, 255, 225, 125) : statusKind == 3 ? Color(255, 251, 113, 133) : Color(255, 157, 183, 207);
    DrawTextAligned(g, statusText, f11, RectF(kBoardX + 68, kBoardY + 278, 278, 22), msgC);

    bool hasLastBet = false;
    for (int i = 0; i < 8; ++i) if (lastBets[i] > 0) hasLastBet = true;
    DrawDnfBtn(g, RcRepeatBtn(), L"沿用上局", f12b, false, false, g_ui.animating || !hasLastBet, PtInRc(RcRepeatBtn(), mx, my));
    DrawDnfBtn(g, RcSkipBtn(), L"跳过动画", f12b, false, g_ui.skipAnim, false, PtInRc(RcSkipBtn(), mx, my));

    // 6. 右侧面板：本局结算 / 排行榜 + 底部大奖播报
    FillGradRoundRect(g, (float)kSideX, (float)kSideY, (float)kSideW, (float)kSideH, 4.0f,
                      Color(255, 16, 26, 39), Color(255, 11, 19, 29), Color(255, 50, 76, 107), 1.0f);

    DrawDnfBtn(g, RcTabSettle(), L"本局结算", f12b, false, g_ui.activeTab == 0, false, PtInRc(RcTabSettle(), mx, my));
    DrawDnfBtn(g, RcTabRank(), L"排行榜", f12b, false, g_ui.activeTab == 1, false, PtInRc(RcTabRank(), mx, my));

    float bodyTop = (float)(kSideY + 40);
    if (g_ui.activeTab == 1) {
        const wchar_t* pLbl[3] = {L"当日", L"本周", L"累计"};
        const char* pKey[3] = {"today", "week", "all"};
        for (int i = 0; i < 3; ++i)
            DrawDnfBtn(g, RcPeriod(i), pLbl[i], f11b, false, rankPeriod == pKey[i], false, PtInRc(RcPeriod(i), mx, my));
        DrawDnfBtn(g, RcMode(0), L"获分榜", f11b, false, rankMode == "win", false, PtInRc(RcMode(0), mx, my));
        DrawDnfBtn(g, RcMode(1), L"输分榜", f11b, false, rankMode == "loss", false, PtInRc(RcMode(1), mx, my));
        bodyTop = (float)(kSideY + 97);
    }

    float bodyH = (float)(kSideY + kSideH - 36) - bodyTop;
    FillGradRoundRect(g, (float)(kSideX + 8), bodyTop, (float)(kSideW - 16), bodyH, 3.0f,
                      Color(255, 8, 15, 24), Color(255, 8, 15, 24), Color(255, 36, 56, 78), 1.0f);

    if (g_ui.activeTab == 1) {
        // 排行榜表头与前 10 行
        float ty = bodyTop + 4;
        DrawTextAligned(g, L"角色", f11b, RectF(kSideX + 16, ty, 160, 20), Color(255, 126, 151, 180), StringAlignmentNear);
        DrawTextAligned(g, L"返分", f11b, RectF(kSideX + 185, ty, 85, 20), Color(255, 126, 151, 180), StringAlignmentFar);
        DrawTextAligned(g, L"净输赢", f11b, RectF(kSideX + 278, ty, 94, 20), Color(255, 126, 151, 180), StringAlignmentFar);
        Pen sep(Color(255, 30, 49, 71), 1.0f);
        g.DrawLine(&sep, (float)(kSideX + 14), ty + 22, (float)(kSideX + kSideW - 14), ty + 22);

        if (lb.empty()) {
            DrawTextAligned(g, L"当前周期暂无上榜记录，快来冲击榜首！", f12, RectF(kSideX + 14, ty + 60, kSideW - 28, 30), Color(255, 100, 123, 150));
        } else {
            int maxRows = std::min((int)lb.size(), 10);
            for (int i = 0; i < maxRows; ++i) {
                float ry = ty + 26 + i * 24.0f;
                if (i % 2 == 1) {
                    SolidBrush zebra(Color(14, 255, 255, 255));
                    g.FillRectangle(&zebra, (float)(kSideX + 10), ry, (float)(kSideW - 20), 23.0f);
                }
                const auto& r = lb[i];
                Color rkC = r.rank == 1 ? Color(255, 255, 215, 94) : r.rank == 2 ? Color(255, 212, 224, 238) : r.rank == 3 ? Color(255, 226, 157, 99) : Color(255, 138, 163, 190);
                DrawTextAligned(g, std::to_wstring(r.rank), f12b, RectF(kSideX + 14, ry, 22, 22), rkC);
                DrawTextAligned(g, r.characterName, f12, RectF(kSideX + 38, ry, 145, 22), Color(255, 218, 230, 245), StringAlignmentNear);
                DrawTextAligned(g, FmtComma(r.totalWin), f12, RectF(kSideX + 185, ry, 85, 22), Color(255, 218, 230, 245), StringAlignmentFar);
                std::wstring ns = (r.netWin >= 0 ? L"+" : L"") + FmtComma(r.netWin);
                Color nc = r.netWin >= 0 ? Color(255, 52, 211, 153) : Color(255, 251, 113, 133);
                DrawTextAligned(g, ns, f12b, RectF(kSideX + 278, ry, 94, 22), nc, StringAlignmentFar);
            }
        }
    } else {
        // 本局结算页
        if (!hasLastRes) {
            DrawTextAligned(g, L"尚未进行本局游戏，下注并点击「开始」查看结算", f12, RectF(kSideX + 16, bodyTop + 90, kSideW - 32, 30), Color(255, 100, 123, 150));
        } else {
            float sx = (float)(kSideX + 16), sy = bodyTop + 10, sw = (float)(kSideW - 32);
            FillGradRoundRect(g, sx, sy, sw, 82, 4, Color(255, 19, 34, 52), Color(255, 12, 23, 36), Color(255, 43, 68, 96), 1.0f);
            std::wstring ht = !lastRes.bonusLabel.empty() ? (L"GOOD LUCK · " + lastRes.bonusLabel) : lastRes.landingName;
            DrawTextAligned(g, ht, fTitle, RectF(sx + 10, sy + 6, sw - 70, 24), Color(255, 255, 226, 138), StringAlignmentNear);
            DrawTextAligned(g, L"#" + std::to_wstring(lastRes.spinId), f11, RectF(sx + sw - 68, sy + 8, 58, 20), Color(255, 143, 166, 194), StringAlignmentFar);

            FillGradRoundRect(g, sx + 8, sy + 34, sw - 16, 40, 3, Color(190, 5, 11, 18), Color(190, 5, 11, 18), Color(80, 45, 70, 96), 1.0f);
            float colW = (sw - 16) / 3.0f;
            DrawTextAligned(g, L"本局押注", f11, RectF(sx + 8, sy + 36, colW, 16), Color(255, 126, 151, 180));
            DrawTextAligned(g, std::to_wstring(lastRes.totalBet) + L" 分", f12b, RectF(sx + 8, sy + 53, colW, 18), Color(255, 230, 238, 248));
            DrawTextAligned(g, L"本局返分", f11, RectF(sx + 8 + colW, sy + 36, colW, 16), Color(255, 126, 151, 180));
            DrawTextAligned(g, std::to_wstring(lastRes.totalWin) + L" 分", f12b, RectF(sx + 8 + colW, sy + 53, colW, 18), Color(255, 255, 226, 138));
            DrawTextAligned(g, L"净输赢", f11, RectF(sx + 8 + colW * 2, sy + 36, colW, 16), Color(255, 126, 151, 180));
            std::wstring nTxt = (lastRes.netWin >= 0 ? L"+" : L"") + std::to_wstring(lastRes.netWin) + L" 分";
            DrawTextAligned(g, nTxt, f12b, RectF(sx + 8 + colW * 2, sy + 53, colW, 18),
                            lastRes.netWin >= 0 ? Color(255, 52, 211, 153) : Color(255, 251, 113, 133));

            float hy = sy + 90;
            int maxHits = std::min((int)lastRes.hits.size(), 4);
            for (int i = 0; i < maxHits; ++i) {
                const auto& h = lastRes.hits[i];
                bool won = h.winPoints > 0;
                FillGradRoundRect(g, sx, hy, sw, 25, 3,
                                  won ? Color(120, 90, 65, 16) : Color(120, 24, 42, 62),
                                  won ? Color(120, 65, 45, 12) : Color(120, 18, 32, 48),
                                  won ? Color(200, 245, 196, 81) : Color(160, 36, 58, 83), 1.0f);
                DrawTextAligned(g, h.tileName + L"  ×" + std::to_wstring(h.multiplier), f12b, RectF(sx + 8, hy, 180, 25),
                                won ? Color(255, 255, 224, 128) : Color(255, 210, 224, 240), StringAlignmentNear);
                DrawTextAligned(g, L"押 " + std::to_wstring(h.bet) + L" → +" + std::to_wstring(h.winPoints), f12b, RectF(sx + 188, hy, sw - 196, 25),
                                won ? Color(255, 255, 224, 120) : Color(255, 123, 146, 172), StringAlignmentFar);
                hy += 29;
            }
            if (!hist.empty() && hy + 26 < bodyTop + bodyH) {
                DrawTextAligned(g, L"本会话最近记录", f11b, RectF(sx, hy + 2, sw, 18), Color(255, 126, 151, 180), StringAlignmentNear);
                hy += 22;
                for (size_t i = 0; i < hist.size() && hy + 21 < bodyTop + bodyH; ++i) {
                    DrawTextAligned(g, hist[i].label, f11, RectF(sx + 4, hy, 220, 20), Color(255, 196, 212, 232), StringAlignmentNear);
                    std::wstring hn = (hist[i].netWin >= 0 ? L"+" : L"") + std::to_wstring(hist[i].netWin) + L" 分";
                    DrawTextAligned(g, hn, f11b, RectF(sx + 230, hy, sw - 234, 20),
                                    hist[i].netWin >= 0 ? Color(255, 52, 211, 153) : Color(255, 251, 113, 133), StringAlignmentFar);
                    hy += 21;
                }
            }
        }
    }

    // 底部大奖播报条
    float jpy = (float)(kSideY + kSideH - 30);
    FillGradRoundRect(g, (float)(kSideX + 8), jpy, (float)(kSideW - 16), 24, 3, Color(255, 10, 18, 27), Color(255, 10, 18, 27), Color(255, 53, 78, 107), 1.0f);
    FillGradRoundRect(g, (float)(kSideX + 12), jpy + 3, 38, 18, 2, Color(255, 166, 108, 20), Color(255, 109, 68, 9), Color(255, 224, 167, 66), 1.0f);
    DrawTextAligned(g, L"大奖", f11b, RectF(kSideX + 12, jpy + 3, 38, 18), Color(255, 255, 241, 194));
    DrawTextAligned(g, jpText.empty() ? L"暂无大奖播报" : jpText, f11, RectF(kSideX + 56, jpy, kSideW - 68, 24), Color(255, 216, 194, 142), StringAlignmentNear);

    // 7. 底部 8 图标押注栏 + 筹码档位 + 清空 + 开始
    Pen betSep(Color(255, 43, 67, 94), 1.0f);
    g.DrawLine(&betSep, 2.0f, (float)(kBetBarY - 3), (float)(kPanelW - 3), (float)(kBetBarY - 3));

    for (int i = 0; i < 8; ++i) {
        RectF r = RcBetBtn(i);
        bool hasB = bets[i] > 0;
        bool hov = PtInRc(r, mx, my);
        FillGradRoundRect(g, r.X, r.Y, r.Width, r.Height, 4.0f,
                          hasB ? Color(255, 54, 44, 22) : (hov ? Color(255, 36, 58, 84) : Color(255, 28, 47, 69)),
                          hasB ? Color(255, 28, 23, 11) : Color(255, 16, 28, 43),
                          hasB ? Color(255, 240, 190, 79) : (hov ? Color(255, 116, 169, 224) : Color(255, 56, 85, 119)),
                          hasB ? 1.6f : 1.1f);
        DrawFruitSymbol(g, kBetSymKeys[i], i == 0, r.X + 20, r.Y + 4, 30);

        // 右上角倍率徽章（30px 宽完整容纳 ×120）
        SolidBrush tagBg(Color(195, 8, 15, 24));
        g.FillRectangle(&tagBg, r.X + r.Width - 31.0f, r.Y + 2.0f, 30.0f, 12.0f);
        DrawTextAligned(g, L"×" + std::to_wstring(kBetSymBigMult[i]), f9b, RectF(r.X + r.Width - 31.0f, r.Y + 1.0f, 30.0f, 13.0f), Color(255, 184, 211, 242));

        // 底部数字槽
        FillGradRoundRect(g, r.X + 4, r.Y + r.Height - 19, r.Width - 8, 16, 2.0f,
                          Color(255, 8, 15, 24), Color(255, 8, 15, 24),
                          hasB ? Color(255, 168, 126, 40) : Color(255, 41, 64, 91), 1.0f);
        DrawTextAligned(g, std::to_wstring(bets[i]), f12b, RectF(r.X + 4, r.Y + r.Height - 19, r.Width - 8, 16),
                        hasB ? Color(255, 255, 224, 120) : Color(255, 156, 180, 207));
    }

    for (int i = 0; i < 4; ++i) {
        RectF r = RcStepBtn(i);
        DrawDnfBtn(g, r, L"+" + std::to_wstring(kBetSteps[i]), f9b, false, step == kBetSteps[i], false, PtInRc(r, mx, my));
    }
    DrawTextAligned(g, L"已押 " + std::to_wstring(totalBet), f12b, RectF(748, (float)kBetBarY + 2, 80, 19), Color(255, 255, 224, 120), StringAlignmentFar);
    DrawDnfBtn(g, RcClearBtn(), L"清空", f13b, false, false, g_ui.animating || totalBet <= 0, PtInRc(RcClearBtn(), mx, my));
    DrawDnfBtn(g, RcStartBtn(), g_ui.animating ? L"开奖中…" : L"开始", f13b, true, false, g_ui.animating || totalBet <= 0 || !enabled, PtInRc(RcStartBtn(), mx, my));

    // 8. 浮动提示 Toast
    if (!g_ui.toastMsg.empty() && GetTickCount() < g_ui.toastUntilTick) {
        RectF tr(kPanelW * 0.5f - 170.0f, 76.0f, 340.0f, 28.0f);
        FillGradRoundRect(g, tr.X, tr.Y, tr.Width, tr.Height, 4.0f,
                          Color(242, 12, 22, 35), Color(242, 8, 15, 25),
                          g_ui.toastErr ? Color(255, 244, 63, 94) : Color(255, 217, 160, 59), 1.4f);
        DrawTextAligned(g, g_ui.toastMsg, f12b, tr, g_ui.toastErr ? Color(255, 254, 205, 211) : Color(255, 255, 232, 166));
    }
}

bool UploadBitmapToTexture(IDirect3DDevice9* dev, Bitmap* bmp, IDirect3DTexture9*& tex) {
    if (!dev || !bmp) return false;
    UINT w = bmp->GetWidth(), h = bmp->GetHeight();
    if (!tex) {
        if (FAILED(dev->CreateTexture(w, h, 1, D3DUSAGE_DYNAMIC, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &tex, nullptr)))
            return false;
    }
    BitmapData bd{};
    Rect lockRc(0, 0, (INT)w, (INT)h);
    if (bmp->LockBits(&lockRc, ImageLockModeRead, PixelFormat32bppARGB, &bd) != Ok) return false;

    D3DLOCKED_RECT lr{};
    bool ok = false;
    if (SUCCEEDED(tex->LockRect(0, &lr, nullptr, D3DLOCK_DISCARD))) {
        const BYTE* src = static_cast<const BYTE*>(bd.Scan0);
        BYTE* dst = static_cast<BYTE*>(lr.pBits);
        UINT rowBytes = w * 4;
        for (UINT y = 0; y < h; ++y) {
            memcpy(dst + y * lr.Pitch, src + y * bd.Stride, rowBytes);
        }
        tex->UnlockRect(0);
        ok = true;
    }
    bmp->UnlockBits(&bd);
    return ok;
}

void DrawQuad(IDirect3DDevice9* dev, IDirect3DTexture9* tex, float x, float y, float w, float h, DWORD tint = 0xFFFFFFFF) {
    if (!dev || !tex) return;
    // D3D9 像素中心 -0.5 偏移确保文字/线条绝对清晰无模糊
    float x0 = x - 0.5f, y0 = y - 0.5f;
    float x1 = x + w - 0.5f, y1 = y + h - 0.5f;
    ScreenVertex verts[4] = {
        {x0, y0, 0.0f, 1.0f, tint, 0.0f, 0.0f},
        {x1, y0, 0.0f, 1.0f, tint, 1.0f, 0.0f},
        {x0, y1, 0.0f, 1.0f, tint, 0.0f, 1.0f},
        {x1, y1, 0.0f, 1.0f, tint, 1.0f, 1.0f}
    };
    dev->SetTexture(0, tex);
    dev->SetFVF(kVertexFvf);
    dev->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP, 2, verts, sizeof(ScreenVertex));
}

void FinishSpinAndSettle() {
    const auto& r = g_ui.activeAnimResult;
    g_ui.hitTileIndices.clear();
    g_ui.hitTileIndices.push_back(r.landingIndex);
    for (const auto& h : r.hits) {
        if (std::find(g_ui.hitTileIndices.begin(), g_ui.hitTileIndices.end(), h.tileIndex) == g_ui.hitTileIndices.end())
            g_ui.hitTileIndices.push_back(h.tileIndex);
    }
    g_ui.chaseSlots = r.chaseWheelIndices;

    std::string period, mode;
    {
        std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
        g_ui.shared.ceraBalance = r.newCeraBalance;
        g_ui.shared.pointsBalance = r.newPointsBalance;
        g_ui.shared.todayUsed = r.todayUsed;
        g_ui.shared.hasLastResult = true;
        g_ui.shared.lastResult = r;

        FruitLocalHistEntry he;
        he.label = !r.bonusLabel.empty() ? (L"追奖·" + r.bonusLabel) : r.landingName;
        he.netWin = r.netWin;
        g_ui.shared.localHistory.insert(g_ui.shared.localHistory.begin(), he);
        if (g_ui.shared.localHistory.size() > 16) g_ui.shared.localHistory.pop_back();

        if (r.isJackpot && !r.jackpotText.empty()) {
            g_ui.shared.jackpots.insert(g_ui.shared.jackpots.begin(), r.jackpotText);
            g_ui.shared.jackpotCursor = 0;
            g_ui.shared.statusText = L"🎉 大奖！返分 +" + std::to_wstring(r.totalWin) + L"（净赚 " + (r.netWin >= 0 ? L"+" : L"") + std::to_wstring(r.netWin) + L" 分）";
            g_ui.shared.statusKind = 1;
        } else if (r.totalWin > 0) {
            g_ui.shared.statusText = L"恭喜命中！返分 +" + std::to_wstring(r.totalWin) + L" 分（净输赢 " + (r.netWin >= 0 ? L"+" : L"") + std::to_wstring(r.netWin) + L" 分）";
            g_ui.shared.statusKind = 1;
        } else {
            g_ui.shared.statusText = L"本局已结算（落点：" + (!r.bonusLabel.empty() ? r.bonusLabel : r.landingName) + L"，未中奖）";
            g_ui.shared.statusKind = 2;
        }
        period = g_ui.shared.rankPeriod;
        mode = g_ui.shared.rankMode;
    }

    if (r.isJackpot) g_ui.sfx.Play(g_ui.sfx.jackpot);
    else if (r.totalWin > 0) g_ui.sfx.Play(g_ui.sfx.win);
    else g_ui.sfx.Play(g_ui.sfx.lose);

    FruitNetRequestLeaderboard(period, mode);
    g_ui.dirty.store(true);
}

void UpdateAnimations() {
    DWORD now = GetTickCount();

    // 1. 接收异步开奖响应
    bool gotSpin = false;
    FruitSpinResponse resp;
    {
        std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
        if (g_ui.shared.spinResultReady) {
            g_ui.shared.spinResultReady = false;
            resp = std::move(g_ui.shared.pendingSpin);
            gotSpin = true;
        }
    }
    if (gotSpin) {
        if (!resp.ok) {
            g_ui.animating = false;
            g_ui.chaseAnimating = false;
            {
                std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
                g_ui.shared.statusText = resp.error.empty() ? L"开奖失败" : resp.error;
                g_ui.shared.statusKind = 3;
            }
            ShowToast(resp.error.empty() ? L"开奖失败" : resp.error, true);
        } else {
            g_ui.activeAnimResult = std::move(resp);
            if (g_ui.skipAnim) {
                g_ui.cursorIdx = g_ui.activeAnimResult.landingIndex;
                g_ui.animating = false;
                g_ui.chaseAnimating = false;
                FinishSpinAndSettle();
            } else {
                int dist = (g_ui.activeAnimResult.landingIndex - g_ui.cursorIdx + 24) % 24;
                g_ui.animTotalSteps = 3 * 24 + dist;
                g_ui.animStepsDone = 0;
                g_ui.lastStepTick = now;
                g_ui.animating = true;
                g_ui.chaseAnimating = false;
                g_ui.hitTileIndices.clear();
                g_ui.chaseSlots.clear();
            }
        }
        g_ui.dirty.store(true);
    }

    // 2. 步进跑马灯动画
    if (g_ui.animating && !g_ui.chaseAnimating && g_ui.animTotalSteps > 0) {
        int remain = g_ui.animTotalSteps - g_ui.animStepsDone;
        DWORD delay = 42;
        if (g_ui.animStepsDone <= 6) delay = (DWORD)(100 - g_ui.animStepsDone * 9);
        else if (remain < 14) delay = (DWORD)(52 + pow((double)(14 - remain), 1.75) * 3.0);

        if (now - g_ui.lastStepTick >= delay) {
            g_ui.lastStepTick = now;
            g_ui.cursorIdx = (g_ui.cursorIdx + 1) % 24;
            g_ui.animStepsDone++;
            g_ui.sfx.Play(g_ui.sfx.tick);
            g_ui.dirty.store(true);

            if (g_ui.animStepsDone >= g_ui.animTotalSteps) {
                if (!g_ui.activeAnimResult.chaseWheelIndices.empty()) {
                    g_ui.chaseAnimating = true;
                    g_ui.chaseFrame = 0;
                    g_ui.lastChaseTick = now;
                } else {
                    g_ui.animating = false;
                    FinishSpinAndSettle();
                }
            }
        }
    } else if (g_ui.chaseAnimating) {
        if (now - g_ui.lastChaseTick >= 75) {
            g_ui.lastChaseTick = now;
            static const int kPool[9] = {0, 1, 4, 6, 7, 13, 15, 19, 2};
            g_ui.chaseSlots = { kPool[g_ui.chaseFrame % 9], kPool[(g_ui.chaseFrame + 3) % 9], kPool[(g_ui.chaseFrame + 6) % 9] };
            g_ui.sfx.Play(g_ui.sfx.tick);
            g_ui.chaseFrame++;
            g_ui.dirty.store(true);
            if (g_ui.chaseFrame >= 10) {
                g_ui.chaseAnimating = false;
                g_ui.animating = false;
                FinishSpinAndSettle();
            }
        }
    }

    // 3. 中奖格子闪烁与大奖跑马灯轮播
    if (!g_ui.hitTileIndices.empty() && now - g_ui.lastPulseTick >= 330) {
        g_ui.lastPulseTick = now;
        g_ui.dirty.store(true);
    }
    if (now - g_ui.lastJpRotateTick >= 4500) {
        g_ui.lastJpRotateTick = now;
        std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
        if (g_ui.shared.jackpots.size() > 1) {
            g_ui.shared.jackpotCursor = (g_ui.shared.jackpotCursor + 1) % (int)g_ui.shared.jackpots.size();
            g_ui.dirty.store(true);
        }
    }
    if (!g_ui.toastMsg.empty() && now >= g_ui.toastUntilTick) {
        g_ui.toastMsg.clear();
        g_ui.dirty.store(true);
    }
}

void ComputeLayout(int bbW, int bbH) {
    g_ui.lastBackbufW = bbW;
    g_ui.lastBackbufH = bbH;
    float s = (float)bbH / 576.0f;

    // 精确对齐图二：疲劳值条正上方，现有 6 个活动图标（E 皇冠 周 ✓ NEW 月）的紧右侧
    int isz = std::clamp((int)roundf(18.5f * s), 16, 28);
    int ix = (int)roundf(bbW * 0.5f - 2.0f * s) + g_ui.iconUserDx;
    int iy = (int)roundf(bbH - 65.5f * s) + g_ui.iconUserDy;
    ix = std::clamp(ix, 4, std::max(4, bbW - isz - 4));
    iy = std::clamp(iy, 4, std::max(4, bbH - isz - 4));
    g_ui.iconRect = { ix, iy, ix + isz, iy + isz };

    // 水果机主面板自适应缩放并居中（在 1024x576 等窗口保留顶部通道栏与底部技能/疲劳栏可见）
    float sx = (bbW - 36.0f) / (float)kPanelW;
    float sy = (bbH - 96.0f) / (float)kPanelH;
    g_ui.panelScale = std::min(1.0f, std::min(sx, sy));
    if (g_ui.panelScale < 0.62f) g_ui.panelScale = 0.62f;

    float pw = kPanelW * g_ui.panelScale;
    float ph = kPanelH * g_ui.panelScale;
    if (!g_ui.panelUserMoved) {
        g_ui.panelScreenX = (bbW - pw) * 0.5f;
        g_ui.panelScreenY = std::max(14.0f, (bbH - ph - 36.0f) * 0.5f);
    } else {
        g_ui.panelScreenX = std::clamp(g_ui.panelScreenX, 4.0f, std::max(4.0f, bbW - pw - 4.0f));
        g_ui.panelScreenY = std::clamp(g_ui.panelScreenY, 4.0f, std::max(4.0f, bbH - ph - 4.0f));
    }
}

void AdjustBet(int symIdx, int delta) {
    if (g_ui.animating || symIdx < 0 || symIdx >= 8) return;
    std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
    int cur = g_ui.shared.bets[symIdx];
    int tot = 0;
    for (int i = 0; i < 8; ++i) tot += g_ui.shared.bets[i];
    int next = std::max(0, cur + delta);
    if (next > g_ui.shared.maxBetPerSymbol) {
        next = g_ui.shared.maxBetPerSymbol;
        ShowToast(L"单图标押注上限 " + std::to_wstring(g_ui.shared.maxBetPerSymbol) + L" 分", true);
    }
    int maxAllowed = g_ui.shared.maxTotalBet - (tot - cur);
    if (next > maxAllowed) {
        next = std::max(0, maxAllowed);
        ShowToast(L"单局总押注上限 " + std::to_wstring(g_ui.shared.maxTotalBet) + L" 分", true);
    }
    if (next != cur) {
        g_ui.shared.bets[symIdx] = next;
        g_ui.sfx.Play(g_ui.sfx.coin);
        g_ui.dirty.store(true);
    }
}

void TriggerSpin() {
    if (g_ui.animating) return;
    int bets[8];
    int tot = 0;
    std::wstring chName;
    {
        std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
        if (g_ui.shared.spinInFlight) return;
        if (!g_ui.shared.hasAuth) { ShowToast(L"请使用新版 DNF95Launcher 登录启动游戏", true); return; }
        if (!g_ui.shared.featureEnabled) { ShowToast(L"幸运水果机暂未开放", true); return; }
        for (int i = 0; i < 8; ++i) { bets[i] = g_ui.shared.bets[i]; tot += bets[i]; }
        if (tot <= 0) { ShowToast(L"请先点击下方水果图标押注", true); return; }
        if (tot > g_ui.shared.pointsBalance) {
            ShowToast(L"点券余额不足（需要 " + std::to_wstring(tot) + L" 分，当前 " + std::to_wstring(g_ui.shared.pointsBalance) + L" 分）", true);
            return;
        }
        memcpy(g_ui.shared.lastBets, bets, sizeof(bets));
        chName = g_ui.shared.characterName;
        g_ui.shared.spinInFlight = true;
        g_ui.shared.statusText = L"转盘飞转中，好运降临…";
        g_ui.shared.statusKind = 0;
    }
    g_ui.animating = true;
    g_ui.animTotalSteps = 0; // 等待服务端返回真实落点
    g_ui.hitTileIndices.clear();
    g_ui.dirty.store(true);
    FruitNetRequestSpin(chName, bets);
}

bool ClientToBackbuffer(HWND hwnd, LPARAM lParam, float& outX, float& outY) {
    RECT cr{};
    if (!GetClientRect(hwnd, &cr) || cr.right <= 0 || cr.bottom <= 0) return false;
    int cx = (short)LOWORD(lParam);
    int cy = (short)HIWORD(lParam);
    outX = (float)cx * (float)g_ui.lastBackbufW / (float)cr.right;
    outY = (float)cy * (float)g_ui.lastBackbufH / (float)cr.bottom;
    return true;
}

} // namespace

void FruitUiInit() {
    if (!g_ui.gdiReady) {
        GdiplusStartupInput si;
        if (GdiplusStartup(&g_ui.gdiToken, &si, nullptr) == Ok) g_ui.gdiReady = true;
    }
    LoadUserPrefs();
    g_ui.sfx.Init();
    BuildHudIconBitmap();
    BuildStaticBoardCache();
    FruitNetInit(&g_ui.shared, &g_ui.dirty);
}

void FruitUiShutdown() {
    FruitNetShutdown();
    FruitUiOnLostDevice();
    delete g_ui.cachedBoardBmp; g_ui.cachedBoardBmp = nullptr;
    delete g_ui.panelBmp; g_ui.panelBmp = nullptr;
    delete g_ui.iconBmp; g_ui.iconBmp = nullptr;
    delete g_ui.tooltipBmp; g_ui.tooltipBmp = nullptr;
    if (g_ui.gdiReady) {
        GdiplusShutdown(g_ui.gdiToken);
        g_ui.gdiReady = false;
    }
}

void FruitUiOnLostDevice() {
    if (g_ui.panelTex) { g_ui.panelTex->Release(); g_ui.panelTex = nullptr; }
    if (g_ui.iconTex) { g_ui.iconTex->Release(); g_ui.iconTex = nullptr; }
    if (g_ui.tooltipTex) { g_ui.tooltipTex->Release(); g_ui.tooltipTex = nullptr; }
    g_ui.panelUploaded = false;
    g_ui.iconUploaded = false;
    g_ui.tooltipUploaded = false;
}

void FruitUiRender(IDirect3DDevice9* dev, int backbufW, int backbufH) {
    if (!g_ui.gdiReady || !dev) return;

    bool enabled = true;
    { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); enabled = g_ui.shared.featureEnabled; }
    if (!enabled) return;

    ComputeLayout(backbufW, backbufH);
    UpdateAnimations();

    // 1. 始终在图二位置绘制原生 HUD 活动栏「水果机」图标
    if (!g_ui.iconUploaded && g_ui.iconBmp) {
        g_ui.iconUploaded = UploadBitmapToTexture(dev, g_ui.iconBmp, g_ui.iconTex);
    }
    if (!g_ui.tooltipUploaded && g_ui.tooltipBmp) {
        g_ui.tooltipUploaded = UploadBitmapToTexture(dev, g_ui.tooltipBmp, g_ui.tooltipTex);
    }
    if (g_ui.iconTex) {
        float iw = (float)(g_ui.iconRect.right - g_ui.iconRect.left);
        float ih = (float)(g_ui.iconRect.bottom - g_ui.iconRect.top);
        DWORD tint = g_ui.iconHover ? 0xFFFFFFFF : 0xF2EFEFEF;
        DrawQuad(dev, g_ui.iconTex, (float)g_ui.iconRect.left, (float)g_ui.iconRect.top, iw, ih, tint);

        if (g_ui.iconHover && !g_ui.isOpen && g_ui.tooltipTex) {
            float tw = 150.0f, th = 25.0f;
            float tx = std::clamp((float)g_ui.iconRect.left + iw * 0.5f - tw * 0.5f, 4.0f, (float)backbufW - tw - 4.0f);
            float ty = std::max(4.0f, (float)g_ui.iconRect.top - th - 6.0f);
            DrawQuad(dev, g_ui.tooltipTex, tx, ty, tw, th);
        }
    }

    // 2. 开启时在游戏内部渲染完整《幸运水果机》窗口
    if (!g_ui.isOpen) return;

    if (g_ui.dirty.exchange(false) || !g_ui.panelUploaded) {
        RepaintPanelCanvas();
        g_ui.panelUploaded = UploadBitmapToTexture(dev, g_ui.panelBmp, g_ui.panelTex);
    }
    if (g_ui.panelTex) {
        DrawQuad(dev, g_ui.panelTex, g_ui.panelScreenX, g_ui.panelScreenY,
                 kPanelW * g_ui.panelScale, kPanelH * g_ui.panelScale);
    }
}

bool FruitUiHandleWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    if (!g_ui.gdiReady) return false;
    bool enabled = true;
    { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); enabled = g_ui.shared.featureEnabled; }
    if (!enabled) return false;

    if (msg == WM_KEYDOWN && g_ui.isOpen) {
        if (wParam == VK_ESCAPE) {
            g_ui.isOpen = false;
            g_ui.dirty.store(true);
            return true;
        }
        if (wParam == VK_SPACE || wParam == VK_RETURN) {
            TriggerSpin();
            return true;
        }
    }

    if (msg != WM_MOUSEMOVE && msg != WM_LBUTTONDOWN && msg != WM_LBUTTONUP &&
        msg != WM_RBUTTONDOWN && msg != WM_RBUTTONUP && msg != WM_LBUTTONDBLCLK) {
        return false;
    }

    float bx = 0, by = 0;
    if (!ClientToBackbuffer(hwnd, lParam, bx, by)) return false;

    bool overIcon = (bx >= g_ui.iconRect.left && bx <= g_ui.iconRect.right &&
                     by >= g_ui.iconRect.top && by <= g_ui.iconRect.bottom);

    // 正在拖动 HUD 图标（Ctrl+左键微调）
    if (g_ui.iconDragging) {
        if (msg == WM_MOUSEMOVE) {
            g_ui.iconUserDx = g_ui.iconDragOrigDx + (int)(bx - g_ui.iconDragStart.x);
            g_ui.iconUserDy = g_ui.iconDragOrigDy + (int)(by - g_ui.iconDragStart.y);
            return true;
        }
        if (msg == WM_LBUTTONUP) {
            g_ui.iconDragging = false;
            SaveUserPrefs();
            return true;
        }
    }

    // 正在拖动水果机标题栏
    if (g_ui.panelDragging) {
        if (msg == WM_MOUSEMOVE) {
            g_ui.panelScreenX = g_ui.panelDragOrigX + (bx - g_ui.panelDragStart.x);
            g_ui.panelScreenY = g_ui.panelDragOrigY + (by - g_ui.panelDragStart.y);
            g_ui.panelUserMoved = true;
            return true;
        }
        if (msg == WM_LBUTTONUP) {
            g_ui.panelDragging = false;
            return true;
        }
    }

    // 命中活动栏「水果机」小图标
    if (msg == WM_MOUSEMOVE) {
        if (g_ui.iconHover != overIcon) g_ui.iconHover = overIcon;
    }
    if (overIcon && !g_ui.isOpen) {
        if (msg == WM_LBUTTONDOWN) {
            if (GetKeyState(VK_CONTROL) & 0x8000) {
                g_ui.iconDragging = true;
                g_ui.iconDragStart = {(LONG)bx, (LONG)by};
                g_ui.iconDragOrigDx = g_ui.iconUserDx;
                g_ui.iconDragOrigDy = g_ui.iconUserDy;
                return true;
            }
            g_ui.isOpen = true;
            g_ui.dirty.store(true);
            FruitNetRequestRefreshState();
            {
                std::string p, m;
                { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); p = g_ui.shared.rankPeriod; m = g_ui.shared.rankMode; }
                FruitNetRequestLeaderboard(p, m);
            }
            return true;
        }
        if (msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK) return true;
        return false;
    }

    if (!g_ui.isOpen) return false;

    // 转换到水果机逻辑画布坐标 (0..840, 0..560)
    float pw = kPanelW * g_ui.panelScale;
    float ph = kPanelH * g_ui.panelScale;
    bool overPanel = (bx >= g_ui.panelScreenX && bx <= g_ui.panelScreenX + pw &&
                      by >= g_ui.panelScreenY && by <= g_ui.panelScreenY + ph);
    if (!overPanel) {
        if (overIcon && msg == WM_LBUTTONDOWN) {
            g_ui.isOpen = false;
            g_ui.dirty.store(true);
            return true;
        }
        return false;
    }

    float lx = (bx - g_ui.panelScreenX) / g_ui.panelScale;
    float ly = (by - g_ui.panelScreenY) / g_ui.panelScale;

    if (msg == WM_MOUSEMOVE) {
        int nlx = (int)lx, nly = (int)ly;
        if (abs(nlx - g_ui.hoverLogicalX) > 3 || abs(nly - g_ui.hoverLogicalY) > 3) {
            g_ui.hoverLogicalX = nlx;
            g_ui.hoverLogicalY = nly;
            g_ui.dirty.store(true);
        }
        return true; // 阻断鼠标穿透到游戏
    }

    if (msg == WM_RBUTTONDOWN) {
        for (int i = 0; i < 8; ++i) {
            if (PtInRc(RcBetBtn(i), lx, ly)) {
                int st; { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); st = g_ui.shared.betStep; }
                AdjustBet(i, -st);
                return true;
            }
        }
        return true;
    }

    if (msg == WM_LBUTTONDOWN) {
        if (PtInRc(RcTopClose(), lx, ly) || PtInRc(RcCloseBtn(), lx, ly)) {
            g_ui.isOpen = false;
            g_ui.dirty.store(true);
            return true;
        }
        if (PtInRc(RcTitleBar(), lx, ly)) {
            g_ui.panelDragging = true;
            g_ui.panelDragStart = {(LONG)bx, (LONG)by};
            g_ui.panelDragOrigX = g_ui.panelScreenX;
            g_ui.panelDragOrigY = g_ui.panelScreenY;
            return true;
        }
        if (PtInRc(RcRefreshBtn(), lx, ly)) {
            FruitNetRequestRefreshState();
            ShowToast(L"正在刷新实时点券余额与榜单…");
            return true;
        }
        if (PtInRc(RcMuteBtn(), lx, ly)) {
            g_ui.sfx.muted = !g_ui.sfx.muted;
            SaveUserPrefs();
            g_ui.dirty.store(true);
            return true;
        }
        if (PtInRc(RcCharBtn(), lx, ly)) {
            std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
            if (g_ui.shared.characters.size() > 1) {
                auto it = std::find(g_ui.shared.characters.begin(), g_ui.shared.characters.end(), g_ui.shared.characterName);
                size_t idx = (it == g_ui.shared.characters.end()) ? 0 : ((size_t)(it - g_ui.shared.characters.begin()) + 1) % g_ui.shared.characters.size();
                g_ui.shared.characterName = g_ui.shared.characters[idx];
                g_ui.dirty.store(true);
                FruitNetRequestRefreshState();
            }
            return true;
        }
        if (PtInRc(RcRepeatBtn(), lx, ly)) {
            if (!g_ui.animating) {
                std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
                bool any = false;
                for (int i = 0; i < 8; ++i) if (g_ui.shared.lastBets[i] > 0) any = true;
                if (any) {
                    memcpy(g_ui.shared.bets, g_ui.shared.lastBets, sizeof(g_ui.shared.bets));
                    g_ui.sfx.Play(g_ui.sfx.coin);
                    g_ui.dirty.store(true);
                }
            }
            return true;
        }
        if (PtInRc(RcSkipBtn(), lx, ly)) {
            g_ui.skipAnim = !g_ui.skipAnim;
            SaveUserPrefs();
            g_ui.dirty.store(true);
            return true;
        }
        if (PtInRc(RcTabSettle(), lx, ly)) {
            g_ui.activeTab = 0;
            g_ui.dirty.store(true);
            return true;
        }
        if (PtInRc(RcTabRank(), lx, ly)) {
            g_ui.activeTab = 1;
            std::string p, m;
            { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); p = g_ui.shared.rankPeriod; m = g_ui.shared.rankMode; }
            FruitNetRequestLeaderboard(p, m);
            g_ui.dirty.store(true);
            return true;
        }
        if (g_ui.activeTab == 1) {
            const char* pKey[3] = {"today", "week", "all"};
            for (int i = 0; i < 3; ++i) {
                if (PtInRc(RcPeriod(i), lx, ly)) {
                    std::string m;
                    { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); g_ui.shared.rankPeriod = pKey[i]; m = g_ui.shared.rankMode; }
                    FruitNetRequestLeaderboard(pKey[i], m);
                    g_ui.dirty.store(true);
                    return true;
                }
            }
            for (int i = 0; i < 2; ++i) {
                if (PtInRc(RcMode(i), lx, ly)) {
                    std::string p, m = (i == 0 ? "win" : "loss");
                    { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); g_ui.shared.rankMode = m; p = g_ui.shared.rankPeriod; }
                    FruitNetRequestLeaderboard(p, m);
                    g_ui.dirty.store(true);
                    return true;
                }
            }
        }
        for (int i = 0; i < 8; ++i) {
            if (PtInRc(RcBetBtn(i), lx, ly)) {
                int st; { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); st = g_ui.shared.betStep; }
                AdjustBet(i, st);
                return true;
            }
        }
        for (int i = 0; i < 4; ++i) {
            if (PtInRc(RcStepBtn(i), lx, ly)) {
                { std::lock_guard<std::mutex> lk(g_ui.shared.mtx); g_ui.shared.betStep = kBetSteps[i]; }
                g_ui.dirty.store(true);
                return true;
            }
        }
        if (PtInRc(RcClearBtn(), lx, ly)) {
            if (!g_ui.animating) {
                std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
                memset(g_ui.shared.bets, 0, sizeof(g_ui.shared.bets));
                g_ui.dirty.store(true);
            }
            return true;
        }
        if (PtInRc(RcStartBtn(), lx, ly)) {
            TriggerSpin();
            return true;
        }
        return true;
    }

    return true; // 面板范围内的松开/双击也全部拦截，不穿透游戏
}

static int GetEncoderClsid(const WCHAR* mime, CLSID* pClsid) {
    UINT num = 0, size = 0;
    GetImageEncodersSize(&num, &size);
    if (size == 0) return -1;
    std::vector<BYTE> buf(size);
    auto info = reinterpret_cast<ImageCodecInfo*>(buf.data());
    GetImageEncoders(num, size, info);
    for (UINT i = 0; i < num; ++i) {
        if (wcscmp(info[i].MimeType, mime) == 0) { *pClsid = info[i].Clsid; return (int)i; }
    }
    return -1;
}

bool FruitUiDumpPng(const wchar_t* panelPngPath, const wchar_t* iconPngPath) {
    if (!g_ui.gdiReady) {
        GdiplusStartupInput si;
        if (GdiplusStartup(&g_ui.gdiToken, &si, nullptr) == Ok) g_ui.gdiReady = true;
    }
    BuildHudIconBitmap();
    BuildStaticBoardCache();
    {
        std::lock_guard<std::mutex> lk(g_ui.shared.mtx);
        g_ui.shared.pointsBalance = 567;
        g_ui.shared.ceraBalance = 56700;
        g_ui.shared.characterName = L"剑影任务";
        g_ui.shared.bets[0] = 1; g_ui.shared.bets[1] = 2; g_ui.shared.bets[6] = 5; g_ui.shared.bets[7] = 5;
        g_ui.shared.leaderboard = {{1, L"剑影任务", 956, 433}, {2, L"测试勇士", 520, 120}};
        g_ui.shared.jackpots = {L"恭喜勇士「剑影任务」在幸运水果机命中【大BAR ×120】，赢得 120 积分！"};
    }
    g_ui.hitTileIndices = {0, 1, 6, 9};
    g_ui.chaseSlots = {0, 6, 1};
    RepaintPanelCanvas();

    CLSID pngClsid{};
    if (GetEncoderClsid(L"image/png", &pngClsid) < 0) return false;
    bool ok1 = !panelPngPath || (g_ui.panelBmp && g_ui.panelBmp->Save(panelPngPath, &pngClsid, nullptr) == Ok);
    bool ok2 = !iconPngPath || (g_ui.iconBmp && g_ui.iconBmp->Save(iconPngPath, &pngClsid, nullptr) == Ok);
    return ok1 && ok2;
}
