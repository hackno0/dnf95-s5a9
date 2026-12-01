using DfoServer.Game.Characters;
using DfoServer.Game.Inventory.Models;
using DfoServer.Game.Settings;
using DfoServer.GameWorld.Items;

namespace DfoServer.Game.Inventory.Services;

internal sealed class InventoryAvatarSocketService(ItemCatalog items, AvatarPackageCatalog avatars, TimeProvider? clock = null,
    OpsRulesSettings? opsRules = null, GoldLimitCatalog? goldLimits = null, EpicPieceCatalog? pieces = null,
    Func<int, int>? random = null)
{
    internal const ushort Rejection = 4;

    public InventoryResult Open(Character character, AvatarSocketRequest request, out string? rejection)
    {
        rejection = "slot-or-resource";
        var source = character.Inventory.Find(request.Material);
        var target = character.Inventory.Find(request.Target);
        if (source is null || target is null) return InventoryResult.Reject(Rejection);
        try
        {
            if (opsRules?.Current.EmblemExtractor is { Enabled: true } extractor &&
                source.Core.ItemId == extractor.ExtractorItemId)
            {
                return PlanExtractRandomEmblem(character, request, source, target, out rejection);
            }
            return Plan(character, request, items.AvatarSocketOpener(source.Core.ItemId),
                items.Get(target.Core.ItemId), avatars.GetAvatar(target.Core.ItemId), out rejection, clock: clock);
        }
        catch (InvalidDataException)
        {
            rejection = "invalid-resource";
            return InventoryResult.Reject(Rejection);
        }
    }

    // 90 端定制：10009990 装扮徽章随机单枚提取器。
    // 原子扣 1 个提取器、随机清空 1 个已镶嵌槽（保留孔型与其余徽章）、并返还对应原徽章入包；无徽章或背包满整体回滚。
    InventoryResult PlanExtractRandomEmblem(Character character, AvatarSocketRequest request,
        InventoryItem source, InventoryItem target, out string? rejection)
    {
        rejection = "slot-or-instance";
        var nowOffset = (clock ?? TimeProvider.System).GetUtcNow();
        long now = nowOffset.ToUnixTimeSeconds();
        var before = character.Inventory;
        if (source is not { Uid: > 0, Core.IsStackable: true, Core.Count: > 0, Core.EquipmentLockId: 0 } || source.IsExpired(now) ||
            target is not { Uid: > 0, Core.Kind: ItemKind.Avatar, Core.EquipmentLockId: 0, Avatar: not null } ||
            target.Core.ItemId != request.TargetItemId || target.IsExpired(now) ||
            !ItemSlotBoundService.Allows(before, source.Position, source.Core.Kind) ||
            !ItemSlotBoundService.Allows(before, target.Position, ItemKind.Avatar))
            return InventoryResult.Reject(Rejection);

        var detail = target.Avatar;
        AvatarSocket[] sockets = [detail.Socket0, detail.Socket1, detail.Socket2, detail.Socket3, detail.Socket4];
        var occupied = new List<int>(5);
        for (int i = 0; i < sockets.Length; i++)
            if (sockets[i].Type > 0 && sockets[i].EmblemId > 0) occupied.Add(i);

        if (occupied.Count == 0)
        {
            rejection = "no-socketed-emblem";
            return InventoryResult.Reject(Rejection);
        }

        int chosenIndex = occupied[(random ?? Random.Shared.Next)(occupied.Count)];
        int emblemId = sockets[chosenIndex].EmblemId;
        sockets[chosenIndex] = sockets[chosenIndex] with { EmblemId = 0 };

        var paid = InventoryDeleteService.Plan(before, source.Position, source.Core.ItemId, 1);
        if (!paid.Accepted || paid.Plan is null) return InventoryResult.Reject(Rejection);

        var updatedAvatar = target with
        {
            Avatar = detail with
            {
                Socket0 = sockets[0], Socket1 = sockets[1], Socket2 = sockets[2], Socket3 = sockets[3], Socket4 = sockets[4]
            }
        };
        var afterConsume = paid.Plan.After with { Items = paid.Plan.After.Items.Replace(target, updatedAvatar) };
        if (goldLimits is null || pieces is null)
        {
            rejection = "extractor-unconfigured";
            return InventoryResult.Reject(Rejection);
        }
        var grant = InventoryRewardGrantService.TryGrantBatch(
            character with { Inventory = afterConsume },
            [new InventoryReward(emblemId, 1)],
            items, goldLimits, pieces, nowOffset);
        if (!grant.Accepted || grant.Plan is null)
        {
            rejection = "emblem-bag-full";
            return InventoryResult.Reject(grant.Error == 0 ? Rejection : grant.Error);
        }

        var finalInventory = grant.Plan.After;
        finalInventory.Validate();
        rejection = null;
        return AvatarPresetService.SyncActive(new(true, 0,
            new(before, finalInventory, "avatar_emblem_extract", new(character, null, clock))));
    }

    internal static InventoryResult Plan(Character character, AvatarSocketRequest request,
        AvatarSocketOpenerDefinition? opener, ItemTemplate template, AvatarPackageItemDefinition avatar,
        out string? rejection, long? utcSeconds = null, TimeProvider? clock = null)
    {
        rejection = "slot-or-instance";
        long now = utcSeconds ?? (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
        var before = character.Inventory;
        var source = before.Find(request.Material);
        var target = before.Find(request.Target);
        if (source is not { Uid: > 0, Core.IsStackable: true, Core.Count: > 0, Core.EquipmentLockId: 0 } || source.IsExpired(now) ||
            target is not { Uid: > 0, Core.Kind: ItemKind.Avatar, Core.EquipmentLockId: 0, Avatar: not null } ||
            target.Core.ItemId != request.TargetItemId || target.IsExpired(now) ||
            !ItemSlotBoundService.Allows(before, source.Position, source.Core.Kind) ||
            !ItemSlotBoundService.Allows(before, target.Position, ItemKind.Avatar))
            return InventoryResult.Reject(Rejection);
        rejection = "source-qualification";
        if (opener is null || !InventoryAvatarPackageService.SourceEligible(character, source, opener.Item))
            return InventoryResult.Reject(Rejection);
        rejection = "target-qualification";
        if (template.Id != target.Core.ItemId || !opener.Allows(template))
            return InventoryResult.Reject(Rejection);
        var detail = target.Avatar;
        bool legacyTwoGreenRareTopOrBottom = template is { Grade: 3, EquipmentSlot: 2 or 3 } &&
            detail.Socket0.Type == 4 && detail.Socket1.Type == 4 &&
            detail.Socket2 == default && detail.Socket3 == default && detail.Socket4 == default;
        rejection = "already-open";
        // 任何现有孔位或徽章都不能被开孔器覆盖，重复请求也不能再次消费材料；仅历史缺白金孔的天空上衣/下装可补齐首槽白金孔并保留已镶嵌绿孔。
        if (!legacyTwoGreenRareTopOrBottom &&
            (detail.Socket0 != default || detail.Socket1 != default || detail.Socket2 != default ||
            detail.Socket3 != default || detail.Socket4 != default))
            return InventoryResult.Reject(Rejection);
        rejection = "socket-definition";
        if (avatar.PendingRule is not null || avatar.Types.IsDefaultOrEmpty)
            return InventoryResult.Reject(Rejection);
        var candidates = avatar.Types.Select(type => type.Sockets).Where(sockets => sockets != default).Distinct().ToArray();
        if (candidates.Length != 1) return InventoryResult.Reject(Rejection);
        var sockets = candidates[0];
        if (legacyTwoGreenRareTopOrBottom && sockets != new AvatarSocketTypes(16, 4, 4, 0, 0))
        {
            rejection = "already-open";
            return InventoryResult.Reject(Rejection);
        }
        var paid = InventoryDeleteService.Plan(before, source.Position, source.Core.ItemId, 1);
        if (!paid.Accepted) return paid;
        var changed = target with
        {
            Avatar = detail with
            {
                Socket0 = AvatarSocket.Empty(sockets.First),
                Socket1 = legacyTwoGreenRareTopOrBottom ? detail.Socket0 : AvatarSocket.Empty(sockets.Second),
                Socket2 = legacyTwoGreenRareTopOrBottom ? detail.Socket1 : AvatarSocket.Empty(sockets.Third),
                Socket3 = AvatarSocket.Empty(sockets.Fourth),
                Socket4 = AvatarSocket.Empty(sockets.Fifth)
            }
        };
        var after = paid.Plan!.After with { Items = paid.Plan.After.Items.Replace(target, changed) };
        after.Validate();
        long? expiry = source.ExpireTime > 0 ? source.ExpireTime : null;
        if (target.ExpireTime > 0 && (expiry is null || target.ExpireTime < expiry)) expiry = target.ExpireTime;
        rejection = null;
        return new(true, 0, new(before, after, "avatar_socket_open", new(character, expiry, clock)));
    }
}
