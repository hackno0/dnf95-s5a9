using DfoServer.Game.Characters;

namespace DfoServer.Game.Session;

internal enum DragonRobeFollowUpKind : byte
{
    None = 0,
    SummonStay = 1,
    ClearPhase = 2,
    ApplyRideDisguise = 3,
    ClearRidePhase = 4
}

internal sealed record DragonRobeStatusSnapshot(
    bool Enabled,
    bool InTown,
    bool Eligible,
    byte Period,
    string DisplayName,
    bool SummonActive,
    bool RideActive,
    bool TownBattleForm,
    string LeftIdleLabel,
    string LeftActiveLabel,
    string RightIdleLabel,
    string RightActiveLabel);

internal sealed record DragonRobeCommandResult(
    bool Accepted,
    string Message,
    DragonRobeStatusSnapshot State);

internal sealed record DragonRobeActionOutcome(
    bool Accepted,
    string Message,
    Character? Character,
    long Epoch,
    SessionPhase Phase,
    bool NeedsActorRefresh,
    bool NeedsPlayerRefresh,
    bool NeedsDisguiseTimerRefresh,
    ulong EffectToken = 0,
    int FollowUpDelayMs = 0,
    DragonRobeFollowUpKind FollowUpKind = DragonRobeFollowUpKind.None,
    int SecondDelayMs = 0);

