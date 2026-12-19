using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace AutoTreasureHunter.Services;

public sealed record GearsetInfo(int Id, string Name, byte ClassJobId, short ItemLevel);

public sealed unsafe class GearsetService
{
    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    public GearsetService()
        : this(Svc.Condition, Svc.Log)
    {
    }

    public GearsetService(ICondition condition, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(log);
        _condition = condition;
        _log = log;
    }

    public IReadOnlyList<GearsetInfo> GetValidGearsets()
    {
        var list = new List<GearsetInfo>();

        try
        {
            var module = RaptureGearsetModule.Instance();
            if (module == null)
            {
                return list;
            }

            var entries = module->Entries;
            for (var id = 0; id < entries.Length; id++)
            {
                if (!module->IsValidGearset(id))
                {
                    continue;
                }

                var entryPtr = module->GetGearset(id);
                if (entryPtr == null)
                {
                    continue;
                }

                var rawName = entryPtr->NameString;
                var displayName = string.IsNullOrWhiteSpace(rawName) ? $"套装 #{id + 1}" : rawName.Trim();
                list.Add(new GearsetInfo(id, displayName, entryPtr->ClassJob, entryPtr->ItemLevel));
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "GetValidGearsets failed.");
        }

        return list;
    }

    public int GetCurrentGearsetId()
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            return module != null ? module->CurrentGearsetIndex : -1;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "GetCurrentGearsetId failed.");
            return -1;
        }
    }

    public bool TryEquipGearset(int gearsetId)
    {
        if (gearsetId < 0)
        {
            return false;
        }

        try
        {
            if (_condition[ConditionFlag.InCombat] ||
                _condition[ConditionFlag.Casting] ||
                _condition[ConditionFlag.Casting87] ||
                _condition[ConditionFlag.Mounted] ||
                _condition[ConditionFlag.RidingPillion] ||
                _condition[ConditionFlag.BetweenAreas] ||
                _condition[ConditionFlag.BetweenAreas51])
            {
                _log.Debug($"Cannot equip gearset {gearsetId} right now due to blocking player conditions.");
                return false;
            }

            var module = RaptureGearsetModule.Instance();
            if (module == null || !module->IsValidGearset(gearsetId))
            {
                _log.Warning($"Gearset {gearsetId} is invalid or RaptureGearsetModule is unavailable.");
                return false;
            }

            if (module->CurrentGearsetIndex == gearsetId)
            {
                return true;
            }

            var rc = module->EquipGearset(gearsetId, 0);
            if (rc != 0)
            {
                _log.Warning($"EquipGearset({gearsetId}) returned non-zero code {rc}.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TryEquipGearset failed for gearsetId={gearsetId}.");
            return false;
        }
    }
}
