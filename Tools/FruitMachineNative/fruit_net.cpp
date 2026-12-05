#include "fruit_net.h"
#include <winhttp.h>
#include <thread>
#include <queue>
#include <condition_variable>
#include <sstream>
#include <cstdlib>
#include <cstring>
#include <algorithm>

const char* kBetSymKeys[8] = { "bar", "seven", "star", "watermelon", "bell", "lemon", "orange", "apple" };
const wchar_t* kBetSymNames[8] = { L"BAR", L"77", L"双星", L"西瓜", L"铃铛", L"柠檬", L"橙子", L"苹果" };
const int kBetSymBigMult[8] = { 120, 40, 30, 20, 15, 10, 10, 5 };
const int kBetSteps[4] = { 1, 5, 10, 50 };

const FruitTileInfo kFruitBoard[24] = {
    {0,  0, 0, "orange",     L"大橙子",    10,  false, false, "teal"},
    {1,  0, 1, "bell",       L"大铃铛",    15,  false, false, "green"},
    {2,  0, 2, "bar",        L"小BAR",     50,  true,  false, "dark"},
    {3,  0, 3, "bar",        L"大BAR",     120, false, false, "gold"},
    {4,  0, 4, "apple",      L"大苹果",    5,   false, false, "crimson"},
    {5,  0, 5, "apple",      L"小苹果",    3,   true,  false, "rose"},
    {6,  0, 6, "lemon",      L"大柠檬",    10,  false, false, "cyan"},
    {7,  1, 6, "watermelon", L"大西瓜",    20,  false, false, "emerald"},
    {8,  2, 6, "watermelon", L"小西瓜",    3,   true,  false, "mint"},
    {9,  3, 6, "luck_green", L"GOOD LUCK!",0,   false, true,  "luck_green"},
    {10, 4, 6, "apple",      L"大苹果",    5,   false, false, "crimson"},
    {11, 5, 6, "orange",     L"小橙子",    3,   true,  false, "amber"},
    {12, 6, 6, "orange",     L"大橙子",    10,  false, false, "teal"},
    {13, 6, 5, "bell",       L"大铃铛",    15,  false, false, "blue"},
    {14, 6, 4, "seven",      L"小77",      3,   true,  false, "scarlet"},
    {15, 6, 3, "seven",      L"大77",      40,  false, false, "ruby"},
    {16, 6, 2, "apple",      L"大苹果",    5,   false, false, "crimson"},
    {17, 6, 1, "lemon",      L"小柠檬",    3,   true,  false, "lime"},
    {18, 6, 0, "lemon",      L"大柠檬",    10,  false, false, "teal"},
    {19, 5, 0, "star",       L"大双星",    30,  false, false, "sky"},
    {20, 4, 0, "star",       L"小双星",    3,   true,  false, "rose"},
    {21, 3, 0, "luck_red",   L"GOOD LUCK!",0,   false, true,  "luck_red"},
    {22, 2, 0, "apple",      L"大苹果",    5,   false, false, "crimson"},
    {23, 1, 0, "bell",       L"小铃铛",    3,   true,  false, "amber"}
};

int BetSymbolIndexFromKey(const std::string& key) {
    for (int i = 0; i < 8; ++i) {
        if (key == kBetSymKeys[i]) return i;
    }
    return -1;
}

namespace {

std::wstring Utf8ToWide(const std::string& s) {
    if (s.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0);
    if (n <= 0) return L"";
    std::wstring out(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), &out[0], n);
    return out;
}

std::string WideToUtf8(const std::wstring& s) {
    if (s.empty()) return "";
    int n = WideCharToMultiByte(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0, nullptr, nullptr);
    if (n <= 0) return "";
    std::string out(n, '\0');
    WideCharToMultiByte(CP_UTF8, 0, s.data(), (int)s.size(), &out[0], n, nullptr, nullptr);
    return out;
}

std::string JsonEscape(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 8);
    for (unsigned char c : s) {
        if (c == '"') out += "\\\"";
        else if (c == '\\') out += "\\\\";
        else if (c == '\n') out += "\\n";
        else if (c == '\r') out += "\\r";
        else if (c == '\t') out += "\\t";
        else out.push_back((char)c);
    }
    return out;
}

