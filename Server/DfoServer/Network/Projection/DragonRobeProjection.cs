using DfoServer.Game.Characters;
using DfoServer.Game.Session;
using DfoServer.Infrastructure;
using DfoServer.Network.Builders;
using DfoServer.Network.Projection.Inventory;
using DfoServer.Network.Protocol;

namespace DfoServer.Network.Projection;

// 龙袍 1~4 期运行时投影：统一承载聊天指令（/骑乘、/变身、/副本变身、/龙袍）与零注入登录器热键（Alt+1/2/3）的在线刷新与广播。
internal static class DragonRobeProjection
{
    public static async Task<string> ExecuteAsync(
        GameConnectionContext context,
        TownProjection town,
        InventoryProjection? inventory,
        ConsumableDisguiseProjection? disguise,
        ServerLog log,
        string action,
        TimeProvider? clock = null)
    {
        var time = clock ?? TimeProvider.System;
        var outcome = context.Session.ExecuteDragonRobeAction(action, time.GetUtcNow().ToUnixTimeMilliseconds());
        bool Guard() => !context.Stop.IsCancellationRequested && context.Session.CanPublishDragonRobe(outcome);

        if (outcome.Accepted && outcome.Character is { } character)
        {
            if (outcome.NeedsPlayerRefresh && inventory is not null)
            {
                await inventory.RefreshCharacterAsync(context, character, "dragon_robe_form", Guard);
            }
            else if (outcome.NeedsActorRefresh)
            {
                var skillChar = context.Session.ReadSkillCharacter(character);
                var pvpGrade = context.Session.ReadPvpGrade(character);
                var advName = context.Session.ReadAdventureName();
                var scene = outcome.Phase is SessionPhase.Dungeon or SessionPhase.Settlement
                    ? ActorSceneState.Dungeon : ActorSceneState.Town;
                await context.Notify(NotiPacketType.USERINFO,
                    TownPackets.Actor(skillChar, pvpGrade, context.Channel, time.GetUtcNow().ToUnixTimeSeconds(),
                        adventureName: advName, sceneState: scene,
                        premiumPcRoom: context.Session.PremiumPcRoom,
                        returningAdventurerType: context.Session.ReturningAdventurerType,
                        marriage: context.MarriageAppearance),
                    "dragon_robe_actor", Guard);
                if (outcome.Phase == SessionPhase.Town)
                {
                    context.Owner.Execute(() =>
                    {
                        if (Guard()) town.Refresh(context, adventureName: advName, pvpGrade: pvpGrade);
                        return true;
                    });
                }
            }
            if (outcome.NeedsDisguiseTimerRefresh && disguise is not null)
                await disguise.RefreshAsync();
        }

        if (!string.IsNullOrWhiteSpace(outcome.Message))
        {
            var toast = ServerNoticePackets.Build("神器龙袍", outcome.Message, out _);
            await context.Notify(NotiPacketType.AAS_TIPS, toast, "dragon_robe_notice");
        }
        log.Write("dragon_robe_action", new
        {
            Connection = context.Id,
            Action = action,
            outcome.Accepted,
            Character = outcome.Character?.Id ?? 0,
            Phase = outcome.Phase.ToString()
        });
        return outcome.Message;
    }

    public static bool IsDragonRobeChatCommand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim();
        return t is "/骑乘" or "/变身" or "/副本变身" or "/龙袍" or "/ride" or "/battle" or "/dragon";
    }
}
