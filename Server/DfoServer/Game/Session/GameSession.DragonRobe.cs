using DfoServer.Game.Characters;

namespace DfoServer.Game.Session;

internal sealed record DragonRobeActionOutcome(
    bool Accepted,
    string Message,
    Character? Character,
    long Epoch,
    SessionPhase Phase,
    bool NeedsActorRefresh,
    bool NeedsPlayerRefresh,
    bool NeedsDisguiseTimerRefresh);

internal sealed partial class GameSession
{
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

        if (action is "status" or "info" or "龙袍" or "/龙袍")
        {
            if (profile is null)
            {
                return new DragonRobeActionOutcome(true,
                    "未检测到完整 8 件神器龙袍（穿齐同职业同系列 8 件龙袍或神器克隆后自动激活城镇神兽伴随与移动足迹；支持 Alt+1 / /变身、Alt+2 / /骑乘、Alt+3 / /副本变身）。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            bool ridingNow = character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId } d && d.Active(nowMs);
            string msg = $"当前龙袍：{profile.DisplayName}（{profile.Period}期）｜城镇神兽伴随与足迹：已激活｜城镇骑乘/变形：{(ridingNow ? "已开启" : "未开启")}（Alt+2 或 /骑乘）｜城镇战斗形态：{(visual.TownBattleForm ? "已开启" : "常规形态")}（Alt+1 或 /变身）｜副本自动战斗形态：{(visual.DungeonAutoBattle ? "已开启" : "已关闭")}（Alt+3 或 /副本变身）";
            return new DragonRobeActionOutcome(true, msg, character, SelectionEpoch, Phase, false, false, false);
        }

        if (action is "ride" or "mount" or "骑乘" or "/骑乘")
        {
            if (Phase != SessionPhase.Town)
                return new DragonRobeActionOutcome(false, "神兽骑乘/变形仅可在城镇中使用。",
                    character, SelectionEpoch, Phase, false, false, false);

            bool ridingNow = character.Disguise is { SourceItemId: DragonRobeCatalog.DragonRideSourceItemId } existing && existing.Active(nowMs);
            if (ridingNow)
            {
                pendingDisguise = null;
                Selected = character with { Disguise = null };
                string setTitle = profile?.DisplayName ?? "神器龙袍";
                return new DragonRobeActionOutcome(true, $"已解除【{setTitle}】城镇骑乘/变形形态。",
                    Selected, SelectionEpoch, Phase, true, false, true);
            }
            if (profile is null)
            {
                return new DragonRobeActionOutcome(false, "请先穿齐完整 8 件同职业同系列神器龙袍（或神器克隆）后再召唤骑乘/变形。",
                    character, SelectionEpoch, Phase, false, false, false);
            }
            pendingDisguise = null;
            // 若原本处于城镇战斗形态，切换骑乘时保留城镇形态偏好但以城镇变身模型优先展示
            Selected = character with
            {
                Disguise = new(Guid.NewGuid(), 2, profile.MonsterId, DragonRobeCatalog.DragonRideSourceItemId,
                    checked(nowMs + 24L * 3600 * 1000))
            };
            return new DragonRobeActionOutcome(true,
                $"已切换【{profile.DisplayName}（{profile.Period}期）】城镇神兽骑乘/变形形态（同屏玩家均可见，再次按 Alt+2 或 /骑乘 解除）。",
                Selected, SelectionEpoch, Phase, true, false, true);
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
                DragonRobe = visual with { TownBattleForm = nextTown }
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

        return new DragonRobeActionOutcome(false, "未知龙袍指令，可用：/龙袍、/骑乘（Alt+2）、/变身（Alt+1）、/副本变身（Alt+3）。",
            character, SelectionEpoch, Phase, false, false, false);
    });

    public bool CanPublishDragonRobe(DragonRobeActionOutcome outcome) => owner.Execute(() =>
        Ready && SelectionEpoch == outcome.Epoch && Phase == outcome.Phase &&
        outcome.Character is not null && ReferenceEquals(Selected, outcome.Character));
}