// === 轻量级 JSON 解析器（支持完整对象、数组、数字、布尔、UTF-8 与 \uXXXX 转义） ===
struct JVal {
    enum Type { Null, Bool, Number, String, Array, Object } type = Null;
    bool b = false;
    double num = 0;
    std::string str;
    std::vector<JVal> arr;
    std::vector<std::pair<std::string, JVal>> obj;

    const JVal* Get(const char* key) const {
        if (type != Object) return nullptr;
        for (const auto& kv : obj) if (kv.first == key) return &kv.second;
        return nullptr;
    }
    std::string Str(const char* key, const std::string& def = "") const {
        const JVal* v = Get(key);
        return (v && v->type == String) ? v->str : def;
    }
    long long Int64(const char* key, long long def = 0) const {
        const JVal* v = Get(key);
        return (v && v->type == Number) ? (long long)v->num : def;
    }
    int Int(const char* key, int def = 0) const { return (int)Int64(key, def); }
    bool BoolVal(const char* key, bool def = false) const {
        const JVal* v = Get(key);
        return (v && v->type == Bool) ? v->b : def;
    }
};

struct JParser {
    const std::string& s;
    size_t i = 0;

    void SkipWs() { while (i < s.size() && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) ++i; }

    static void AppendUtf8(std::string& out, unsigned int cp) {
        if (cp < 0x80) out.push_back((char)cp);
        else if (cp < 0x800) {
            out.push_back((char)(0xC0 | (cp >> 6)));
            out.push_back((char)(0x80 | (cp & 0x3F)));
        } else if (cp < 0x10000) {
            out.push_back((char)(0xE0 | (cp >> 12)));
            out.push_back((char)(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back((char)(0x80 | (cp & 0x3F)));
        } else {
            out.push_back((char)(0xF0 | (cp >> 18)));
            out.push_back((char)(0x80 | ((cp >> 12) & 0x3F)));
            out.push_back((char)(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back((char)(0x80 | (cp & 0x3F)));
        }
    }

    unsigned int ParseHex4() {
        unsigned int v = 0;
        for (int k = 0; k < 4 && i < s.size(); ++k, ++i) {
            char c = s[i];
            v <<= 4;
            if (c >= '0' && c <= '9') v |= (unsigned)(c - '0');
            else if (c >= 'a' && c <= 'f') v |= (unsigned)(c - 'a' + 10);
            else if (c >= 'A' && c <= 'F') v |= (unsigned)(c - 'A' + 10);
        }
        return v;
    }

    std::string ParseString() {
        std::string out;
        if (i >= s.size() || s[i] != '"') return out;
        ++i;
        while (i < s.size()) {
            char c = s[i++];
            if (c == '"') break;
            if (c == '\\' && i < s.size()) {
                char e = s[i++];
                switch (e) {
                    case '"': out.push_back('"'); break;
                    case '\\': out.push_back('\\'); break;
                    case '/': out.push_back('/'); break;
                    case 'n': out.push_back('\n'); break;
                    case 'r': out.push_back('\r'); break;
                    case 't': out.push_back('\t'); break;
                    case 'b': out.push_back('\b'); break;
                    case 'f': out.push_back('\f'); break;
                    case 'u': {
                        unsigned int cp = ParseHex4();
                        if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < s.size() && s[i] == '\\' && s[i + 1] == 'u') {
                            i += 2;
                            unsigned int lo = ParseHex4();
                            if (lo >= 0xDC00 && lo <= 0xDFFF)
                                cp = 0x10000 + (((cp - 0xD800) << 10) | (lo - 0xDC00));
                        }
                        AppendUtf8(out, cp);
                        break;
                    }
                    default: out.push_back(e); break;
                }
            } else {
                out.push_back(c);
            }
        }
        return out;
    }

    JVal Parse() {
        SkipWs();
        JVal v;
        if (i >= s.size()) return v;
        char c = s[i];
        if (c == '"') {
            v.type = JVal::String;
            v.str = ParseString();
            return v;
        }
        if (c == '{') {
            v.type = JVal::Object;
            ++i;
            SkipWs();
            if (i < s.size() && s[i] == '}') { ++i; return v; }
            while (i < s.size()) {
                SkipWs();
                std::string k = ParseString();
                SkipWs();
                if (i < s.size() && s[i] == ':') ++i;
                v.obj.emplace_back(std::move(k), Parse());
                SkipWs();
                if (i < s.size() && s[i] == ',') { ++i; continue; }
                if (i < s.size() && s[i] == '}') { ++i; break; }
                break;
            }
            return v;
        }
        if (c == '[') {
            v.type = JVal::Array;
            ++i;
            SkipWs();
            if (i < s.size() && s[i] == ']') { ++i; return v; }
            while (i < s.size()) {
                v.arr.push_back(Parse());
                SkipWs();
                if (i < s.size() && s[i] == ',') { ++i; continue; }
                if (i < s.size() && s[i] == ']') { ++i; break; }
                break;
            }
            return v;
        }
        if (c == 't' && s.compare(i, 4, "true") == 0) { v.type = JVal::Bool; v.b = true; i += 4; return v; }
        if (c == 'f' && s.compare(i, 5, "false") == 0) { v.type = JVal::Bool; v.b = false; i += 5; return v; }
        if (c == 'n' && s.compare(i, 4, "null") == 0) { v.type = JVal::Null; i += 4; return v; }
        if (c == '-' || (c >= '0' && c <= '9')) {
            size_t start = i;
            if (s[i] == '-') ++i;
            while (i < s.size() && ((s[i] >= '0' && s[i] <= '9') || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-')) ++i;
            v.type = JVal::Number;
            v.num = std::strtod(s.substr(start, i - start).c_str(), nullptr);
            return v;
        }
        return v;
    }
};

JVal ParseJson(const std::string& raw) {
    JParser p{raw, 0};
    return p.Parse();
}

bool HttpRequestJson(const std::string& baseUrl, const wchar_t* method, const std::string& path,
                     const std::string& playerToken, const std::string& bodyUtf8,
                     int& outStatus, std::string& outBody) {
    outStatus = 0;
    outBody.clear();

    std::wstring wUrl = Utf8ToWide(baseUrl + path);
    URL_COMPONENTSW uc{};
    uc.dwStructSize = sizeof(uc);
    wchar_t host[256]{};
    wchar_t urlPath[1024]{};
    uc.lpszHostName = host; uc.dwHostNameLength = 255;
    uc.lpszUrlPath = urlPath; uc.dwUrlPathLength = 1023;
    if (!WinHttpCrackUrl(wUrl.c_str(), (DWORD)wUrl.size(), 0, &uc)) return false;

    HINTERNET hSess = WinHttpOpen(L"DNF95FruitNative/1.0", WINHTTP_ACCESS_TYPE_NO_PROXY, nullptr, nullptr, 0);
    if (!hSess) return false;
    WinHttpSetTimeouts(hSess, 5000, 5000, 8000, 12000);

    HINTERNET hConn = WinHttpConnect(hSess, host, uc.nPort, 0);
    if (!hConn) { WinHttpCloseHandle(hSess); return false; }

    DWORD flags = (uc.nScheme == INTERNET_SCHEME_HTTPS) ? WINHTTP_FLAG_SECURE : 0;
    HINTERNET hReq = WinHttpOpenRequest(hConn, method, urlPath, nullptr, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, flags);
    if (!hReq) { WinHttpCloseHandle(hConn); WinHttpCloseHandle(hSess); return false; }

    std::wstring headers = L"Content-Type: application/json\r\n";
    if (!playerToken.empty()) {
        headers += L"X-Player-Token: " + Utf8ToWide(playerToken) + L"\r\n";
    }
    BOOL ok = WinHttpSendRequest(
        hReq, headers.c_str(), (DWORD)headers.size(),
        bodyUtf8.empty() ? WINHTTP_NO_REQUEST_DATA : (LPVOID)bodyUtf8.data(),
        (DWORD)bodyUtf8.size(), (DWORD)bodyUtf8.size(), 0);
    if (ok) ok = WinHttpReceiveResponse(hReq, nullptr);
    if (ok) {
        DWORD status = 0, sz = sizeof(status);
        WinHttpQueryHeaders(hReq, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &sz, WINHTTP_NO_HEADER_INDEX);
        outStatus = (int)status;
        for (;;) {
            DWORD avail = 0;
            if (!WinHttpQueryDataAvailable(hReq, &avail) || avail == 0) break;
            size_t oldSize = outBody.size();
            outBody.resize(oldSize + avail);
            DWORD read = 0;
            if (!WinHttpReadData(hReq, &outBody[oldSize], avail, &read)) break;
            outBody.resize(oldSize + read);
        }
    }

    WinHttpCloseHandle(hReq);
    WinHttpCloseHandle(hConn);
    WinHttpCloseHandle(hSess);
    return ok != FALSE;
}

struct NetTask {
    enum Kind { RefreshState, LoadLeaderboard, Spin, PollDragonState, TriggerDragonAction } kind;
    std::string period;
    std::string mode;
    std::string dragonAction;
    std::wstring charName;
    int bets[8] = {};
};

FruitSharedState* g_state = nullptr;
std::atomic<bool>* g_dirty = nullptr;
std::atomic<bool>* g_dragonDirty = nullptr;
std::mutex g_qMtx;
std::condition_variable g_qCv;
std::queue<NetTask> g_queue;
std::atomic<bool> g_running{false};
std::atomic<bool> g_dragonPollQueued{false};
DWORD g_lastServerInfoPollTick = 0;
std::thread g_worker;

std::string GetEnvStr(const char* name) {
    char buf[1024]{};
    DWORD n = GetEnvironmentVariableA(name, buf, sizeof(buf) - 1);
    return n > 0 ? std::string(buf, n) : "";
}

void ReadServerAddressFromClientIni(std::string& outUrl) {
    char exePath[MAX_PATH]{};
    GetModuleFileNameA(nullptr, exePath, MAX_PATH);
    std::string dir(exePath);
    size_t slash = dir.find_last_of("\\/");
    if (slash != std::string::npos) dir.resize(slash + 1);
    std::string ini = dir + "client.ini";
    char addr[128]{};
    GetPrivateProfileStringA("server", "address", "", addr, sizeof(addr) - 1, ini.c_str());
    if (addr[0] != '\0') {
        outUrl = std::string("http://") + addr + ":28080";
    }
}

void HandleRefreshState() {
    std::string baseUrl, acct, tok, prefChar;
    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        baseUrl = g_state->opsBaseUrl;
        acct = g_state->account;
        tok = g_state->playerToken;
        prefChar = WideToUtf8(g_state->characterName);
    }

    // 1. 检查服务端总开关
    int st = 0; std::string body;
    if (HttpRequestJson(baseUrl, L"GET", "/api/public/server-info", "", "", st, body) && st == 200) {
        auto root = ParseJson(body);
        bool fe = root.BoolVal("fruitMachineEnabled", true);
        std::lock_guard<std::mutex> lk(g_state->mtx);
        g_state->featureEnabled = fe;
        g_state->featureEnabledAtom.store(fe, std::memory_order_relaxed);
    }

    if (acct.empty() || tok.empty()) {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        g_state->hasAuth = false;
        g_state->walletOk = false;
        g_state->statusText = L"请使用新版 DNF95Launcher 登录启动游戏以自动同步点券";
        g_state->statusKind = 3;
        if (g_dirty) g_dirty->store(true);
        return;
    }

    std::string reqBody = "{\"account\":\"" + JsonEscape(acct) + "\",\"characterName\":\"" + JsonEscape(prefChar) + "\"}";
    if (!HttpRequestJson(baseUrl, L"POST", "/api/public/fruit/state", tok, reqBody, st, body)) {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        g_state->statusText = L"无法连接服务端，请检查网络";
        g_state->statusKind = 3;
        if (g_dirty) g_dirty->store(true);
        return;
    }

    auto root = ParseJson(body);
    std::lock_guard<std::mutex> lk(g_state->mtx);
    if (st != 200 || !root.BoolVal("ok", false)) {
        g_state->walletOk = false;
        g_state->statusText = Utf8ToWide(root.Str("error", "同步状态失败"));
        g_state->statusKind = 3;
        if (g_dirty) g_dirty->store(true);
        return;
    }

    g_state->hasAuth = true;
    g_state->initialized = true;
    g_state->walletOk = root.BoolVal("walletOk", true);
    g_state->ceraBalance = root.Int64("ceraBalance", 0);
    g_state->pointsBalance = root.Int64("pointsBalance", 0);
    g_state->todayUsed = root.Int("todayUsed", 0);
    g_state->dailyLimit = root.Int("dailyLimit", 0);
    g_state->characterName = Utf8ToWide(root.Str("characterName", ""));

    g_state->characters.clear();
    if (const JVal* chArr = root.Get("characters"); chArr && chArr->type == JVal::Array) {
        for (const auto& el : chArr->arr)
            if (el.type == JVal::String && !el.str.empty()) g_state->characters.push_back(Utf8ToWide(el.str));
    }

    if (const JVal* cfg = root.Get("config")) {
        bool fe = cfg->BoolVal("enabled", true);
        g_state->featureEnabled = fe;
        g_state->featureEnabledAtom.store(fe, std::memory_order_relaxed);
        g_state->ceraPerPoint = std::max(1, cfg->Int("ceraPerPoint", 100));
        g_state->dailyLimit = cfg->Int("dailyLimit", 0);
        g_state->maxBetPerSymbol = std::max(1, cfg->Int("maxBetPerSymbol", 99));
        g_state->maxTotalBet = std::max(1, cfg->Int("maxTotalBet", 500));
    }

    // 同步历史上次押注（仅当本地 lastBets 为空时）
    bool hasLocalLast = false;
    for (int i = 0; i < 8; ++i) if (g_state->lastBets[i] > 0) hasLocalLast = true;
    if (!hasLocalLast) {
        if (const JVal* lb = root.Get("lastBets"); lb && lb->type == JVal::Object) {
            for (int i = 0; i < 8; ++i) g_state->lastBets[i] = lb->Int(kBetSymKeys[i], 0);
        }
    }

    g_state->jackpots.clear();
    if (const JVal* jpArr = root.Get("jackpots"); jpArr && jpArr->type == JVal::Array) {
        for (const auto& el : jpArr->arr) {
            std::string t = el.Str("text");
            if (!t.empty()) g_state->jackpots.push_back(Utf8ToWide(t));
        }
    }

    if (!g_state->walletOk) {
        g_state->statusText = Utf8ToWide(root.Str("walletError", "请先进入游戏创建角色"));
        g_state->statusKind = 3;
    } else if (!g_state->featureEnabled) {
        g_state->statusText = L"幸运水果机暂由管理员暂停开放";
        g_state->statusKind = 3;
    } else if (g_state->statusKind == 3) {
        g_state->statusText = L"请点击下方水果图标下注，点击开始启动转盘";
        g_state->statusKind = 0;
    }
    if (g_dirty) g_dirty->store(true);
}

void HandleLeaderboard(const std::string& period, const std::string& mode) {
    std::string baseUrl;
    { std::lock_guard<std::mutex> lk(g_state->mtx); baseUrl = g_state->opsBaseUrl; }
    int st = 0; std::string body;
    std::string path = "/api/public/fruit/leaderboard?period=" + period + "&mode=" + mode + "&limit=20";
    if (!HttpRequestJson(baseUrl, L"GET", path, "", "", st, body) || st != 200) return;
    auto root = ParseJson(body);
    std::vector<FruitLeaderEntry> rows;
    if (const JVal* arr = root.Get("rows"); arr && arr->type == JVal::Array) {
        for (const auto& el : arr->arr) {
            FruitLeaderEntry e;
            e.rank = el.Int("rank", (int)rows.size() + 1);
            e.characterName = Utf8ToWide(el.Str("characterName", ""));
            e.totalWin = el.Int64("totalWin", 0);
            e.netWin = el.Int64("netWin", 0);
            rows.push_back(std::move(e));
        }
    }
    std::lock_guard<std::mutex> lk(g_state->mtx);
    g_state->leaderboard = std::move(rows);
    if (g_dirty) g_dirty->store(true);
}

void HandleSpin(const std::wstring& charName, const int bets[8]) {
    std::string baseUrl, acct, tok;
    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        baseUrl = g_state->opsBaseUrl;
        acct = g_state->account;
        tok = g_state->playerToken;
    }

    std::ostringstream oss;
    oss << "{\"account\":\"" << JsonEscape(acct) << "\",\"characterName\":\"" << JsonEscape(WideToUtf8(charName)) << "\",\"bets\":{";
    for (int i = 0; i < 8; ++i) {
        if (i > 0) oss << ",";
        oss << "\"" << kBetSymKeys[i] << "\":" << bets[i];
    }
    oss << "}}";

    FruitSpinResponse res;
    int st = 0; std::string body;
    if (!HttpRequestJson(baseUrl, L"POST", "/api/public/fruit/spin", tok, oss.str(), st, body)) {
        res.ok = false;
        res.error = L"网络通信失败，请重试";
    } else {
        auto root = ParseJson(body);
        res.ok = (st == 200) && root.BoolVal("ok", false);
        res.error = Utf8ToWide(root.Str("error", res.ok ? "" : "开奖失败"));
        res.spinId = root.Int64("spinId", 0);
        res.landingIndex = root.Int("landingIndex", 0);
        res.landingSymbol = root.Str("landingSymbol", "");
        res.landingName = Utf8ToWide(root.Str("landingName", ""));
        res.bonusType = root.Str("bonusType", "");
        res.bonusLabel = Utf8ToWide(root.Str("bonusLabel", ""));
        if (const JVal* cw = root.Get("chaseWheelIndices"); cw && cw->type == JVal::Array) {
            for (const auto& el : cw->arr) if (el.type == JVal::Number) res.chaseWheelIndices.push_back((int)el.num);
        }
        if (const JVal* hArr = root.Get("hits"); hArr && hArr->type == JVal::Array) {
            for (const auto& el : hArr->arr) {
                FruitHitInfo hi;
                hi.tileIndex = el.Int("tileIndex", 0);
                hi.symbol = el.Str("symbol", "");
                hi.tileName = Utf8ToWide(el.Str("tileName", ""));
                hi.multiplier = el.Int("multiplier", 0);
                hi.bet = el.Int("bet", 0);
                hi.winPoints = el.Int("winPoints", 0);
                res.hits.push_back(std::move(hi));
            }
        }
        res.totalBet = root.Int("totalBet", 0);
        res.totalWin = root.Int("totalWin", 0);
        res.netWin = root.Int("netWin", 0);
        res.ceraPerPoint = std::max(1, root.Int("ceraPerPoint", 100));
        res.newCeraBalance = root.Int64("newCeraBalance", 0);
        res.newPointsBalance = root.Int64("newPointsBalance", 0);
        res.todayUsed = root.Int("todayUsed", 0);
        res.dailyLimit = root.Int("dailyLimit", 0);
        res.isJackpot = root.BoolVal("isJackpot", false);
        res.jackpotText = Utf8ToWide(root.Str("jackpotText", ""));
    }

    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        g_state->pendingSpin = std::move(res);
        g_state->spinResultReady = true;
        g_state->spinInFlight = false;
        if (g_dirty) g_dirty->store(true);
    }
}

void ApplyDragonStateJson(const JVal* stVal) {
    if (!stVal || stVal->type != JVal::Object || !g_state) return;
    bool changed = false;
    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        auto& d = g_state->dragon;
        bool nEnabled = stVal->BoolVal("enabled", false);
        bool nInTown = stVal->BoolVal("inTown", false);
        bool nEligible = stVal->BoolVal("eligible", false);
        int nPeriod = stVal->Int("period", 1);
        std::wstring nName = Utf8ToWide(stVal->Str("displayName", ""));
        bool nSummon = stVal->BoolVal("summonActive", false);
        bool nRide = stVal->BoolVal("rideActive", false);
        bool nBattle = stVal->BoolVal("townBattleForm", false);
        std::wstring lIdle = Utf8ToWide(stVal->Str("leftIdleLabel", "召唤"));
        std::wstring lAct = Utf8ToWide(stVal->Str("leftActiveLabel", "解除\n召唤"));
        std::wstring rIdle = Utf8ToWide(stVal->Str("rightIdleLabel", (nPeriod == 1 || nPeriod == 3) ? "骑乘" : "变身"));
        std::wstring rAct = Utf8ToWide(stVal->Str("rightActiveLabel", (nPeriod == 1 || nPeriod == 3) ? "解除\n骑乘" : "解除\n变身"));

        if (!d.initialized || d.enabled != nEnabled || d.inTown != nInTown || d.eligible != nEligible ||
            d.period != nPeriod || d.displayName != nName || d.summonActive != nSummon ||
            d.rideActive != nRide || d.townBattleForm != nBattle ||
            d.leftIdleLabel != lIdle || d.leftActiveLabel != lAct ||
            d.rightIdleLabel != rIdle || d.rightActiveLabel != rAct) {
            changed = true;
        }
        d.initialized = true;
        d.enabled = nEnabled;
        d.inTown = nInTown;
        d.eligible = nEligible;
        d.period = nPeriod;
        d.displayName = std::move(nName);
        d.summonActive = nSummon;
        d.rideActive = nRide;
        d.townBattleForm = nBattle;
        d.leftIdleLabel = std::move(lIdle);
        d.leftActiveLabel = std::move(lAct);
        d.rightIdleLabel = std::move(rIdle);
        d.rightActiveLabel = std::move(rAct);
        g_state->dragonVisibleAtom.store(nEnabled && nInTown && nEligible, std::memory_order_relaxed);
    }
    if (changed && g_dragonDirty) g_dragonDirty->store(true);
}

void HandlePollDragonState() {
    g_dragonPollQueued.store(false);
    if (!g_state) return;

    std::string baseUrl, acct, tok;
    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        baseUrl = g_state->opsBaseUrl;
        acct = g_state->account;
        tok = g_state->playerToken;
    }

