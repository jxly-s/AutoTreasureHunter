using System.Numerics;
using AutoTreasureHunter.Data;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using CsGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AutoTreasureHunter.Services;

public enum DungeonDoorSide
{
    Left,
    Right,
    Unknown,
}

public sealed record DungeonDoorCandidate(
    IGameObject DoorObject,
    DungeonDoorSide Side,
    float SignedLateralOffset,
    float Distance);

public sealed unsafe class GameInteractionService
{
    public const float DungeonScanRadius = 120f;

    private const uint AutoAttackActionId = 7;
    private const uint DismountGeneralActionId = 23;
    private const uint UseInventoryItemExtraParam = 65535;
    private const ulong SelfOrDefaultTargetId = 0xE0000000;

    private static readonly string[] MoogleKeywords =
    [
        "莫古力邮差",
        "Delivery Moogle",
    ];

    private static readonly string[] ChestKeywords =
    [
        "宝箱",
        "财宝箱",
        "奖励宝箱",
        "宝藏",
        "秘宝",
        "宝物",
        "Treasure Coffer",
        "Coffer",
        "Treasure Chest",
        "Chest",
    ];

    private static readonly string[] PortalKeywords =
    [
        "传送魔纹",
        "魔纹",
        "Teleportation Portal",
        "Portal",
    ];

    private static readonly string[] AltarKeywords =
    [
        "召唤阵",
        "召唤魔纹",
        "召唤",
        "祭坛",
        "转盘",
        "开关",
        "转移",
        "魔纹",
        "Invocation",
        "Altar",
        "Wheel",
        "Crux",
        "Portal",
    ];

    private static readonly string[] FieldPortalExcludeKeywords =
    [
        "召唤",
        "祭坛",
        "转盘",
        "Invocation",
        "Altar",
        "Wheel",
        "Crux",
    ];

    private static readonly string[] DoorKeywords =
    [
        "大门",
        "门扉",
        "扉",
        "门",
        "Door",
        "Gate",
    ];

    private static readonly string[] ExitKeywords =
    [
        "离开",
        "出口",
        "退场",
        "Exit",
    ];

    private static readonly string[] DoorExcludeKeywords =
    [
        "魔纹",
        "宝箱",
        "宝藏",
        "秘宝",
        "宝物",
        "召唤",
        "祭坛",
        "转盘",
        "开关",
        "转移",
        "离开",
        "出口",
        "退场",
        "Portal",
        "Coffer",
        "Chest",
        "Altar",
        "Invocation",
        "Crux",
        "Exit",
    ];

    private static readonly string[] RevivePromptKeywords =
    [
        "返回",
        "复苏",
        "复活",
        "无法战斗",
        "开始地点",
        "Return",
        "Revive",
        "incapacitated",
        "home point",
    ];

    private readonly IObjectTable _objectTable;
    private readonly ITargetManager _targetManager;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    public GameInteractionService()
        : this(Svc.Objects, Svc.Targets, Svc.Condition, Svc.Log)
    {
    }

    public GameInteractionService(
        IObjectTable objectTable,
        ITargetManager targetManager,
        ICondition condition,
        IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(objectTable);
        ArgumentNullException.ThrowIfNull(targetManager);
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(log);

        _objectTable = objectTable;
        _targetManager = targetManager;
        _condition = condition;
        _log = log;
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

    public bool UseDecipher(uint mapItemId)
    {
        try
        {
            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return false;
            }

            if (mapItemId != 0)
            {
                if (actionManager->UseAction(ActionType.Item, mapItemId, SelfOrDefaultTargetId, UseInventoryItemExtraParam))
                {
                    return true;
                }
            }

            return actionManager->UseAction(ActionType.GeneralAction, TreasureMapData.DecipherGeneralActionId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"UseDecipher failed for mapItemId={mapItemId}.");
            return false;
        }
    }

