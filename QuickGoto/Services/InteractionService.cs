using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using QuickGoto.Data;
using CsGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace QuickGoto.Services;

public sealed record CapturedWaypointData(
    string Name,
    WaypointTargetType TargetType,
    uint TerritoryTypeId,
    uint MapId,
    string ZoneName,
    Vector3 WorldPosition,
    float MapX,
    float MapY,
    string TargetObjectName,
    uint TargetDataId,
    int HousingWard = 0,
    bool HousingSubdivision = false);

public sealed unsafe class InteractionService
{
    private const uint MountRouletteGeneralActionId = 9;
    private const uint FlyingMountRouletteGeneralActionId = 24;
    private const uint DismountGeneralActionId = 23;

    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly ITargetManager _targetManager;
    private readonly ICondition _condition;
    private readonly IKeyState _keyState;
    private readonly IPluginLog _log;

    public InteractionService()
        : this(Svc.ClientState, Svc.Objects, Svc.Targets, Svc.Condition, Svc.KeyState, Svc.Log)
    {
    }

    public InteractionService(
        IClientState clientState,
        IObjectTable objectTable,
        ITargetManager targetManager,
        ICondition condition,
        IPluginLog log)
        : this(clientState, objectTable, targetManager, condition, Svc.KeyState, log)
    {
    }

    public InteractionService(
        IClientState clientState,
        IObjectTable objectTable,
        ITargetManager targetManager,
        ICondition condition,
        IKeyState keyState,
        IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(clientState);
        ArgumentNullException.ThrowIfNull(objectTable);
        ArgumentNullException.ThrowIfNull(targetManager);
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(keyState);
        ArgumentNullException.ThrowIfNull(log);

        _clientState = clientState;
        _objectTable = objectTable;
        _targetManager = targetManager;
        _condition = condition;
        _keyState = keyState;
        _log = log;
    }

    public Vector3 GetPlayerPosition() => _objectTable.LocalPlayer?.Position ?? Vector3.Zero;

    public uint GetCurrentTerritoryId() => _clientState.TerritoryType;

    public bool IsPlayerAvailable() => _objectTable.LocalPlayer != null && _objectTable.LocalPlayer.IsValid();

    public bool IsInCombat() => _condition[ConditionFlag.InCombat];

    public bool IsMounted() => _condition[ConditionFlag.Mounted] || _condition[ConditionFlag.RidingPillion];

    public bool IsInFlight() => _condition[ConditionFlag.InFlight];

    public unsafe bool CanFlyInCurrentTerritory()
    {
        try
        {
            var terr = _clientState.TerritoryType;
            if (terr == 0 || ZoneResolver.IsResidentialTerritory(terr) || terr is 886 or 1278 or 915)
            {
                return false;
            }

            var ps = PlayerState.Instance();
            return ps != null && ps->CanFly;
        }
        catch
        {
            return false;
        }
    }