    // 同步服务端水果机开关（每 5 秒检查一次，保证 GM 后台实时切换城镇 1186 按钮显隐）
    DWORD now = GetTickCount();
    if (now - g_lastServerInfoPollTick >= 5000 || g_lastServerInfoPollTick == 0) {
        g_lastServerInfoPollTick = now;
        int stInfo = 0; std::string infoBody;
        if (HttpRequestJson(baseUrl, L"GET", "/api/public/server-info", "", "", stInfo, infoBody) && stInfo == 200) {
            auto infoRoot = ParseJson(infoBody);
            bool fe = infoRoot.BoolVal("fruitMachineEnabled", true);
            std::lock_guard<std::mutex> lk(g_state->mtx);
            g_state->featureEnabled = fe;
            g_state->featureEnabledAtom.store(fe, std::memory_order_relaxed);
        }
    }

    if (acct.empty() || tok.empty()) return;

    std::string reqBody = "{\"account\":\"" + JsonEscape(acct) + "\"}";
    int st = 0; std::string body;
    if (!HttpRequestJson(baseUrl, L"POST", "/api/public/dragon-state", tok, reqBody, st, body) || st != 200)
        return;

    auto root = ParseJson(body);
    if (!root.BoolVal("ok", false)) return;
    ApplyDragonStateJson(root.Get("state"));
}

