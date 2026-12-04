using DfoServer.Game.Characters;
using DfoServer.Game.Session;
using DfoServer.Infrastructure;
using DfoServer.Network.Builders;
using DfoServer.Network.Projection.Inventory;
using DfoServer.Network.Protocol;

namespace DfoServer.Network.Projection;

// 龙袍 1~4 期运行时投影：统一承载城镇交互按钮、聊天指令（/召唤、/骑乘、/变身、/副本变身、/龙袍）与多阶段原生特效衔接。
internal static class DragonRobeProjection
{
    public static async Task<DragonRobeCommandResult> ExecuteAsync(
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

        await PublishOutcomeAsync(context, town, inventory, disguise, outcome, time);

        if (outcome.Accepted && outcome.FollowUpKind != DragonRobeFollowUpKind.None && outcome.FollowUpDelayMs > 0)
        {
            _ = RunFollowUpAsync(context, town, inventory, disguise, log, outcome, time);
        }

        // 不弹任何模态提示框（AAS_TIPS），仅写诊断日志并返回实时状态供 HUD 按钮刷新
        log.Write("dragon_robe_action", new
        {
            Connection = context.Id,
            Action = action,
            outcome.Accepted,
            Character = outcome.Character?.Id ?? 0,
            Phase = outcome.Phase.ToString()
        });

        var status = context.Session.ReadDragonRobeStatus(time.GetUtcNow().ToUnixTimeMilliseconds());
        return new DragonRobeCommandResult(outcome.Accepted, outcome.Message, status);
    }

    private static async Task PublishOutcomeAsync(
        GameConnectionContext context,
        TownProjection town,
        InventoryProjection? inventory,
        ConsumableDisguiseProjection? disguise,
        DragonRobeActionOutcome outcome,
        TimeProvider time)
    {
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
    }

    private static async Task RunFollowUpAsync(
        GameConnectionContext context,
        TownProjection town,
        InventoryProjection? inventory,
        ConsumableDisguiseProjection? disguise,
        ServerLog log,
        DragonRobeActionOutcome initial,
        TimeProvider time)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(initial.FollowUpDelayMs), time, context.Stop);
            DragonRobeActionOutcome? nextOutcome;
            await context.CommandGate.WaitAsync(context.Stop);
            try
            {
                nextOutcome = context.Session.CommitDragonRobeFollowUp(
                    initial.Epoch, initial.EffectToken, initial.FollowUpKind,
                    time.GetUtcNow().ToUnixTimeMilliseconds());
                if (nextOutcome is not null)
                    await PublishOutcomeAsync(context, town, inventory, disguise, nextOutcome, time);
            }
            finally
            {
                context.CommandGate.Release();
            }

            if (nextOutcome is not null &&
                initial.FollowUpKind == DragonRobeFollowUpKind.ApplyRideDisguise &&
                initial.SecondDelayMs > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(initial.SecondDelayMs), time, context.Stop);
                await context.CommandGate.WaitAsync(context.Stop);
                try
                {
                    var clearOutcome = context.Session.CommitDragonRobeFollowUp(
                        initial.Epoch, initial.EffectToken, DragonRobeFollowUpKind.ClearRidePhase,
                        time.GetUtcNow().ToUnixTimeMilliseconds());
                    if (clearOutcome is not null)
                        await PublishOutcomeAsync(context, town, inventory, disguise, clearOutcome, time);
                }
                finally
                {
                    context.CommandGate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (context.Stop.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Write("dragon_robe_followup_failed", new { Connection = context.Id, Error = ex.Message });
        }
    }

    public static bool IsDragonRobeChatCommand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim();
        return t is "/召唤" or "/summon" or "/骑乘" or "/变身" or "/副本变身" or "/龙袍" or "/ride" or "/battle" or "/dragon";
    }
}