    public bool IsBetweenAreas() => _condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51];

    public bool IsCasting() => _condition[ConditionFlag.Casting] || _condition[ConditionFlag.Casting87];

    public unsafe bool HasActiveTeleportRequest()
    {
        try
        {
            var telepo = Telepo.Instance();
            return telepo != null && telepo->ActiveTeleportRequest;
        }
        catch
        {
            return false;
        }
    }

    public bool IsOccupied() =>
        _condition[ConditionFlag.OccupiedInEvent] ||
        _condition[ConditionFlag.Occupied33] ||
        _condition[ConditionFlag.Occupied39] ||
        _condition[ConditionFlag.OccupiedInQuestEvent] ||
        _condition[ConditionFlag.OccupiedInCutSceneEvent] ||
        _condition[ConditionFlag.WatchingCutscene] ||
        _condition[ConditionFlag.WatchingCutscene78];

    public int GetCurrentHousingWard()
    {
        try
        {
            var h = HousingManager.Instance();
            if (h == null)
            {
                return 0;
            }

            var w = h->GetCurrentWard();
            return w is >= 0 and < 30 ? w + 1 : 0;
        }
        catch
        {
            return 0;
        }
    }

    public bool IsInHousingSubdivision()
    {
        try
        {
            var h = HousingManager.Instance();
            if (h == null)
            {
                return false;
            }

            return h->GetCurrentDivision() == 2;
        }
        catch
        {
            return false;
        }
    }

    public bool IsManualMovementInputActive()
    {
        try
        {
            var io = ImGui.GetIO();
            if (io.WantTextInput)
            {
                return false;
            }

            var rm = RaptureAtkModule.Instance();
            if (rm != null && rm->AtkModule.IsTextInputActive())
            {
                return false;
            }

            if (_keyState[VirtualKey.W] ||
                _keyState[VirtualKey.A] ||
                _keyState[VirtualKey.S] ||
                _keyState[VirtualKey.D] ||
                _keyState[VirtualKey.Q] ||
                _keyState[VirtualKey.E] ||
                _keyState[VirtualKey.UP] ||
                _keyState[VirtualKey.DOWN] ||
                _keyState[VirtualKey.LEFT] ||
                _keyState[VirtualKey.RIGHT] ||
                _keyState[VirtualKey.SPACE])
            {
                return true;
            }

            if (!io.WantCaptureMouse && _keyState[VirtualKey.LBUTTON] && _keyState[VirtualKey.RBUTTON])
            {
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public bool TryCaptureCurrentTarget(ZoneResolver resolver, out CapturedWaypointData? data, out string error)
    {
        data = null;
        error = string.Empty;

        try
        {
            var localPlayer = _objectTable.LocalPlayer;
            if (localPlayer == null || !localPlayer.IsValid())
            {
                error = "当前角色尚未加载完成。";
                return false;
            }

            var target = _targetManager.Target;
            if (target == null || !target.IsValid())
            {
                error = "请先在游戏内选中一个 NPC 或可交互物体。";
                return false;
            }

            if (target.GameObjectId == localPlayer.GameObjectId)
            {
                error = "不能收藏角色自身，请选中目标 NPC 或物体。";
                return false;
            }

            var name = target.Name.TextValue?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(name))
            {
                name = $"目标#{target.BaseId}";
            }

            var territoryId = _clientState.TerritoryType;
            var zone = resolver.GetCurrentZoneInfo(territoryId);
            var pos = target.Position;
            var (mapX, mapY) = zone != null
                ? ZoneResolver.WorldToMapCoords(pos.X, pos.Z, zone.SizeFactor, zone.OffsetX, zone.OffsetY)
                : (0f, 0f);

            var targetType = target is IPlayerCharacter
                ? WaypointTargetType.Coordinate
                : WaypointTargetType.NpcOrObject;
            var ward = ZoneResolver.IsResidentialTerritory(territoryId) ? GetCurrentHousingWard() : 0;
            var sub = ward > 0 && IsInHousingSubdivision();

            data = new CapturedWaypointData(
                Name: name,
                TargetType: targetType,
                TerritoryTypeId: territoryId,
                MapId: zone?.MapId ?? 0,
                ZoneName: zone?.ZoneName ?? resolver.GetZoneName(territoryId),
                WorldPosition: pos,
                MapX: mapX,
                MapY: mapY,
                TargetObjectName: target.Name.TextValue?.Trim() ?? string.Empty,
                TargetDataId: target.BaseId,
                HousingWard: ward,
                HousingSubdivision: sub);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryCaptureCurrentTarget failed.");
            error = $"采集当前目标失败：{ex.Message}";
            return false;
        }
    }

    public bool TryCapturePlayerPosition(ZoneResolver resolver, out CapturedWaypointData? data, out string error)
    {
        data = null;
        error = string.Empty;

        try
        {
            var localPlayer = _objectTable.LocalPlayer;
            if (localPlayer == null || !localPlayer.IsValid())
            {
                error = "当前角色尚未加载完成。";
                return false;
            }

            var territoryId = _clientState.TerritoryType;
            var zone = resolver.GetCurrentZoneInfo(territoryId);
            var pos = localPlayer.Position;
            var (mapX, mapY) = zone != null
                ? ZoneResolver.WorldToMapCoords(pos.X, pos.Z, zone.SizeFactor, zone.OffsetX, zone.OffsetY)
                : (0f, 0f);
            var zoneName = zone?.ZoneName ?? resolver.GetZoneName(territoryId);
            var ward = ZoneResolver.IsResidentialTerritory(territoryId) ? GetCurrentHousingWard() : 0;
            var sub = ward > 0 && IsInHousingSubdivision();
            var formattedZone = ZoneResolver.FormatZoneWithWard(zoneName, territoryId, ward, sub);

            data = new CapturedWaypointData(
                Name: $"{formattedZone} ({mapX:F1}, {mapY:F1})",
                TargetType: WaypointTargetType.Coordinate,
                TerritoryTypeId: territoryId,
                MapId: zone?.MapId ?? 0,
                ZoneName: zoneName,
                WorldPosition: pos,
                MapX: mapX,
                MapY: mapY,
                TargetObjectName: string.Empty,
                TargetDataId: 0,
                HousingWard: ward,
                HousingSubdivision: sub);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryCapturePlayerPosition failed.");
            error = $"采集当前位置失败：{ex.Message}";
            return false;
        }
    }

    public IGameObject? FindTargetNearDestination(WaypointEntry entry, float searchRadius = 18f)
    {
        var anchor = new Vector3(entry.WorldX, entry.WorldY, entry.WorldZ);
        IGameObject? bestByDataId = null;
        var bestDataIdDist = float.MaxValue;
        IGameObject? bestByName = null;
        var bestNameDist = float.MaxValue;

        try
        {
            var localId = _objectTable.LocalPlayer?.GameObjectId ?? 0;
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable || obj.GameObjectId == localId)
                {
                    continue;
                }

                if (obj.ObjectKind is ObjectKind.None or ObjectKind.Mount or ObjectKind.Companion)
                {
                    continue;
                }

                var dist = entry.HasExactWorldY
                    ? Vector3.Distance(obj.Position, anchor)
                    : Vector2.Distance(new Vector2(obj.Position.X, obj.Position.Z), new Vector2(anchor.X, anchor.Z));
                if (dist > searchRadius)
                {
                    continue;
                }

                if (entry.TargetDataId != 0 && obj.BaseId == entry.TargetDataId)
                {
                    if (dist < bestDataIdDist)
                    {
                        bestDataIdDist = dist;
                        bestByDataId = obj;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(entry.TargetObjectName))
                {
                    var objName = obj.Name.TextValue?.Trim();
                    if (string.Equals(objName, entry.TargetObjectName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        dist < bestNameDist)
                    {
                        bestNameDist = dist;
                        bestByName = obj;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"FindTargetNearDestination failed for '{entry.Name}'.");
        }

        return bestByDataId ?? bestByName;
    }

    public bool InteractWithObject(IGameObject? target)
    {
        if (target == null || !target.IsValid() || target.Address == nint.Zero)
        {
            return false;
        }

        try
        {
            _targetManager.Target = target;

            var targetSystem = TargetSystem.Instance();
            if (targetSystem == null)
            {
                return false;
            }

            var nativeObj = (CsGameObject*)target.Address;
            if (nativeObj == null)
            {
                return false;
            }

            _ = targetSystem->InteractWithObject(nativeObj, false);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"InteractWithObject failed for '{target.Name.TextValue}'.");
            return false;
        }
    }

    public bool Mount()
    {
        try
        {
            if (IsMounted())
            {
                return true;
            }

            if (IsInCombat() || IsCasting() || IsBetweenAreas() || IsOccupied())
            {
                return false;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return false;
            }

            if (actionManager->UseAction(ActionType.GeneralAction, MountRouletteGeneralActionId))
            {
                return true;
            }

            return actionManager->UseAction(ActionType.GeneralAction, FlyingMountRouletteGeneralActionId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Mount failed.");
            return false;
        }
    }

    public bool Dismount()
    {
        try
        {
            if (!IsMounted())
            {
                return true;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return false;
            }

            if (actionManager->UseAction(ActionType.GeneralAction, DismountGeneralActionId))
            {
                return true;
            }

            if (actionManager->UseAction(ActionType.GeneralAction, MountRouletteGeneralActionId))
            {
                return true;
            }

            return actionManager->UseAction(ActionType.GeneralAction, FlyingMountRouletteGeneralActionId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Dismount failed.");
            return false;
        }
    }
}