void HandleTriggerDragonAction(const std::string& action) {
    if (!g_state) return;
    std::string baseUrl, acct, tok;
    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        baseUrl = g_state->opsBaseUrl;
        acct = g_state->account;
        tok = g_state->playerToken;
    }

    if (!acct.empty() && !tok.empty() && !action.empty()) {
        std::string reqBody = "{\"account\":\"" + JsonEscape(acct) + "\",\"action\":\"" + JsonEscape(action) + "\"}";
        int st = 0; std::string body;
        if (HttpRequestJson(baseUrl, L"POST", "/api/public/dragon-action", tok, reqBody, st, body)) {
            auto root = ParseJson(body);
            ApplyDragonStateJson(root.Get("state"));
        }
    }

    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        g_state->dragon.actionInFlight = false;
    }
    if (g_dragonDirty) g_dragonDirty->store(true);
}

void WorkerLoop() {
    while (g_running.load()) {
        NetTask task;
        {
            std::unique_lock<std::mutex> lk(g_qMtx);
            g_qCv.wait(lk, [] { return !g_running.load() || !g_queue.empty(); });
            if (!g_running.load()) break;
            task = std::move(g_queue.front());
            g_queue.pop();
        }
        if (task.kind == NetTask::RefreshState) HandleRefreshState();
        else if (task.kind == NetTask::LoadLeaderboard) HandleLeaderboard(task.period, task.mode);
        else if (task.kind == NetTask::Spin) HandleSpin(task.charName, task.bets);
        else if (task.kind == NetTask::PollDragonState) HandlePollDragonState();
        else if (task.kind == NetTask::TriggerDragonAction) HandleTriggerDragonAction(task.dragonAction);
    }
}

} // namespace