    public bool UseDig()
    {
        try
        {
            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return false;
            }

            return actionManager->UseAction(ActionType.GeneralAction, TreasureMapData.DigGeneralActionId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "UseDig failed.");
            return false;
        }
    }

    public bool MountUp()
    {
        try
        {
            if (_condition[ConditionFlag.Mounted] || _condition[ConditionFlag.RidingPillion])
            {
                return true;
            }

            if (_condition[ConditionFlag.InCombat] || _condition[ConditionFlag.Casting] || _condition[ConditionFlag.Casting87])
            {
                return false;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return false;
            }

            return actionManager->UseAction(ActionType.GeneralAction, TreasureMapData.MountRouletteGeneralActionId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "MountUp failed.");
            return false;
        }
    }

    public bool Dismount()
    {
        try
        {
            if (!_condition[ConditionFlag.Mounted] && !_condition[ConditionFlag.RidingPillion])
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

            return actionManager->UseAction(ActionType.GeneralAction, TreasureMapData.MountRouletteGeneralActionId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Dismount failed.");
            return false;
        }
    }

    public float GetChocoboTimeLeftSeconds()
    {
        try
        {
            var uiState = UIState.Instance();
            if (uiState == null)
            {
                return 0f;
            }

            return MathF.Max(0f, uiState->Buddy.CompanionInfo.TimeLeft);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "GetChocoboTimeLeftSeconds failed.");
            return 0f;
        }
    }

    public bool IsChocoboSummoned() => GetChocoboTimeLeftSeconds() > 0f;

    public bool SummonChocobo()
    {
        try
        {
            if (_condition[ConditionFlag.InCombat] ||
                _condition[ConditionFlag.Mounted] ||
                _condition[ConditionFlag.RidingPillion] ||
                _condition[ConditionFlag.Casting] ||
                _condition[ConditionFlag.Casting87])
            {
                return false;
            }

            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                return false;
            }

            return actionManager->UseAction(
                ActionType.Item,
                TreasureMapData.GysahlGreensItemId,
                SelfOrDefaultTargetId,
                UseInventoryItemExtraParam);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "SummonChocobo failed.");
            return false;
        }
    }

    public bool IsSelectIconStringOpen() => IsAddonOpen("SelectIconString");

    public bool TrySelectIconStringByName(string exactItemName)
    {
        if (string.IsNullOrWhiteSpace(exactItemName))
        {
            return false;
        }

        try
        {
            if (!GenericHelpers.TryGetAddonByName<AddonSelectIconString>("SelectIconString", out var addon) ||
                addon == null ||
                !GenericHelpers.IsAddonReady(&addon->AtkUnitBase) ||
                !addon->AtkUnitBase.IsVisible)
            {
                return false;
            }

            var targetName = exactItemName.Trim();
            var popupMenu = &addon->PopupMenu.PopupMenu;
            var entryCount = popupMenu->EntryCount;
            if (entryCount <= 0 && popupMenu->List != null)
            {
                entryCount = popupMenu->List->ListLength;
            }

            if (entryCount <= 0)
            {
                return false;
            }

            var fallbackContainsIndex = -1;

            for (var i = 0; i < entryCount; i++)
            {
                var entryText = ReadPopupMenuEntryText(popupMenu, i);
                if (string.IsNullOrWhiteSpace(entryText))
                {
                    continue;
                }

                var trimmed = entryText.Trim();
                if (string.Equals(trimmed, targetName, StringComparison.Ordinal))
                {
                    Callback.Fire(&addon->AtkUnitBase, true, i);
                    return true;
                }

                if (fallbackContainsIndex < 0 &&
                    trimmed.Contains(targetName, StringComparison.Ordinal))
                {
                    fallbackContainsIndex = i;
                }
            }

            if (fallbackContainsIndex >= 0)
            {
                Callback.Fire(&addon->AtkUnitBase, true, fallbackContainsIndex);
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TrySelectIconStringByName failed for '{exactItemName}'.");
        }

        return false;
    }

    public bool TryConfirmSelectYesno(params string[]? expectedSubstrings)
    {
        try
        {
            if (!GenericHelpers.TryGetAddonByName<AddonSelectYesno>("SelectYesno", out var addon) ||
                addon == null ||
                !GenericHelpers.IsAddonReady(&addon->AtkUnitBase) ||
                !addon->AtkUnitBase.IsVisible)
            {
                return false;
            }

            if (expectedSubstrings is { Length: > 0 })
            {
                var promptText = ReadSelectYesnoPromptText(addon);
                var matched = false;
                foreach (var expected in expectedSubstrings)
                {
                    if (!string.IsNullOrWhiteSpace(expected) &&
                        promptText.Contains(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    return false;
                }
            }

            if (addon->ConfirmCheckBox != null)
            {
                var checkBoxOwner = addon->ConfirmCheckBox->AtkComponentButton.AtkComponentBase.OwnerNode;
                if (checkBoxOwner != null &&
                    checkBoxOwner->AtkResNode.IsVisible() &&
                    addon->YesButton != null &&
                    !addon->YesButton->IsEnabled)
                {
                    Callback.Fire(&addon->AtkUnitBase, true, 3);
                }
            }

            Callback.Fire(&addon->AtkUnitBase, true, 0);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryConfirmSelectYesno failed.");
            return false;
        }
    }

    public bool TryCloseMapPopup()
    {
        var closedAny = false;
        closedAny |= TryCloseAddonByName("TreasureMap");
        closedAny |= TryCloseAddonByName("AreaMap");
        return closedAny;
    }

    public bool CanLeaveDuty()
    {
        try
        {
            if (EventFramework.Instance() == null)
            {
                return false;
            }

            return EventFramework.CanLeaveCurrentContent();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "CanLeaveDuty check failed.");
            return false;
        }
    }

    public bool LeaveDuty()
    {
        try
        {
            if (!CanLeaveDuty())
            {
                return false;
            }

            EventFramework.LeaveCurrentContent(false);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "LeaveDuty failed.");
            return false;
        }
    }

    public bool TryAcceptRevive()
    {
        try
        {
            var localPlayer = _objectTable.LocalPlayer;
            var isDeadOrUnconscious = (localPlayer != null && localPlayer.IsDead) || _condition[ConditionFlag.Unconscious];
            if (!isDeadOrUnconscious)
            {
                return false;
            }

            if (TryConfirmSelectYesno(RevivePromptKeywords))
            {
                return true;
            }

            return TryConfirmSelectYesno();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryAcceptRevive failed.");
            return false;
        }
    }

    public IGameObject? FindDeliveryMoogle()
    {
        var playerPos = GetPlayerPosition();
        IGameObject? best = null;
        var bestDist = float.MaxValue;

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (!ContainsAnyKeyword(name, MoogleKeywords))
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = obj;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindDeliveryMoogle failed.");
        }

        return best;
    }

    public bool IsMailWindowOpen()
    {
        return IsAddonOpen("LetterList") || IsAddonOpen("LetterViewer");
    }

    public (uint LetterIndex, int AttachmentSlot)? FindMailWithItem(uint targetItemId)
    {
        if (targetItemId == 0)
        {
            return null;
        }

        try
        {
            var proxy = InfoProxyLetter.Instance();
            if (proxy == null)
            {
                return null;
            }

            var letters = proxy->Letters;
            for (var letterIdx = 0; letterIdx < letters.Length; letterIdx++)
            {
                ref readonly var letter = ref letters[letterIdx];
                var attachments = letter.Attachments;
                for (var slotIdx = 0; slotIdx < attachments.Length; slotIdx++)
                {
                    if (attachments[slotIdx].ItemId == targetItemId)
                    {
                        return ((uint)letterIdx, slotIdx);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"FindMailWithItem failed for targetItemId={targetItemId}.");
        }

        return null;
    }

    public bool TakeMailAttachment(uint letterIndex, int attachmentSlot)
    {
        try
        {
            var proxy = InfoProxyLetter.Instance();
            if (proxy == null)
            {
                return false;
            }

            return proxy->TakeAttachments(letterIndex, attachmentSlot);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TakeMailAttachment failed for letterIndex={letterIndex}, attachmentSlot={attachmentSlot}.");
            return false;
        }
    }

    public bool CloseMailAddons()
    {
        var closed = false;
        closed |= TryCloseAddonByName("LetterViewer");
        closed |= TryCloseAddonByName("LetterList");
        return closed;
    }

    public IGameObject? FindFieldTreasureChest()
    {
        var chests = FindAllLootChests(DungeonScanRadius);
        return chests.Count > 0 ? chests[0] : null;
    }

    public IReadOnlyList<IGameObject> FindAllLootChests(float maxRange = DungeonScanRadius)
    {
        var playerPos = GetPlayerPosition();
        var candidates = new List<(IGameObject Obj, float Distance)>();

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable)
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist > maxRange)
                {
                    continue;
                }

                var isTreasure = obj.ObjectKind == ObjectKind.Treasure;
                if (!isTreasure && obj.ObjectKind == ObjectKind.EventObj)
                {
                    var name = obj.Name.TextValue;
                    isTreasure = ContainsAnyKeyword(name, ChestKeywords) && !ContainsAnyKeyword(name, ExitKeywords);
                }

                if (!isTreasure)
                {
                    continue;
                }

                candidates.Add((obj, dist));
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindAllLootChests failed.");
        }

        candidates.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return candidates.Select(static c => c.Obj).ToList();
    }

    public IGameObject? FindTransferPortal(float maxRange = DungeonScanRadius)
    {
        var playerPos = GetPlayerPosition();
        IGameObject? best = null;
        var bestDist = float.MaxValue;

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable || obj.ObjectKind != ObjectKind.EventObj)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (!ContainsAnyKeyword(name, PortalKeywords))
                {
                    continue;
                }

                if (ContainsAnyKeyword(name, FieldPortalExcludeKeywords) || ContainsAnyKeyword(name, ExitKeywords))
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist <= maxRange && dist < bestDist)
                {
                    bestDist = dist;
                    best = obj;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindTransferPortal failed.");
        }

        return best;
    }

    public IReadOnlyList<DungeonDoorCandidate> FindDungeonDoors(float maxRange = DungeonScanRadius)
    {
        var rawDoors = new List<(IGameObject Obj, float Distance)>();
        var localPlayer = _objectTable.LocalPlayer;
        var playerPos = localPlayer?.Position ?? Vector3.Zero;
        var playerRot = localPlayer?.Rotation ?? 0f;

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable || obj.ObjectKind != ObjectKind.EventObj)
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist > maxRange)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (!ContainsAnyKeyword(name, DoorKeywords) || ContainsAnyKeyword(name, DoorExcludeKeywords))
                {
                    continue;
                }

                rawDoors.Add((obj, dist));
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindDungeonDoors failed while scanning ObjectTable.");
        }

        if (rawDoors.Count == 0)
        {
            return [];
        }

        rawDoors.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        if (rawDoors.Count == 1)
        {
            return
            [
                new DungeonDoorCandidate(rawDoors[0].Obj, DungeonDoorSide.Unknown, 0f, rawDoors[0].Distance),
            ];
        }

        // Compute midpoint of the active door set (typically the 2 exit doors on the current floor).
        var pairCount = Math.Min(2, rawDoors.Count);
        var centerXz = Vector2.Zero;
        for (var i = 0; i < pairCount; i++)
        {
            var pos = rawDoors[i].Obj.Position;
            centerXz += new Vector2(pos.X, pos.Z);
        }

        centerXz /= pairCount;

        var playerXz = new Vector2(playerPos.X, playerPos.Z);
        var forwardXz = centerXz - playerXz;
        if (forwardXz.LengthSquared() < 1f)
        {
            // Fallback to local player's facing yaw in FFXIV world coordinates: (sin(yaw), cos(yaw)).
            forwardXz = new Vector2(MathF.Sin(playerRot), MathF.Cos(playerRot));
        }

        forwardXz = forwardXz.LengthSquared() > 0.0001f
            ? Vector2.Normalize(forwardXz)
            : new Vector2(0f, -1f);

        // Right-hand lateral axis in FFXIV (X=East, Z=South): Right = (-Fz, Fx).
        var rightAxis = new Vector2(-forwardXz.Y, forwardXz.X);

        var evaluated = new List<(IGameObject Obj, float Offset, float Distance)>(rawDoors.Count);
        foreach (var (doorObj, dist) in rawDoors)
        {
            var doorXz = new Vector2(doorObj.Position.X, doorObj.Position.Z);
            var lateralOffset = Vector2.Dot(doorXz - centerXz, rightAxis);
            evaluated.Add((doorObj, lateralOffset, dist));
        }

        evaluated.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));

        var results = new List<DungeonDoorCandidate>(evaluated.Count);
        for (var i = 0; i < evaluated.Count; i++)
        {
            var item = evaluated[i];
            var side = i == 0 && item.Offset <= 0f
                ? DungeonDoorSide.Left
                : i == evaluated.Count - 1 && item.Offset >= 0f
                    ? DungeonDoorSide.Right
                    : item.Offset < 0f
                        ? DungeonDoorSide.Left
                        : DungeonDoorSide.Right;

            results.Add(new DungeonDoorCandidate(item.Obj, side, item.Offset, item.Distance));
        }

        return results;
    }

    public IGameObject? SelectDungeonDoor(DoorPreference preference)
    {
        var doors = FindDungeonDoors();
        if (doors.Count == 0)
        {
            return null;
        }

        if (doors.Count == 1)
        {
            return doors[0].DoorObject;
        }

        return preference switch
        {
            DoorPreference.Left => (doors.FirstOrDefault(static d => d.Side == DungeonDoorSide.Left) ?? doors[0]).DoorObject,
            DoorPreference.Right => (doors.LastOrDefault(static d => d.Side == DungeonDoorSide.Right) ?? doors[^1]).DoorObject,
            DoorPreference.Random => doors[Random.Shared.Next(doors.Count)].DoorObject,
            _ => doors[0].DoorObject,
        };
    }

    public IGameObject? FindDungeonSummoningAltar(float maxRange = DungeonScanRadius)
    {
        var playerPos = GetPlayerPosition();
        IGameObject? best = null;
        var bestDist = float.MaxValue;

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable || obj.ObjectKind != ObjectKind.EventObj)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (!ContainsAnyKeyword(name, AltarKeywords) || ContainsAnyKeyword(name, ExitKeywords))
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist <= maxRange && dist < bestDist)
                {
                    bestDist = dist;
                    best = obj;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindDungeonSummoningAltar failed.");
        }

        return best;
    }

    public string DescribeNearbyDungeonObjects(float maxRange = DungeonScanRadius)
    {
        var playerPos = GetPlayerPosition();
        var items = new List<(string Label, float Distance)>();

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid())
                {
                    continue;
                }

                if (obj.ObjectKind is not (ObjectKind.Treasure or ObjectKind.EventObj))
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist > maxRange)
                {
                    continue;
                }

                var name = string.IsNullOrWhiteSpace(obj.Name.TextValue) ? "(无名)" : obj.Name.TextValue;
                items.Add(($"{name}[{obj.ObjectKind},{(obj.IsTargetable ? "可交互" : "不可交互")},{dist:F1}m]", dist));
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "DescribeNearbyDungeonObjects failed.");
        }

        if (items.Count == 0)
        {
            return "无任何 Treasure/EventObj 对象";
        }

        items.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return string.Join("；", items.Take(8).Select(static i => i.Label));
    }

    public IBattleChara? FindNearbyHostileEnemy(float maxRange = 50f)
    {
        if (maxRange <= 0f)
        {
            return null;
        }

        var localPlayer = _objectTable.LocalPlayer;
        if (localPlayer == null || !localPlayer.IsValid())
        {
            return null;
        }

        var playerPos = localPlayer.Position;
        var playerId = localPlayer.GameObjectId;

        IBattleChara? bestAggroed = null;
        var bestAggroDist = float.MaxValue;

        IBattleChara? bestAttackable = null;
        var bestAttackableDist = float.MaxValue;

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj is not IBattleChara battleChara ||
                    !battleChara.IsValid() ||
                    battleChara.IsDead ||
                    !battleChara.IsTargetable ||
                    battleChara.ObjectKind != ObjectKind.BattleNpc ||
                    battleChara.Address == nint.Zero)
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, battleChara.Position);
                if (dist > maxRange)
                {
                    continue;
                }

                var nativeTarget = (CsGameObject*)battleChara.Address;
                if (nativeTarget == null || !ActionManager.CanUseActionOnTarget(AutoAttackActionId, nativeTarget))
                {
                    continue;
                }

                var isAggroed = battleChara.TargetObjectId == playerId ||
                                battleChara.CastTargetObjectId == playerId ||
                                (battleChara.TargetObjectId != 0 && battleChara.TargetObjectId != SelfOrDefaultTargetId);

                if (isAggroed)
                {
                    if (dist < bestAggroDist)
                    {
                        bestAggroDist = dist;
                        bestAggroed = battleChara;
                    }
                }
                else if (dist < bestAttackableDist)
                {
                    bestAttackableDist = dist;
                    bestAttackable = battleChara;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindNearbyHostileEnemy failed.");
        }

        return bestAggroed ?? bestAttackable;
    }

    private Vector3 GetPlayerPosition() => _objectTable.LocalPlayer?.Position ?? Vector3.Zero;

    private static string ReadPopupMenuEntryText(PopupMenu* popupMenu, int index)
    {
        if (popupMenu == null || index < 0)
        {
            return string.Empty;
        }

        if (popupMenu->EntryNames != null && index < popupMenu->EntryCount)
        {
            var text = ReadCString(popupMenu->EntryNames[index]);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        var list = popupMenu->List;
        if (list != null && list->ItemRendererList != null && index < list->ListLength)
        {
            var renderer = list->ItemRendererList[index].AtkComponentListItemRenderer;
            if (renderer != null && renderer->AtkComponentButton.ButtonTextNode != null)
            {
                return ReadCString(renderer->AtkComponentButton.ButtonTextNode->NodeText.StringPtr);
            }
        }

        return string.Empty;
    }

    private static string ReadCString(byte* ptr) =>
        ptr == null ? string.Empty : MemoryHelper.ReadSeStringNullTerminated((nint)ptr).TextValue;

    private static string ReadCString(CStringPointer ptr) =>
        ptr.Value == null ? string.Empty : MemoryHelper.ReadSeStringNullTerminated((nint)ptr.Value).TextValue;

    private static string ReadSelectYesnoPromptText(AddonSelectYesno* addon)
    {
        if (addon == null || addon->PromptText == null)
        {
            return string.Empty;
        }

        var strPtr = addon->PromptText->NodeText.StringPtr;
        if (strPtr.Value == null)
        {
            return string.Empty;
        }

        return MemoryHelper.ReadSeStringNullTerminated((nint)strPtr.Value).TextValue;
    }

    private bool IsAddonOpen(string addonName)
    {
        try
        {
            return GenericHelpers.TryGetAddonByName<AtkUnitBase>(addonName, out var addon) &&
                   addon != null &&
                   addon->IsVisible;
        }
        catch
        {
            return false;
        }
    }

    private bool TryCloseAddonByName(string addonName)
    {
        try
        {
            if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(addonName, out var addon) &&
                addon != null &&
                addon->IsVisible)
            {
                addon->Close(true);
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"TryCloseAddonByName failed for '{addonName}'.");
        }

        return false;
    }

    private static bool ContainsAnyKeyword(string text, ReadOnlySpan<string> keywords)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
