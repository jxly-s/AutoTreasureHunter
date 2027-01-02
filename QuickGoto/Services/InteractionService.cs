using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using QuickGoto.Data;
using QuickGoto.IPC;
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

    private static readonly Regex LotteryCnWardPlotRegex = new(
        @"第\s*(\d{1,2})\s*区\s*(?:(?:扩建区|扩展区)\s*)?(\d{1,2})\s*号",
        RegexOptions.Compiled);

    private static readonly Regex LotteryEnWardPlotRegex = new(
        @"Ward\s*(\d{1,2})\s*,?\s*Plot\s*(\d{1,2})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LotterySizeRegex = new(
        @"[\[【]([大中小SML])[\]】]",
        RegexOptions.Compiled);

    private static readonly Regex LotteryTicketRegex = new(
        @"号码凭证[：:]\s*(\d+号?)",
        RegexOptions.Compiled);

    private static readonly Regex LotteryUsageRegex = new(
        @"土地用途[：:]\s*([^\r\n\s]+)",
        RegexOptions.Compiled);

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

    public bool IsBoundByDuty() =>
        _condition[ConditionFlag.BoundByDuty] ||
        _condition[ConditionFlag.BoundByDuty56] ||
        _condition[ConditionFlag.BoundByDuty95];

    public string GetLocalPlayerKey()
    {
        var p = _objectTable.LocalPlayer;
        if (p == null || !p.IsValid())
        {
            return string.Empty;
        }

        return $"{p.Name.TextValue}@{p.HomeWorld.RowId}";
    }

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
                    var objName = obj.Name.TextValue?.Trim() ?? string.Empty;
                    var wanted = entry.TargetObjectName.Trim();
                    var isPlacardTarget = string.Equals(wanted, "门牌", StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(wanted, "Placard", StringComparison.OrdinalIgnoreCase);
                    var nameMatches = string.Equals(objName, wanted, StringComparison.OrdinalIgnoreCase) ||
                                      (isPlacardTarget &&
                                       (string.Equals(objName, "门牌", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(objName, "Placard", StringComparison.OrdinalIgnoreCase) ||
                                        objName.Contains("门牌", StringComparison.OrdinalIgnoreCase)));
                    if (nameMatches && dist < bestNameDist)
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

    public bool TryReadActiveLotteryFromOpenAddons(out SavedLotteryPlot? parsed)
    {
        parsed = null;
        try
        {
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr == null)
            {
                return false;
            }

            var contentsInfo = TryGetVisibleContentsInfoAddon();
            var lines = new List<string>(32);
            foreach (var ptr in mgr->AllLoadedUnitsList.Entries)
            {
                var addon = ptr.Value;
                if (addon == null || addon == contentsInfo || !addon->IsVisible || addon->UldManager.NodeList == null)
                {
                    continue;
                }

                lines.Clear();
                CollectVisibleTextNodes(&addon->UldManager, lines, depth: 0, maxDepth: 5);
                if (lines.Count == 0)
                {
                    continue;
                }

                var combined = string.Join("\n", lines);
                if (TryParseLotteryText(combined, out parsed))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryReadActiveLotteryFromOpenAddons failed.");
        }

        return false;
    }

    private static void CollectVisibleTextNodes(AtkUldManager* uld, List<string> lines, int depth, int maxDepth)
    {
        if (uld == null || depth > maxDepth || uld->NodeList == null)
        {
            return;
        }

        var count = uld->NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible())
            {
                continue;
            }

            if (node->Type == NodeType.Text)
            {
                var textNode = (AtkTextNode*)node;
                var strPtr = textNode->NodeText.StringPtr.Value;
                if (strPtr != null)
                {
                    var text = MemoryHelper.ReadSeStringNullTerminated((nint)strPtr).TextValue?.Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        lines.Add(text);
                    }
                }

                continue;
            }

            if (depth < maxDepth && (int)node->Type >= 1000)
            {
                var compNode = (AtkComponentNode*)node;
                if (compNode->Component != null)
                {
                    CollectVisibleTextNodes(&compNode->Component->UldManager, lines, depth + 1, maxDepth);
                }
            }
        }
    }

    private static bool TryParseLotteryText(string combined, out SavedLotteryPlot? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(combined))
        {
            return false;
        }

        var isLotteryAddon = combined.Contains("土地抽选状况确认", StringComparison.Ordinal) ||
                             combined.Contains("自身参加的抽选", StringComparison.Ordinal) ||
                             combined.Contains("Lottery Status", StringComparison.OrdinalIgnoreCase);
        if (!isLotteryAddon)
        {
            return false;
        }

        if (combined.Contains("没有参加", StringComparison.Ordinal) ||
            combined.Contains("未参加", StringComparison.Ordinal) ||
            combined.Contains("没有正在参加", StringComparison.Ordinal) ||
            combined.Contains("not entered", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("have not entered", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        uint territoryId = 0;
        if (combined.Contains("海雾村", StringComparison.Ordinal) || combined.Contains("Mist", StringComparison.OrdinalIgnoreCase))
        {
            territoryId = 339;
        }
        else if (combined.Contains("薰衣草苗圃", StringComparison.Ordinal) || combined.Contains("Lavender Beds", StringComparison.OrdinalIgnoreCase))
        {
            territoryId = 340;
        }
        else if (combined.Contains("高脚孤丘", StringComparison.Ordinal) || combined.Contains("Goblet", StringComparison.OrdinalIgnoreCase))
        {
            territoryId = 341;
        }
        else if (combined.Contains("白银乡", StringComparison.Ordinal) || combined.Contains("Shirogane", StringComparison.OrdinalIgnoreCase))
        {
            territoryId = 641;
        }
        else if (combined.Contains("穹顶皓天", StringComparison.Ordinal) || combined.Contains("Empyreum", StringComparison.OrdinalIgnoreCase))
        {
            territoryId = 979;
        }

        if (territoryId == 0)
        {
            return false;
        }

        var m = LotteryCnWardPlotRegex.Match(combined);
        if (!m.Success)
        {
            m = LotteryEnWardPlotRegex.Match(combined);
        }

        if (!m.Success ||
            !int.TryParse(m.Groups[1].ValueSpan, out var ward) ||
            !int.TryParse(m.Groups[2].ValueSpan, out var plot) ||
            ward is < 1 or > 30 ||
            plot is < 1 or > 60)
        {
            return false;
        }

        var sizeMatch = LotterySizeRegex.Match(combined);
        var ticketMatch = LotteryTicketRegex.Match(combined);
        var usageMatch = LotteryUsageRegex.Match(combined);
        parsed = new SavedLotteryPlot
        {
            TerritoryTypeId = territoryId,
            Ward = ward,
            Plot = plot,
            Subdivision = plot > 30,
            SizeLabel = sizeMatch.Success ? sizeMatch.Groups[1].Value.Trim() : string.Empty,
            TicketNumber = ticketMatch.Success ? ticketMatch.Groups[1].Value.Trim() : string.Empty,
            UsageLabel = usageMatch.Success ? usageMatch.Groups[1].Value.Trim() : string.Empty,
            AutoInteractPlacard = true,
        };
        return true;
    }

    public bool TryRefreshLotteryPlotFromUi(
        Configuration config,
        ZoneResolver resolver,
        LifestreamIpc lifestream,
        out string? feedbackMessage)
    {
        feedbackMessage = null;
        if (!TryReadActiveLotteryFromOpenAddons(out var parsed) || parsed == null)
        {
            return false;
        }

        var existing = config.ActiveLotteryPlot;
        var autoInteract = existing?.AutoInteractPlacard ?? true;
        var metaChanged = existing == null ||
                          existing.TerritoryTypeId != parsed.TerritoryTypeId ||
                          existing.Ward != parsed.Ward ||
                          existing.Plot != parsed.Plot ||
                          existing.Subdivision != parsed.Subdivision ||
                          !string.Equals(existing.SizeLabel, parsed.SizeLabel, StringComparison.Ordinal) ||
                          !string.Equals(existing.TicketNumber, parsed.TicketNumber, StringComparison.Ordinal) ||
                          !string.Equals(existing.UsageLabel, parsed.UsageLabel, StringComparison.Ordinal);

        var saved = metaChanged ? parsed.Clone() : existing!;
        saved.AutoInteractPlacard = autoInteract;

        var coordsUpdated = false;
        if ((metaChanged || !saved.HasWorldPosition) && saved.Plot is >= 1 and <= 60)
        {
            var entrance = lifestream.GetPlotEntrance(saved.TerritoryTypeId, saved.Plot - 1);
            if (entrance.HasValue)
            {
                var pos = entrance.Value;
                var (mapX, mapY) = resolver.WorldToMapCoords(saved.TerritoryTypeId, pos.X, pos.Z);
                saved.WorldX = pos.X;
                saved.WorldY = pos.Y;
                saved.WorldZ = pos.Z;
                saved.MapX = mapX;
                saved.MapY = mapY;
                saved.HasWorldPosition = true;
                coordsUpdated = true;
            }
            else if (metaChanged)
            {
                saved.WorldX = 0f;
                saved.WorldY = 0f;
                saved.WorldZ = 0f;
                saved.MapX = 0f;
                saved.MapY = 0f;
                saved.HasWorldPosition = false;
            }
        }

        if (metaChanged || coordsUpdated)
        {
            config.ActiveLotteryPlot = saved;
            config.Save();
            if (metaChanged)
            {
                feedbackMessage = $"已自动读取抽选房屋：{resolver.FormatLotteryPlotLabel(saved)}";
            }
        }

        return true;
    }

    private static AtkUnitBase* TryGetVisibleContentsInfoAddon()
    {
        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("ContentsInfo", out var addon) &&
            addon != null &&
            addon->IsVisible)
        {
            return addon;
        }

        return null;
    }

    public bool IsContentsInfoVisible() => TryGetVisibleContentsInfoAddon() != null;

    public bool TryOpenContentsInfo()
    {
        try
        {
            var agentModule = AgentModule.Instance();
            var agent = agentModule != null ? agentModule->GetAgentByInternalId(AgentId.ContentsTimer) : null;
            if (agent == null)
            {
                return false;
            }

            agent->Show();
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryOpenContentsInfo failed.");
            return false;
        }
    }

    public bool TrySwitchContentsInfoToHousingTab(out bool alreadyOnHousingTab)
    {
        alreadyOnHousingTab = false;
        try
        {
            var addon = TryGetVisibleContentsInfoAddon();
            if (addon == null || !GenericHelpers.IsAddonReady(addon) || addon->UldManager.NodeList == null)
            {
                return false;
            }

            var lines = new List<string>(24);
            CollectVisibleTextNodes(&addon->UldManager, lines, depth: 0, maxDepth: 5);
            var combined = string.Join("\n", lines);
            if (combined.Contains("土地抽选状况确认", StringComparison.Ordinal) ||
                combined.Contains("部队合建", StringComparison.Ordinal) ||
                combined.Contains("远航探索", StringComparison.Ordinal) ||
                combined.Contains("Estate Lottery", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Housing Lottery", StringComparison.OrdinalIgnoreCase))
            {
                alreadyOnHousingTab = true;
                return true;
            }

            return TryClickHousingTabRecursive(addon, &addon->UldManager, depth: 0, maxDepth: 4);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TrySwitchContentsInfoToHousingTab failed.");
            return false;
        }
    }

    private static bool TryClickHousingTabRecursive(AtkUnitBase* addon, AtkUldManager* uld, int depth, int maxDepth)
    {
        if (uld == null || depth > maxDepth || uld->NodeList == null)
        {
            return false;
        }

        var count = uld->NodeListCount;
        var lines = new List<string>(4);
        for (var i = 0; i < count; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000)
            {
                continue;
            }

            var compNode = (AtkComponentNode*)node;
            var comp = compNode->Component;
            if (comp == null)
            {
                continue;
            }

            var compType = comp->GetComponentType();
            if (compType is ComponentType.RadioButton or ComponentType.Button)
            {
                lines.Clear();
                CollectVisibleTextNodes(&comp->UldManager, lines, depth: 0, maxDepth: 3);
                var label = string.Join(" ", lines).Trim();
                if (!string.IsNullOrEmpty(label) &&
                    !label.Contains("任务情报", StringComparison.Ordinal) &&
                    (label.Contains("房屋", StringComparison.Ordinal) ||
                     label.Contains("Estate", StringComparison.OrdinalIgnoreCase) ||
                     label.Contains("Housing", StringComparison.OrdinalIgnoreCase)))
                {
                    if (compType == ComponentType.RadioButton)
                    {
                        ((AtkComponentRadioButton*)comp)->ClickRadioButton(addon);
                    }
                    else
                    {
                        ((AtkComponentButton*)comp)->ClickAddonButton(addon);
                    }

                    return true;
                }
            }

            if (depth < maxDepth && TryClickHousingTabRecursive(addon, &comp->UldManager, depth + 1, maxDepth))
            {
                return true;
            }
        }

        return false;
    }

    private static AtkComponentButton* FindFirstEnabledChildButton(AtkUldManager* uld, int depth, int maxDepth)
    {
        if (uld == null || depth > maxDepth || uld->NodeList == null)
        {
            return null;
        }

        var count = uld->NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000)
            {
                continue;
            }

            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null)
            {
                continue;
            }

            if (comp->GetComponentType() == ComponentType.Button)
            {
                var btn = (AtkComponentButton*)comp;
                if (btn->IsEnabled)
                {
                    return btn;
                }
            }

            if (depth < maxDepth)
            {
                var nested = FindFirstEnabledChildButton(&comp->UldManager, depth + 1, maxDepth);
                if (nested != null)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    public bool TryClickLotteryEntryInContentsInfo(int attempt, out bool rowExists, out bool rowSaysNone)
    {
        rowExists = false;
        rowSaysNone = false;
        try
        {
            var addon = TryGetVisibleContentsInfoAddon();
            if (addon == null || !GenericHelpers.IsAddonReady(addon) || addon->UldManager.NodeList == null)
            {
                return false;
            }

            return TryClickLotteryRowRecursive(addon, &addon->UldManager, attempt, ref rowExists, ref rowSaysNone, depth: 0, maxDepth: 4);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryClickLotteryEntryInContentsInfo failed.");
            return false;
        }
    }

    private static bool TryClickLotteryRowRecursive(
        AtkUnitBase* addon,
        AtkUldManager* uld,
        int attempt,
        ref bool rowExists,
        ref bool rowSaysNone,
        int depth,
        int maxDepth)
    {
        if (uld == null || depth > maxDepth || uld->NodeList == null)
        {
            return false;
        }

        var count = uld->NodeListCount;
        var lines = new List<string>(8);
        for (var i = 0; i < count; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000)
            {
                continue;
            }

            var comp = ((AtkComponentNode*)node)->Component;
            if (comp == null)
            {
                continue;
            }

            var compType = comp->GetComponentType();
            if (compType is ComponentType.List or ComponentType.TreeList)
            {
                var list = (AtkComponentList*)comp;
                if (list->ItemRendererList != null)
                {
                    var len = list->ListLength;
                    for (var idx = 0; idx < len; idx++)
                    {
                        var renderer = list->ItemRendererList[idx].AtkComponentListItemRenderer;
                        if (renderer == null)
                        {
                            continue;
                        }

                        lines.Clear();
                        CollectVisibleTextNodes(&renderer->AtkComponentButton.AtkComponentBase.UldManager, lines, depth: 0, maxDepth: 4);
                        var rowText = string.Join(" ", lines);
                        if (!IsLotteryRowLabel(rowText))
                        {
                            continue;
                        }

                        rowExists = true;
                        rowSaysNone = IsLotteryRowNoneText(rowText);
                        return TriggerLotteryListRowClick(addon, list, renderer, idx, attempt);
                    }
                }
            }
            else if (compType == ComponentType.Button)
            {
                lines.Clear();
                CollectVisibleTextNodes(&comp->UldManager, lines, depth: 0, maxDepth: 3);
                var btnText = string.Join(" ", lines);
                if (IsLotteryRowLabel(btnText))
                {
                    rowExists = true;
                    rowSaysNone = IsLotteryRowNoneText(btnText);
                    return TriggerLotteryButtonRowClick(addon, (AtkComponentButton*)comp, attempt);
                }
            }

            if (depth < maxDepth && TryClickLotteryRowRecursive(addon, &comp->UldManager, attempt, ref rowExists, ref rowSaysNone, depth + 1, maxDepth))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLotteryRowLabel(string text) =>
        !string.IsNullOrWhiteSpace(text) &&
        (text.Contains("土地抽选状况确认", StringComparison.Ordinal) ||
         text.Contains("Estate Lottery", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Housing Lottery", StringComparison.OrdinalIgnoreCase));

    private static bool IsLotteryRowNoneText(string text) =>
        !string.IsNullOrWhiteSpace(text) &&
        (text.Contains("没有参加", StringComparison.Ordinal) ||
         text.Contains("未参加", StringComparison.Ordinal) ||
         text.Contains("现在没有", StringComparison.Ordinal) ||
         text.Contains("None", StringComparison.OrdinalIgnoreCase));

    private static bool TriggerLotteryListRowClick(
        AtkUnitBase* addon,
        AtkComponentList* list,
        AtkComponentListItemRenderer* renderer,
        int rowIndex,
        int attempt)
    {
        if (attempt == 0)
        {
            list->SelectItem(rowIndex, true);
            list->DispatchItemEvent(rowIndex, AtkEventType.ListItemClick);
            return true;
        }

        if (attempt == 1)
        {
            list->SelectItem(rowIndex, false);
            list->DispatchItemEvent(rowIndex, AtkEventType.ListItemDoubleClick);
            var childBtn = FindFirstEnabledChildButton(&renderer->AtkComponentButton.AtkComponentBase.UldManager, depth: 0, maxDepth: 3);
            if (childBtn != null && childBtn != &renderer->AtkComponentButton)
            {
                childBtn->ClickAddonButton(addon);
            }

            return true;
        }

        list->DispatchItemEvent(rowIndex, AtkEventType.ListItemClick);
        renderer->AtkComponentButton.ClickAddonButton(addon);
        return true;
    }

    private static bool TriggerLotteryButtonRowClick(AtkUnitBase* addon, AtkComponentButton* rowBtn, int attempt)
    {
        var childBtn = FindFirstEnabledChildButton(&rowBtn->AtkComponentBase.UldManager, depth: 0, maxDepth: 3);
        if (childBtn != null && childBtn != rowBtn)
        {
            childBtn->ClickAddonButton(addon);
            if (attempt >= 2)
            {
                rowBtn->ClickAddonButton(addon);
            }

            return true;
        }

        rowBtn->ClickAddonButton(addon);
        return true;
    }

    public bool TryInspectLotteryDetailAddon(out bool detailOpen, out bool confirmedNotEntered, out SavedLotteryPlot? parsed)
    {
        detailOpen = false;
        confirmedNotEntered = false;
        parsed = null;
        try
        {
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr == null)
            {
                return false;
            }

            var contentsInfo = TryGetVisibleContentsInfoAddon();
            var lines = new List<string>(32);
            foreach (var ptr in mgr->AllLoadedUnitsList.Entries)
            {
                var addon = ptr.Value;
                if (addon == null || addon == contentsInfo || !addon->IsVisible || addon->UldManager.NodeList == null)
                {
                    continue;
                }

                lines.Clear();
                CollectVisibleTextNodes(&addon->UldManager, lines, depth: 0, maxDepth: 5);
                var combined = string.Join("\n", lines);
                if (!combined.Contains("土地抽选状况确认", StringComparison.Ordinal) &&
                    !combined.Contains("自身参加的抽选", StringComparison.Ordinal) &&
                    !combined.Contains("Lottery Status", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                detailOpen = true;
                if (TryParseLotteryText(combined, out parsed))
                {
                    return true;
                }

                if (combined.Contains("没有参加", StringComparison.Ordinal) ||
                    combined.Contains("未参加", StringComparison.Ordinal) ||
                    combined.Contains("没有正在参加", StringComparison.Ordinal) ||
                    combined.Contains("not entered", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("have not entered", StringComparison.OrdinalIgnoreCase))
                {
                    confirmedNotEntered = true;
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryInspectLotteryDetailAddon failed.");
        }

        return false;
    }

    public void CloseLotteryProbeAddons(bool closeContentsInfo)
    {
        try
        {
            var contentsInfo = TryGetVisibleContentsInfoAddon();
            var mgr = RaptureAtkUnitManager.Instance();
            if (mgr != null)
            {
                var toClose = new List<nint>(4);
                var lines = new List<string>(24);
                foreach (var ptr in mgr->AllLoadedUnitsList.Entries)
                {
                    var addon = ptr.Value;
                    if (addon == null || addon == contentsInfo || !addon->IsVisible || addon->UldManager.NodeList == null)
                    {
                        continue;
                    }

                    lines.Clear();
                    CollectVisibleTextNodes(&addon->UldManager, lines, depth: 0, maxDepth: 5);
                    var combined = string.Join("\n", lines);
                    if (combined.Contains("土地抽选状况确认", StringComparison.Ordinal) ||
                        combined.Contains("自身参加的抽选", StringComparison.Ordinal) ||
                        combined.Contains("Lottery Status", StringComparison.OrdinalIgnoreCase))
                    {
                        toClose.Add((nint)addon);
                    }
                }

                foreach (var addr in toClose)
                {
                    ((AtkUnitBase*)addr)->Close(true);
                }
            }

            if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("ContentsInfoDetail", out var detail) &&
                detail != null &&
                detail->IsVisible)
            {
                detail->Close(true);
            }

            if (closeContentsInfo && contentsInfo != null && contentsInfo->IsVisible)
            {
                contentsInfo->Close(true);
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "CloseLotteryProbeAddons failed.");
        }
    }
}