void FruitNetInit(FruitSharedState* state, std::atomic<bool>* uiDirty) {
    g_state = state;
    g_dirty = uiDirty;

    std::string envUrl = GetEnvStr("S5A9_OPS_URL");
    std::string envAcct = GetEnvStr("S5A9_PLAYER_ACCOUNT");
    std::string envTok = GetEnvStr("S5A9_PLAYER_TOKEN");
    if (envUrl.empty()) ReadServerAddressFromClientIni(envUrl);
    if (!envUrl.empty() && envUrl.back() == '/') envUrl.pop_back();

    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        if (!envUrl.empty()) g_state->opsBaseUrl = envUrl;
        g_state->account = envAcct;
        g_state->playerToken = envTok;
        g_state->hasAuth = !envAcct.empty() && !envTok.empty();
    }

    g_running.store(true);
    g_worker = std::thread(WorkerLoop);
    FruitNetRequestRefreshState();
    FruitNetRequestLeaderboard("today", "win");
}

void FruitNetShutdown() {
    if (!g_running.exchange(false)) return;
    g_qCv.notify_all();
    if (g_worker.joinable()) g_worker.join();
}

void FruitNetRequestRefreshState() {
    if (!g_running.load()) return;
    std::lock_guard<std::mutex> lk(g_qMtx);
    g_queue.push(NetTask{NetTask::RefreshState});
    g_qCv.notify_one();
}

