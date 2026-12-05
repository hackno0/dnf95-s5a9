#pragma once
#include <windows.h>
#include <string>
#include <vector>
#include <mutex>
#include <atomic>

struct FruitTileInfo {
    int index;
    int row;
    int col;
    std::string symbol;
    std::wstring name;
    int multiplier;
    bool isSmall;
    bool isLuck;
    std::string tone;
};

struct FruitHitInfo {
    int tileIndex;
    std::string symbol;
    std::wstring tileName;
    int multiplier;
    int bet;
    int winPoints;
};

struct FruitLeaderEntry {
    int rank;
    std::wstring characterName;
    long long totalWin;
    long long netWin;
};

struct FruitLocalHistEntry {
    std::wstring label;
    int netWin;
};

struct FruitSpinResponse {
    bool ok = false;
    std::wstring error;
    long long spinId = 0;
    int landingIndex = 0;
    std::string landingSymbol;
    std::wstring landingName;
    std::string bonusType;
    std::wstring bonusLabel;
    std::vector<int> chaseWheelIndices;
    std::vector<FruitHitInfo> hits;
    int totalBet = 0;
    int totalWin = 0;
    int netWin = 0;
    int ceraPerPoint = 100;
    long long newCeraBalance = 0;
    long long newPointsBalance = 0;
    int todayUsed = 0;
    int dailyLimit = 0;
    bool isJackpot = false;
    std::wstring jackpotText;
};

struct FruitSharedState {
    std::mutex mtx;
    std::atomic<bool> featureEnabledAtom{true};
    std::atomic<bool> dragonVisibleAtom{false};
    bool initialized = false;
    bool hasAuth = false;
    bool featureEnabled = true;
    bool walletOk = false;
    std::wstring statusText = L"请点击下方水果图标下注，点击开始启动转盘";
    int statusKind = 0; // 0=normal, 1=win, 2=lose, 3=err

    std::string opsBaseUrl = "http://114.66.24.121:28080";
    std::string account;
    std::string playerToken;
    std::wstring characterName;
    std::vector<std::wstring> characters;

    long long ceraBalance = 0;
    long long pointsBalance = 0;
    int ceraPerPoint = 100;
    int todayUsed = 0;
    int dailyLimit = 0;
    int maxBetPerSymbol = 99;
    int maxTotalBet = 500;

    int bets[8] = {0,0,0,0,0,0,0,0};
    int lastBets[8] = {0,0,0,0,0,0,0,0};
    int betStep = 1;

    std::vector<FruitLeaderEntry> leaderboard;
    std::string rankPeriod = "today"; // today | week | all
    std::string rankMode = "win";     // win | loss

    std::vector<std::wstring> jackpots;
    int jackpotCursor = 0;

    bool hasLastResult = false;
    FruitSpinResponse lastResult;
    std::vector<FruitLocalHistEntry> localHistory;

    // Spin request / response handoff
    bool spinInFlight = false;
    bool spinResultReady = false;
    FruitSpinResponse pendingSpin;

    // Dragon Robe 1~4期 城镇交互按钮实时状态
    struct DragonState {
        bool initialized = false;
        bool enabled = false;
        bool inTown = false;
        bool eligible = false;
        int period = 1;
        std::wstring displayName;
        bool summonActive = false;
        bool rideActive = false;
        bool townBattleForm = false;
        std::wstring leftIdleLabel = L"召唤";
        std::wstring leftActiveLabel = L"解除\n召唤";
        std::wstring rightIdleLabel = L"骑乘";
        std::wstring rightActiveLabel = L"解除\n骑乘";
        bool actionInFlight = false;
    } dragon;
};

extern const FruitTileInfo kFruitBoard[24];
extern const char* kBetSymKeys[8];
extern const wchar_t* kBetSymNames[8];
extern const int kBetSymBigMult[8];
extern const int kBetSteps[4];

int BetSymbolIndexFromKey(const std::string& key);

void FruitNetInit(FruitSharedState* state, std::atomic<bool>* uiDirty);
void FruitNetSetDragonDirty(std::atomic<bool>* dragonDirty);
void FruitNetShutdown();
void FruitNetRequestRefreshState();
void FruitNetRequestLeaderboard(const std::string& period, const std::string& mode);
void FruitNetRequestSpin(const std::wstring& charName, const int bets[8]);
void FruitNetPollDragonState();
void FruitNetTriggerDragonAction(const std::string& action);