internal sealed partial class GameSession
{
    public DragonRobeStatusSnapshot ReadDragonRobeStatus(long nowMs) => owner.Execute(() =>
    {
        bool enabled = DragonRobeCatalog.EffectsActive;
        bool inTown = Ready && Phase == SessionPhase.Town && Selected is not null;
        if (!inTown || Selected is not { } character)
            return BuildDragonStatusSnapshot(enabled, false, null, false, false, false);

        var profile = DragonRobeCatalog.Detect(character);
        var visual = character.DragonRobe ?? new DragonRobeVisualState();
        bool ridingNow = (character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId } d && d.Active(nowMs))
            || visual.TownEffectPhase == DragonRobeTownEffectPhase.TransformApply;
        return BuildDragonStatusSnapshot(enabled, true, profile, visual.SummonActive, ridingNow, visual.TownBattleForm);
    });

    internal static DragonRobeStatusSnapshot BuildDragonStatusSnapshot(
        bool enabled,
        bool inTown,
        DragonRobeProfile? profile,
        bool summonActive,
        bool rideActive,
        bool townBattleForm)
    {
        byte period = profile?.Period ?? 1;
        string rightIdle = period is 1 or 3 ? "骑乘" : "变身";
        string rightActive = period is 1 or 3 ? "解除\n骑乘" : "解除\n变身";
        return new DragonRobeStatusSnapshot(
            Enabled: enabled,
            InTown: inTown,
            Eligible: enabled && inTown && profile is not null,
            Period: period,
            DisplayName: profile?.DisplayName ?? "",
            SummonActive: summonActive && profile is not null,
            RideActive: rideActive && profile is not null,
            TownBattleForm: townBattleForm && profile is not null,
            LeftIdleLabel: "召唤",
            LeftActiveLabel: "解除\n召唤",
            RightIdleLabel: rightIdle,
            RightActiveLabel: rightActive);
    }

    public DragonRobeActionOutcome ExecuteDragonRobeAction(string rawAction, long nowMs) => owner.Execute(() =>
    {
        if (!DragonRobeCatalog.EffectsActive)
        {
            return new DragonRobeActionOutcome(false, "当前服务器未开启龙袍特效开关（请在 GM 后台「全服设置」中开启）。",
                null, SelectionEpoch, Phase, false, false, false);
        }
        if (!Ready || Selected is not { } character)
        {
            return new DragonRobeActionOutcome(false, "角色尚未进入游戏世界，请进城后再操作龙袍特效。",
                null, SelectionEpoch, Phase, false, false, false);
        }

        string action = (rawAction ?? "").Trim().ToLowerInvariant();
        var profile = DragonRobeCatalog.Detect(character);
        var visual = character.DragonRobe ?? new DragonRobeVisualState();
        ulong nextToken = visual.TownEffectToken + 1;

        if (action is "status" or "info" or "龙袍" or "/龙袍")
        {
            if (profile is null)
            {
                return new DragonRobeActionOutcome(true,
                    "未检测到完整 8 件神器龙袍（穿齐同职业同系列 8 件龙袍或神器克隆后自动激活城镇神兽伴随与移动足迹；支持 Alt+1 / /变身、Alt+2 / /骑乘、/召唤、Alt+3 / /副本变身）。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            bool ridingNow = (character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId } d && d.Active(nowMs))
                || visual.TownEffectPhase == DragonRobeTownEffectPhase.TransformApply;
            string msg = $"当前龙袍：{profile.DisplayName}（{profile.Period}期）｜城镇神兽：{(visual.SummonActive ? "已召唤" : "待机")}（/召唤）｜城镇骑乘/变形：{(ridingNow ? "已开启" : "未开启")}（Alt+2 或 /骑乘）｜城镇战斗形态：{(visual.TownBattleForm ? "已开启" : "常规形态")}（Alt+1 或 /变身）｜副本自动战斗形态：{(visual.DungeonAutoBattle ? "已开启" : "已关闭")}（Alt+3 或 /副本变身）";
            return new DragonRobeActionOutcome(true, msg, character, SelectionEpoch, Phase, false, false, false);
        }

        if (action is "summon" or "召唤" or "/召唤")
        {
            if (Phase != SessionPhase.Town)
                return new DragonRobeActionOutcome(false, "神兽召唤仅可在城镇中使用。",
                    character, SelectionEpoch, Phase, false, false, false);

            if (visual.SummonActive)
            {
                Selected = character with
                {
                    DragonRobe = visual with
                    {
                        SummonActive = false,
                        TownEffectPhase = DragonRobeTownEffectPhase.SummonCancel,
                        TownEffectToken = nextToken
                    }
                };
                string setTitle = profile?.DisplayName ?? "神器龙袍";
                return new DragonRobeActionOutcome(true, $"已解除【{setTitle}】城镇神兽伴随。",
                    Selected, SelectionEpoch, Phase, true, true, false,
                    EffectToken: nextToken, FollowUpDelayMs: 1000, FollowUpKind: DragonRobeFollowUpKind.ClearPhase);
            }
            if (profile is null)
            {
                return new DragonRobeActionOutcome(false, "请先穿齐完整 8 件同职业同系列神器龙袍（或神器克隆）后再召唤神兽。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            bool wasRiding = character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId };
            if (wasRiding) pendingDisguise = null;
            Selected = character with
            {
                Disguise = wasRiding ? null : character.Disguise,
                DragonRobe = visual with
                {
                    SummonActive = true,
                    TownEffectPhase = DragonRobeTownEffectPhase.SummonCall,
                    TownEffectToken = nextToken
                }
            };
            return new DragonRobeActionOutcome(true,
                $"已召唤【{profile.DisplayName}（{profile.Period}期）】城镇神兽伴随。",
                Selected, SelectionEpoch, Phase, true, true, wasRiding,
                EffectToken: nextToken, FollowUpDelayMs: 1200, FollowUpKind: DragonRobeFollowUpKind.SummonStay);
        }

        if (action is "ride" or "mount" or "transform" or "骑乘" or "/骑乘")
        {
            if (Phase != SessionPhase.Town)
                return new DragonRobeActionOutcome(false, "神兽骑乘/变形仅可在城镇中使用。",
                    character, SelectionEpoch, Phase, false, false, false);

            bool ridingNow = character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId } existing && existing.Active(nowMs);
            if (ridingNow)
            {
                pendingDisguise = null;
                Selected = character with
                {
                    Disguise = null,
                    DragonRobe = visual with
                    {
                        SummonActive = false,
                        TownEffectPhase = DragonRobeTownEffectPhase.TransformCancel,
                        TownEffectToken = nextToken
                    }
                };
                string setTitle = profile?.DisplayName ?? "神器龙袍";
                return new DragonRobeActionOutcome(true, $"已解除【{setTitle}】城镇骑乘/变形形态。",
                    Selected, SelectionEpoch, Phase, true, true, true,
                    EffectToken: nextToken, FollowUpDelayMs: 0, FollowUpKind: DragonRobeFollowUpKind.None);
            }
            if (profile is null)
            {
                return new DragonRobeActionOutcome(false, "请先穿齐完整 8 件同职业同系列神器龙袍（或神器克隆）后再开启骑乘/变身。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            pendingDisguise = null;
            // t=0 立即切换神兽骑乘/变身状态；由客户端原生 version.dll 挂钩派发全职业 transition[0] 特效（不取消、无紫烟）
            Selected = character with
            {
                Disguise = new(Guid.NewGuid(), 2, profile.MonsterId, DragonRobeCatalog.DragonRideSourceItemId,
                    checked(nowMs + 24L * 3600 * 1000)),
                DragonRobe = visual with
                {
                    SummonActive = false,
                    TownEffectPhase = DragonRobeTownEffectPhase.None,
                    TownEffectToken = nextToken
                }
            };
            return new DragonRobeActionOutcome(true,
                $"已切换【{profile.DisplayName}（{profile.Period}期）】城镇骑乘/变身形态。",
                Selected, SelectionEpoch, Phase, true, true, true,
                EffectToken: nextToken, FollowUpDelayMs: 0, FollowUpKind: DragonRobeFollowUpKind.None);
        }

        if (action is "town_battle" or "battle" or "form" or "变身" or "/变身")
        {
            if (profile is null)
            {
                return new DragonRobeActionOutcome(false, "请先穿齐完整 8 件同职业同系列神器龙袍（或神器克隆）后再切换战斗形态。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            if (Phase == SessionPhase.Dungeon)
            {
                var nextDungeon = visual with { DungeonAutoBattle = !visual.DungeonAutoBattle };
                Selected = character with { DragonRobe = nextDungeon };
                return new DragonRobeActionOutcome(true,
                    nextDungeon.DungeonAutoBattle
                        ? $"副本内已切换为【{profile.DisplayName}(战斗)】全套外观。"
                        : $"副本内已切回【{profile.DisplayName}】常规外观。",
                    Selected, SelectionEpoch, Phase, true, true, false);
            }
            if (Phase != SessionPhase.Town)
            {
                return new DragonRobeActionOutcome(false, "当前场景暂不支持切换龙袍形态。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            bool nextTown = !visual.TownBattleForm;
            bool wasRiding = character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId };
            Selected = character with
            {
                Disguise = (nextTown && wasRiding) ? null : character.Disguise,
                DragonRobe = visual with
                {
                    TownBattleForm = nextTown,
                    TownEffectPhase = visual.SummonActive ? DragonRobeTownEffectPhase.SummonStay : DragonRobeTownEffectPhase.None,
                    TownEffectToken = nextToken
                }
            };
            return new DragonRobeActionOutcome(true,
                nextTown
                    ? $"已切换为【{profile.DisplayName}(战斗)】城镇全套战斗外观（同屏玩家均可见）。"
                    : $"已切回【{profile.DisplayName}】城镇常规外观。",
                Selected, SelectionEpoch, Phase, true, true, nextTown && wasRiding);
        }

        if (action is "dungeon_battle" or "dungeon" or "副本变身" or "/副本变身")
        {
            var next = visual with { DungeonAutoBattle = !visual.DungeonAutoBattle };
            Selected = character with { DragonRobe = next };
            bool inDungeon = Phase == SessionPhase.Dungeon && profile is not null;
            return new DragonRobeActionOutcome(true,
                next.DungeonAutoBattle
                    ? "已开启「进图自动变身(战斗)形态」（进入地下城自动展示龙袍战斗外观，回城自动还原）。"
                    : "已关闭「进图自动变身(战斗)形态」（进图保持常规龙袍外观）。",
                Selected, SelectionEpoch, Phase, inDungeon, inDungeon, false);
        }

        return new DragonRobeActionOutcome(false, "未知龙袍指令，可用：/召唤、/骑乘（Alt+2）、/变身（Alt+1）、/副本变身（Alt+3）、/龙袍。",
            character, SelectionEpoch, Phase, false, false, false);
    });

    public DragonRobeActionOutcome? CommitDragonRobeFollowUp(
        long expectedEpoch,
        ulong expectedToken,
        DragonRobeFollowUpKind kind,
        long nowMs) => owner.Execute(() =>
    {
        if (!Ready || SelectionEpoch != expectedEpoch || Phase != SessionPhase.Town || Selected is not { } character)
            return null;
        if (character.DragonRobe is not { } visual || visual.TownEffectToken != expectedToken)
            return null;

        switch (kind)
        {
            case DragonRobeFollowUpKind.SummonStay:
                if (!visual.SummonActive || DragonRobeCatalog.Detect(character) is null)
                    return null;
                Selected = character with
                {
                    DragonRobe = visual with { TownEffectPhase = DragonRobeTownEffectPhase.SummonStay }
                };
                return new DragonRobeActionOutcome(true, "", Selected, SelectionEpoch, Phase,
                    NeedsActorRefresh: true, NeedsPlayerRefresh: true, NeedsDisguiseTimerRefresh: false);

            case DragonRobeFollowUpKind.ApplyRideDisguise:
                if (DragonRobeCatalog.Detect(character) is not { } profile)
                    return null;
                pendingDisguise = null;
                Selected = character with
                {
                    Disguise = new(Guid.NewGuid(), 2, profile.MonsterId, DragonRobeCatalog.DragonRideSourceItemId,
                        checked(nowMs + 24L * 3600 * 1000))
                };
                return new DragonRobeActionOutcome(true, "", Selected, SelectionEpoch, Phase,
                    NeedsActorRefresh: true, NeedsPlayerRefresh: false, NeedsDisguiseTimerRefresh: true);

            case DragonRobeFollowUpKind.ClearPhase:
            case DragonRobeFollowUpKind.ClearRidePhase:
                Selected = character with
                {
                    DragonRobe = visual with { TownEffectPhase = DragonRobeTownEffectPhase.None }
                };
                return new DragonRobeActionOutcome(true, "", Selected, SelectionEpoch, Phase,
                    NeedsActorRefresh: true, NeedsPlayerRefresh: true, NeedsDisguiseTimerRefresh: false);

            default:
                return null;
        }
    });

    public bool CanPublishDragonRobe(DragonRobeActionOutcome outcome) => owner.Execute(() =>
        Ready && SelectionEpoch == outcome.Epoch && Phase == outcome.Phase &&
        outcome.Character is not null && ReferenceEquals(Selected, outcome.Character));
}
