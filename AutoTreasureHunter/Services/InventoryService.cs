using AutoTreasureHunter.Data;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace AutoTreasureHunter.Services;

public enum SelfRepairResult
{
    InProgress,
    Unavailable,
    Failed,
}

public sealed unsafe class InventoryService
{
    public static readonly InventoryType[] MainBagContainers =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
    ];

    public static readonly InventoryType[] SaddlebagContainers =
    [
        InventoryType.SaddleBag1,
        InventoryType.SaddleBag2,
        InventoryType.PremiumSaddleBag1,
        InventoryType.PremiumSaddleBag2,
    ];

    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    public InventoryService()
        : this(Svc.Condition, Svc.Log)
    {
    }

    public InventoryService(ICondition condition, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(log);
        _condition = condition;
        _log = log;
    }

    public int GetEmptyMainBagSlots()
    {
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                return 0;
            }

            return (int)manager->GetEmptySlotsInBag();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "GetEmptyMainBagSlots failed.");
            return 0;
        }
    }

    public int CountInMainBag(uint itemId) => CountItemsInContainers(MainBagContainers, itemId);

    public int CountInSaddlebag(uint itemId) => CountItemsInContainers(SaddlebagContainers, itemId);

    public (InventoryType Container, ushort Slot)? FindItemSlot(InventoryType[] containers, uint itemId)
    {
        if (containers == null || containers.Length == 0 || itemId == 0)
        {
            return null;
        }

        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                return null;
            }

            foreach (var containerType in containers)
            {
                var container = manager->GetInventoryContainer(containerType);
                if (container == null || !container->IsLoaded || container->Size <= 0)
                {
                    continue;
                }

                for (var i = 0; i < container->Size; i++)
                {
                    var slot = container->GetInventorySlot(i);
                    if (slot == null || slot->ItemId == 0)
                    {
                        continue;
                    }

                    if (slot->GetBaseItemId() == itemId || slot->ItemId == itemId)
                    {
                        return (containerType, (ushort)i);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"FindItemSlot failed for ItemId={itemId}.");
        }

        return null;
    }

    public (InventoryType Container, ushort Slot)? FindFirstEmptyMainBagSlot() =>
        FindFirstEmptySlot(MainBagContainers);

    public (InventoryType Container, ushort Slot)? FindFirstEmptySaddlebagSlot() =>
        FindFirstEmptySlot(SaddlebagContainers);

    /// <summary>
    /// DEPRECATED: Never call <c>InventoryManager.MoveItemSlot</c> directly across Saddlebag containers.
    /// Direct <c>MoveItemSlot</c> mutates client memory without completing server saddlebag transfer for Unique maps,
    /// causing market board purchases to fail with transaction errors.
    /// Use <see cref="GameInteractionService.TryMoveItemBetweenBagAndSaddlebagViaContext"/> instead.
    /// </summary>
    [Obsolete("Do not use MoveItemSlot across Saddlebag containers; use GameInteractionService.TryMoveItemBetweenBagAndSaddlebagViaContext.")]
    public bool TryMoveFromSaddlebagToMainBag(uint itemId)
    {
        _log.Warning($"Blocked deprecated direct MoveItemSlot (Saddlebag -> MainBag) for ItemId={itemId}; use context menu sync instead.");
        return false;
    }

    /// <summary>
    /// DEPRECATED: Never call <c>InventoryManager.MoveItemSlot</c> directly across Saddlebag containers.
    /// Direct <c>MoveItemSlot</c> mutates client memory without completing server saddlebag transfer for Unique maps,
    /// causing market board purchases to fail with transaction errors.
    /// Use <see cref="GameInteractionService.TryMoveItemBetweenBagAndSaddlebagViaContext"/> instead.
    /// </summary>
    [Obsolete("Do not use MoveItemSlot across Saddlebag containers; use GameInteractionService.TryMoveItemBetweenBagAndSaddlebagViaContext.")]
    public bool TryMoveFromMainBagToSaddlebag(uint itemId)
    {
        _log.Warning($"Blocked deprecated direct MoveItemSlot (MainBag -> Saddlebag) for ItemId={itemId}; use context menu sync instead.");
        return false;
    }

    public int GetLowestEquippedDurabilityPercent()
    {
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                return 100;
            }

            var container = manager->GetInventoryContainer(InventoryType.EquippedItems);
            if (container == null || !container->IsLoaded || container->Size <= 0)
            {
                return 100;
            }

            var lowest = 100;
            var hasAnyEquipped = false;

            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0)
                {
                    continue;
                }

                hasAnyEquipped = true;
                int pct = slot->GetConditionPercentage();
                if (pct < lowest)
                {
                    lowest = pct;
                }
            }

            return hasAnyEquipped ? lowest : 100;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "GetLowestEquippedDurabilityPercent failed.");
            return 100;
        }
    }

    public bool HasDarkMatter()
    {
        foreach (var darkMatterId in TreasureMapData.DarkMatterItemIds)
        {
            if (CountInMainBag(darkMatterId) > 0)
            {
                return true;
            }
        }

        return false;
    }

    public bool CanSelfRepair(int minDurabilityPercent)
    {
        if (_condition[ConditionFlag.InCombat] || _condition[ConditionFlag.Casting] || _condition[ConditionFlag.Casting87])
        {
            return false;
        }

        if (!HasDarkMatter())
        {
            return false;
        }

        return GetLowestEquippedDurabilityPercent() <= minDurabilityPercent;
    }

    public bool TriggerSelfRepair() => TriggerSelfRepairDetailed() == SelfRepairResult.InProgress;

    public SelfRepairResult TriggerSelfRepairDetailed()
    {
        try
        {
            if (_condition[ConditionFlag.InCombat])
            {
                return SelfRepairResult.Failed;
            }

            if (GenericHelpers.TryGetAddonByName<AddonSelectYesno>("SelectYesno", out var yesnoAddon) &&
                yesnoAddon != null &&
                GenericHelpers.IsAddonReady(&yesnoAddon->AtkUnitBase))
            {
                Callback.Fire(&yesnoAddon->AtkUnitBase, true, 0);
                return SelfRepairResult.InProgress;
            }

            if (GenericHelpers.TryGetAddonByName<AddonRepair>("Repair", out var repairAddon) &&
                repairAddon != null &&
                GenericHelpers.IsAddonReady(&repairAddon->AtkUnitBase))
            {
                if (repairAddon->RepairAllButton != null && !repairAddon->RepairAllButton->IsEnabled)
                {
                    repairAddon->AtkUnitBase.Close(true);
                    return SelfRepairResult.Unavailable;
                }

                Callback.Fire(&repairAddon->AtkUnitBase, true, 0);
                return SelfRepairResult.InProgress;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return SelfRepairResult.Failed;
            }

            return actionManager->UseAction(ActionType.GeneralAction, TreasureMapData.RepairGeneralActionId)
                ? SelfRepairResult.InProgress
                : SelfRepairResult.Failed;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TriggerSelfRepair failed.");
            return SelfRepairResult.Failed;
        }
    }

    public bool HasGysahlGreens() => CountInMainBag(TreasureMapData.GysahlGreensItemId) > 0;

    public bool IsSaddlebagLoaded()
    {
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                return false;
            }

            var sb1 = manager->GetInventoryContainer(InventoryType.SaddleBag1);
            return sb1 != null && sb1->IsLoaded;
        }
        catch
        {
            return false;
        }
    }

    private int CountItemsInContainers(ReadOnlySpan<InventoryType> containers, uint itemId)
    {
        if (itemId == 0)
        {
            return 0;
        }

        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                return 0;
            }

            var total = 0;
            foreach (var containerType in containers)
            {
                var container = manager->GetInventoryContainer(containerType);
                if (container == null || !container->IsLoaded || container->Size <= 0)
                {
                    continue;
                }

                for (var i = 0; i < container->Size; i++)
                {
                    var slot = container->GetInventorySlot(i);
                    if (slot == null || slot->ItemId == 0)
                    {
                        continue;
                    }

                    if (slot->GetBaseItemId() == itemId || slot->ItemId == itemId)
                    {
                        total += (int)slot->GetQuantity();
                    }
                }
            }

            return total;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"CountItemsInContainers failed for ItemId={itemId}.");
            return 0;
        }
    }

    private (InventoryType Container, ushort Slot)? FindFirstEmptySlot(ReadOnlySpan<InventoryType> containers)
    {
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                return null;
            }

            foreach (var containerType in containers)
            {
                var container = manager->GetInventoryContainer(containerType);
                if (container == null || !container->IsLoaded || container->Size <= 0)
                {
                    continue;
                }

                for (var i = 0; i < container->Size; i++)
                {
                    var slot = container->GetInventorySlot(i);
                    if (slot != null && slot->ItemId == 0)
                    {
                        return (containerType, (ushort)i);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindFirstEmptySlot failed.");
        }

        return null;
    }
}