void FruitNetRequestLeaderboard(const std::string& period, const std::string& mode) {
    if (!g_running.load()) return;
    std::lock_guard<std::mutex> lk(g_qMtx);
    NetTask t{NetTask::LoadLeaderboard};
    t.period = period;
    t.mode = mode;
    g_queue.push(std::move(t));
    g_qCv.notify_one();
}

void FruitNetSetDragonDirty(std::atomic<bool>* dragonDirty) {
    g_dragonDirty = dragonDirty;
}

void FruitNetRequestSpin(const std::wstring& charName, const int bets[8]) {
    if (!g_running.load()) return;
    std::lock_guard<std::mutex> lk(g_qMtx);
    NetTask t{NetTask::Spin};
    t.charName = charName;
    memcpy(t.bets, bets, sizeof(t.bets));
    g_queue.push(std::move(t));
    g_qCv.notify_one();
}

void FruitNetPollDragonState() {
    if (!g_running.load()) return;
    if (g_dragonPollQueued.exchange(true)) return;
    std::lock_guard<std::mutex> lk(g_qMtx);
    g_queue.push(NetTask{NetTask::PollDragonState});
    g_qCv.notify_one();
}

void FruitNetTriggerDragonAction(const std::string& action) {
    if (!g_running.load() || !g_state) return;
    {
        std::lock_guard<std::mutex> lk(g_state->mtx);
        if (g_state->dragon.actionInFlight) return;
        g_state->dragon.actionInFlight = true;
    }
    if (g_dragonDirty) g_dragonDirty->store(true);
    std::lock_guard<std::mutex> lk(g_qMtx);
    NetTask t{NetTask::TriggerDragonAction};
    t.dragonAction = action;
    g_queue.push(std::move(t));
    g_qCv.notify_one();
}
