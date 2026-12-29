using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;
using AutoTreasureHunter.Data;
using Dalamud.Game.ClientState.Conditions;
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
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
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

public enum MarketBuyAttemptStatus
{
    ClickedPurchase,
    WaitingForListings,
    NoListings,
    PriceParseFailed,
    ExceededMaxPrice,
}

public sealed unsafe class GameInteractionService
{
    public const float DungeonScanRadius = 120f;

    private static readonly Regex DigitFragmentRegex = new(@"\d+", RegexOptions.Compiled);

    private const uint AutoAttackActionId = 7;
    private const uint DismountGeneralActionId = 23;
    private const uint ChocoboSaddlebagMainCommandId = 79;
    private const uint UseInventoryItemExtraParam = 65535;
    private const ulong SelfOrDefaultTargetId = 0xE0000000;

    private static readonly string[] MoogleKeywords =
    [
        "莫古力邮差",
        "莫古力信箱",
        "信箱",
        "邮箱",
        "邮差",
        "邮筒",
        "Delivery Moogle",
        "Letter Box",
        "Letterbox",
        "Mailbox",
        "Postbox",
    ];

    private static readonly string[] MoogleExcludeKeywords =
    [
        "留言簿",
        "交流簿",
        "Guestbook",
        "Message Book",
    ];

    private static readonly string[] MarketBoardKeywords =
    [
        "市场布告板",
        "布告板",
        "Market Board",
    ];

    private static readonly string[] ChestKeywords =
    [
        "宝箱",
        "财宝箱",
        "奖励宝箱",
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
        "宝物库的门",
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
        "退出",
        "出口",
        "退场",
        "脱离",
        "返回",
        "Exit",
        "Leave",
        "Return",
    ];

    private static readonly string[] DungeonEntryTeleporterKeywords =
    [
        "传送",
        "魔纹",
        "光阵",
        "装置",
        "移动",
        "转移",
        "Teleporter",
        "Portal",
        "Pad",
        "Platform",
        "Shift",
    ];

    private static readonly string[] DungeonEntryExcludeKeywords =
    [
        "捷径",
        "Shortcut",
        "起点",
        "入口",
        "Start",
        "大",
        "小",
        "高",
        "低",
        "强欲",
        "High",
        "Low",
        "Higher",
        "Lower",
    ];

    private static readonly string[] TreasureHighLowDeclinePrimaryKeywords =
    [
        "不挑战解除陷阱",
        "不挑战",
        "放弃",
        "Give Up",
        "Decline",
        "Quit",
    ];

    private static readonly string[] TreasureHighLowDeclineSecondaryKeywords =
    [
        "No",
    ];

    private static readonly string[] DoorExcludeKeywords =
    [
        "魔纹",
        "宝箱",
        "财宝箱",
        "奖励宝箱",
        "召唤",
        "祭坛",
        "转盘",
        "开关",
        "转移",
        "离开",
        "退出",
        "出口",
        "退场",
        "脱离",
        "返回",
        "Portal",
        "Treasure Coffer",
        "Coffer",
        "Treasure Chest",
        "Chest",
        "Altar",
        "Invocation",
        "Crux",
        "Exit",
        "Leave",
        "Return",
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

    private static readonly string[] SaddlebagStorePrimaryKeywords =
    [
        "放入陆行鸟鞍囊",
        "存入陆行鸟鞍囊",
        "Store in Saddlebag",
        "Add to Saddlebag",
    ];

    private static readonly string[] SaddlebagStoreFallbackKeywords =
    [
        "陆行鸟鞍囊",
        "Saddlebag",
    ];

    private static readonly string[] SaddlebagRetrievePrimaryKeywords =
    [
        "从陆行鸟鞍囊取回",
        "从陆行鸟鞍囊中取回",
        "从陆行鸟鞍囊取出",
        "从陆行鸟鞍囊移出",
        "取回",
        "放回背包",
        "取出",
        "移至物品栏",
        "放入背包",
        "移回背包",
        "Place in Inventory",
        "Return to Inventory",
        "Remove from Saddlebag",
        "Retrieve",
    ];

    private static readonly string[] SaddlebagRetrieveFallbackKeywords =
    [
        "从陆行鸟鞍囊",
        "陆行鸟鞍囊",
        "背包",
        "物品栏",
        "Saddlebag",
        "Inventory",
    ];

    private static readonly string[] ContextMenuExcludeKeywords =
    [
        "舍弃",
        "丢弃",
        "整理",
        "染色",
        "投影",
        "降低品质",
        "Discard",
        "Sort",
        "Dye",
        "Glamour",
        "Lower Quality",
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

    public void ClearTarget()
    {
        try
        {
            _targetManager.Target = null;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "ClearTarget failed.");
        }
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

            if (addon->NoButton != null && expectedSubstrings is not { Length: > 0 })
            {
                var noText = ExtractButtonLabel(addon->NoButton);
                var yesText = addon->YesButton != null ? ExtractButtonLabel(addon->YesButton) : string.Empty;
                if (ContainsAnyKeyword(noText, TreasureHighLowDeclinePrimaryKeywords) ||
                    yesText.Contains("挑战解除陷阱", StringComparison.Ordinal))
                {
                    Callback.Fire(&addon->AtkUnitBase, true, 1);
                    return true;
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

    public bool IsTreasureHighLowOpen() => IsAddonVisibleAndReady("TreasureHighLow");

    public bool TryDeclineTreasureHighLow(int attemptIndex, out string diag)
    {
        diag = string.Empty;

        try
        {
            if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("TreasureHighLow", out var addon) ||
                addon == null ||
                !addon->IsVisible ||
                !GenericHelpers.IsAddonReady(addon))
            {
                diag = "TreasureHighLow 窗口未打开或尚未就绪";
                return false;
            }

            var buttons = new List<AddonButtonCandidate>();
            CollectVisibleButtonsFromUld(&addon->UldManager, buttons, depth: 0, maxDepth: 3);

            var buttonsSummary = buttons.Count == 0
                ? "无可见按钮"
                : string.Join(" | ", buttons.Select(static (b, idx) =>
                    $"#{idx}(id={b.NodeId},en={b.IsEnabled}):{b.Text}"));

            var matchedIndex = -1;
            for (var i = 0; i < buttons.Count; i++)
            {
                var text = buttons[i].Text;
                if (!string.IsNullOrWhiteSpace(text) &&
                    ContainsAnyKeyword(text, TreasureHighLowDeclinePrimaryKeywords))
                {
                    matchedIndex = i;
                    break;
                }
            }

            if (matchedIndex < 0)
            {
                for (var i = 0; i < buttons.Count; i++)
                {
                    var text = buttons[i].Text;
                    if (!string.IsNullOrWhiteSpace(text) &&
                        !text.StartsWith("挑战", StringComparison.Ordinal) &&
                        ContainsAnyKeyword(text, TreasureHighLowDeclineSecondaryKeywords))
                    {
                        matchedIndex = i;
                        break;
                    }
                }
            }

            var mode = Math.Abs(attemptIndex) % 3;
            if (matchedIndex >= 0)
            {
                var matched = buttons[matchedIndex];
                if (!matched.IsEnabled && attemptIndex == 0)
                {
                    diag = $"匹配到按钮 #{matchedIndex} [{matched.Text}] 但尚未激活 (buttons=[{buttonsSummary}])";
                    return false;
                }

                string methodUsed;
                switch (mode)
                {
                    case 0:
                        matched.Button->ClickAddonButton(addon);
                        methodUsed = "ClickAddonButton";
                        break;
                    case 1:
                        matched.Button->ClickAddonButton(addon);
                        Callback.Fire(addon, true, 1);
                        methodUsed = "ClickAddonButton + Callback(1)";
                        break;
                    default:
                        Callback.Fire(addon, true, 0, 1);
                        methodUsed = "Callback(0, 1)";
                        break;
                }

                diag = $"已触发 #{matchedIndex} [{matched.Text}] ({methodUsed}, buttons=[{buttonsSummary}])";
                _log.Information($"[TreasureHighLow] {diag}");
                return true;
            }

            if (attemptIndex == 0)
            {
                diag = $"暂未匹配到【不挑战解除陷阱】按钮文本 (buttons=[{buttonsSummary}])";
                return false;
            }

            string fallbackMethod;
            if (mode == 1)
            {
                Callback.Fire(addon, true, 1);
                fallbackMethod = "Callback(1)";
            }
            else
            {
                Callback.Fire(addon, true, 0, 1);
                fallbackMethod = "Callback(0, 1)";
            }

            diag = $"未匹配到按钮文本，执行兜底 {fallbackMethod} (buttons=[{buttonsSummary}])";
            _log.Warning($"[TreasureHighLow] {diag}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TryDeclineTreasureHighLow failed (attempt={attemptIndex}).");
            diag = $"处理 TreasureHighLow 异常: {ex.Message}";
            return false;
        }
    }

    private readonly struct AddonButtonCandidate(AtkComponentButton* button, uint nodeId, bool isEnabled, string text)
    {
        public AtkComponentButton* Button { get; } = button;
        public uint NodeId { get; } = nodeId;
        public bool IsEnabled { get; } = isEnabled;
        public string Text { get; } = text;
    }

    private static string ExtractButtonLabel(AtkComponentButton* btn)
    {
        if (btn == null)
        {
            return string.Empty;
        }

        var text = btn->ButtonTextNode != null
            ? ReadCString(btn->ButtonTextNode->NodeText.StringPtr).Trim()
            : string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            text = ExtractAllTextFromComponent(&btn->AtkComponentBase, maxDepth: 3).Trim();
        }

        return text;
    }

    private static void CollectVisibleButtonsFromUld(
        AtkUldManager* uld,
        List<AddonButtonCandidate> results,
        int depth,
        int maxDepth)
    {
        if (uld == null || depth > maxDepth || uld->NodeList == null)
        {
            return;
        }

        var count = uld->NodeListCount;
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

            if (comp->GetComponentType() == ComponentType.Button)
            {
                var btn = (AtkComponentButton*)comp;
                var text = ExtractButtonLabel(btn);
                results.Add(new AddonButtonCandidate(btn, node->NodeId, btn->IsEnabled, text));
                continue;
            }

            if (depth < maxDepth)
            {
                CollectVisibleButtonsFromUld(&comp->UldManager, results, depth + 1, maxDepth);
            }
        }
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

    public IGameObject? FindDeliveryMoogle(float maxRange = DungeonScanRadius)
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

                if (obj is IPlayerCharacter || obj.ObjectKind is ObjectKind.BattleNpc or ObjectKind.Companion)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (!ContainsAnyKeyword(name, MoogleKeywords) || ContainsAnyKeyword(name, MoogleExcludeKeywords))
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
            _log.Error(ex, "FindDeliveryMoogle failed.");
        }

        return best;
    }

    public IGameObject? FindMarketBoard(float maxRange = DungeonScanRadius)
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

                if (obj is IPlayerCharacter || obj.ObjectKind is ObjectKind.BattleNpc or ObjectKind.Companion)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (!ContainsAnyKeyword(name, MarketBoardKeywords))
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
            _log.Error(ex, "FindMarketBoard failed.");
        }

        return best;
    }

    public bool IsItemSearchOpen() => IsAddonOpen("ItemSearch");

    public bool IsItemSearchReady()
    {
        try
        {
            return GenericHelpers.TryGetAddonByName<AddonItemSearch>("ItemSearch", out var addon) &&
                   addon != null &&
                   GenericHelpers.IsAddonReady(&addon->AtkUnitBase) &&
                   addon->AtkUnitBase.IsVisible;
        }
        catch
        {
            return false;
        }
    }

    public bool IsItemSearchResultOpen() => IsAddonOpen("ItemSearchResult");

    public bool IsAnyMarketAddonOpen() => IsItemSearchOpen() || IsItemSearchResultOpen();

    public bool CloseMarketAddons()
    {
        var closed = false;
        closed |= TryCloseAddonByName("ItemSearchResult");
        closed |= TryCloseAddonByName("ItemSearch");
        return closed;
    }

    public int GetMarketSearchResultCount()
    {
        var count = 0;

        try
        {
            var agent = AgentItemSearch.Instance();
            if (agent != null && agent->ItemCount > 0)
            {
                count = (int)agent->ItemCount;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Failed to read AgentItemSearch.ItemCount.");
        }

        if (count > 0)
        {
            return count;
        }

        try
        {
            if (GenericHelpers.TryGetAddonByName<AddonItemSearch>("ItemSearch", out var addon) &&
                addon != null &&
                GenericHelpers.IsAddonReady(&addon->AtkUnitBase) &&
                addon->AtkUnitBase.IsVisible)
            {
                count = CountVisibleListRows(&addon->AtkUnitBase);
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Failed to read ItemSearch visible list count.");
        }

        return count;
    }

    public bool TryFocusAndRunMarketSearch(string pureItemName, int attemptNumber, out string detail)
    {
        detail = string.Empty;

        if (string.IsNullOrWhiteSpace(pureItemName))
        {
            detail = "道具名为空";
            return false;
        }

        try
        {
            if (!GenericHelpers.TryGetAddonByName<AddonItemSearch>("ItemSearch", out var addon) ||
                addon == null ||
                !GenericHelpers.IsAddonReady(&addon->AtkUnitBase) ||
                !addon->AtkUnitBase.IsVisible)
            {
                detail = "ItemSearch 窗口尚未就绪";
                return false;
            }

            var targetName = pureItemName.Trim();
            var textInput = addon->SearchTextInput;

            // 1. Focus the search text input node before setting text.
            if (textInput != null)
            {
                addon->AtkUnitBase.SetComponentFocusNode(&textInput->AtkComponentInputBase.AtkComponentBase);
                if (textInput->OwnerNode != null)
                {
                    addon->AtkUnitBase.SetFocusNode((AtkResNode*)textInput->OwnerNode, true, 0);
                }

                textInput->SetText(targetName);
            }
            else
            {
                TrySetFirstVisibleTextInput(&addon->AtkUnitBase, targetName);
            }

            // 2. Also sync AddonItemSearch.SearchText Utf8String so RunSearch uses the exact pure item name.
            addon->SearchText.SetString(targetName);

            // 3. Execute search via native RunSearch(false); on retries, apply fallback triggers if needed.
            if (attemptNumber <= 1)
            {
                addon->RunSearch(false);
                detail = "RunSearch(false)";
            }
            else if (attemptNumber == 2)
            {
                addon->RunSearch(false);
                var agent = AgentItemSearch.Instance();
                if (agent == null || agent->ItemCount == 0)
                {
                    addon->RunSearch(true);
                    Callback.Fire(&addon->AtkUnitBase, true, 0);
                    detail = "RunSearch(false) + RunSearch(true)/Callback(0)";
                }
                else
                {
                    detail = "RunSearch(false)";
                }
            }
            else
            {
                addon->RunSearch(false);
                addon->RunSearch(true);
                Callback.Fire(&addon->AtkUnitBase, true, 16, targetName);
                Callback.Fire(&addon->AtkUnitBase, true, 0);
                detail = "RunSearch + Callback(16/0) 兜底重试";
            }

            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TryFocusAndRunMarketSearch failed for '{pureItemName}' (attempt {attemptNumber}).");
            detail = $"异常: {ex.Message}";
            return false;
        }
    }

    public bool TrySelectMarketSearchResult(uint itemId, string pureItemName, out int selectedIndex)
    {
        selectedIndex = -1;

        try
        {
            if (IsItemSearchResultOpen())
            {
                selectedIndex = 0;
                return true;
            }

            if (!GenericHelpers.TryGetAddonByName<AddonItemSearch>("ItemSearch", out var addon) ||
                addon == null ||
                !GenericHelpers.IsAddonReady(&addon->AtkUnitBase) ||
                !addon->AtkUnitBase.IsVisible)
            {
                return false;
            }

            // 1. Prefer exact ItemId lookup in AgentItemSearch.ItemBuffer.
            if (itemId != 0)
            {
                var agent = AgentItemSearch.Instance();
                if (agent != null && agent->ItemCount > 0)
                {
                    var idx = FindItemIndexInBuffer(agent->ItemBuffer, (int)agent->ItemCount, itemId);
                    if (idx >= 0)
                    {
                        Callback.Fire(&addon->AtkUnitBase, true, 5, idx);
                        selectedIndex = idx;
                        return true;
                    }
                }
            }

            // 2. Fallback: exact pure item name match (then contains match) in ItemSearch result list.
            if (!string.IsNullOrWhiteSpace(pureItemName))
            {
                var targetName = pureItemName.Trim();
                if (TryClickMatchingListRow(&addon->AtkUnitBase, targetName, callbackType: 5, out selectedIndex))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TrySelectMarketSearchResult failed for ItemId={itemId}, Name='{pureItemName}'.");
        }

        return false;
    }

    public bool TrySearchMarketItem(uint itemId, string exactItemName)
    {
        if (IsItemSearchResultOpen())
        {
            return true;
        }

        if (TrySelectMarketSearchResult(itemId, exactItemName, out _))
        {
            return true;
        }

        return TryFocusAndRunMarketSearch(exactItemName, attemptNumber: 1, out _);
    }

    public void GetOwnRetainerIdentities(out HashSet<ulong> ownRetainerIds, out HashSet<string> ownRetainerNames)
    {
        ownRetainerIds = [];
        ownRetainerNames = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            var rm = RetainerManager.Instance();
            if (rm == null)
            {
                return;
            }

            var retainers = rm->Retainers;
            for (var i = 0; i < retainers.Length; i++)
            {
                var ret = retainers[i];
                if (ret.RetainerId != 0)
                {
                    ownRetainerIds.Add(ret.RetainerId);
                }

                var name = DecodeFixedUtf8String(ret.Name);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    ownRetainerNames.Add(name);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "GetOwnRetainerIdentities failed.");
        }
    }

    public bool TryBuyLowestMarketListing(int maxUnitPrice, out int unitPrice, out bool exceededMaxPrice) =>
        TryBuyLowestMarketListing(maxUnitPrice, 0, out unitPrice, out exceededMaxPrice, out _, out _, out _, out _);

    public bool TryBuyLowestMarketListing(
        int maxUnitPrice,
        out int unitPrice,
        out bool exceededMaxPrice,
        out MarketBuyAttemptStatus status,
        out string diagnostic) =>
        TryBuyLowestMarketListing(maxUnitPrice, 0, out unitPrice, out exceededMaxPrice, out _, out _, out status, out diagnostic);

    public bool TryBuyLowestMarketListing(
        int maxUnitPrice,
        int startIndex,
        out int unitPrice,
        out bool exceededMaxPrice,
        out int clickedListingIndex,
        out int skippedOwnRetainerCount,
        out MarketBuyAttemptStatus status,
        out string diagnostic)
    {
        unitPrice = 0;
        exceededMaxPrice = false;
        clickedListingIndex = -1;
        skippedOwnRetainerCount = 0;
        status = MarketBuyAttemptStatus.WaitingForListings;
        diagnostic = string.Empty;

        try
        {
            if (!GenericHelpers.TryGetAddonByName<AddonItemSearchResult>("ItemSearchResult", out var resultAddon) ||
                resultAddon == null ||
                !GenericHelpers.IsAddonReady(&resultAddon->AtkUnitBase) ||
                !resultAddon->AtkUnitBase.IsVisible)
            {
                ReadInfoProxyMarketState(out var earlyProxyWaiting, out var earlyProxyCount);
                diagnostic = $"ItemSearchResult 窗口尚未就绪 (proxyWaiting={earlyProxyWaiting}, proxyCount={earlyProxyCount}, resultsLen=0)";
                return false;
            }

            var uiList = ResolveMarketResultsList(resultAddon);
            var resultsLen = uiList != null ? uiList->ListLength : 0;
            if (uiList == null || resultsLen <= 0)
            {
                ReadInfoProxyMarketState(out var emptyProxyWaiting, out var emptyProxyCount);
                status = !emptyProxyWaiting && emptyProxyCount == 0
                    ? MarketBuyAttemptStatus.NoListings
                    : MarketBuyAttemptStatus.WaitingForListings;
                var reason = emptyProxyWaiting
                    ? "服务器正在返回挂单列表"
                    : "挂单列表尚未填充或当前暂无在售挂单";
                diagnostic = $"{reason} (proxyWaiting={emptyProxyWaiting}, proxyCount={emptyProxyCount}, resultsLen={resultsLen})";
                return false;
            }

            GetOwnRetainerIdentities(out var ownRetainerIds, out var ownRetainerNames);

            var proxy = InfoProxyItemSearch.Instance();
            var proxyWaiting = proxy != null && proxy->WaitingForListings;
            var proxyCount = proxy != null ? (int)proxy->ListingCount : 0;
            var proxyValidCount = proxy != null && !proxyWaiting && proxyCount > 0
                ? Math.Min(proxyCount, proxy->Listings.Length)
                : 0;

            var maxRows = proxyValidCount > 0
                ? Math.Min(proxyValidCount, resultsLen)
                : Math.Min(resultsLen, 100);

            var effectiveStart = Math.Max(0, startIndex);
            if (effectiveStart >= maxRows)
            {
                status = proxyWaiting ? MarketBuyAttemptStatus.WaitingForListings : MarketBuyAttemptStatus.NoListings;
                diagnostic = $"起始挂单项 #{effectiveStart + 1} 已超出当前可见挂单数 {maxRows} (proxyWaiting={proxyWaiting}, proxyCount={proxyCount})";
                return false;
            }

            var sawUnreadyRenderer = false;
            var lastRawRowText = string.Empty;

            for (var idx = effectiveStart; idx < maxRows; idx++)
            {
                if (IsOwnRetainerListingRow(proxy, proxyValidCount, uiList, idx, ownRetainerIds, ownRetainerNames))
                {
                    skippedOwnRetainerCount++;
                    continue;
                }

                if (!TryReadMarketRowPrice(
                        proxy,
                        proxyValidCount,
                        uiList,
                        idx,
                        out var rowPrice,
                        out var priceSource,
                        out var rawRowText,
                        out var hasRenderer))
                {
                    if (!string.IsNullOrWhiteSpace(rawRowText))
                    {
                        lastRawRowText = rawRowText;
                    }

                    if (maxUnitPrice <= 0 && hasRenderer)
                    {
                        Callback.Fire(&resultAddon->AtkUnitBase, true, 2, idx);
                        clickedListingIndex = idx;
                        status = MarketBuyAttemptStatus.ClickedPurchase;
                        diagnostic = $"未解析到单价但无价格上限限制，已直接点击购买第 {idx + 1} 项 (skippedOwn={skippedOwnRetainerCount})";
                        _log.Information($"[MarketBoard] Price parse empty but maxUnitPrice=0; clicked listing #{idx} (skippedOwn={skippedOwnRetainerCount}).");
                        return true;
                    }

                    sawUnreadyRenderer = !hasRenderer || (string.IsNullOrWhiteSpace(rawRowText) && proxyWaiting);
                    var diagFields = $"row={idx + 1}, skippedOwn={skippedOwnRetainerCount}, proxyWaiting={proxyWaiting}, proxyCount={proxyCount}, resultsLen={resultsLen}, rawRowText=[{lastRawRowText}]";
                    if (sawUnreadyRenderer)
                    {
                        status = MarketBuyAttemptStatus.WaitingForListings;
                        diagnostic = $"挂单行渲染组件尚未就绪 ({diagFields})";
                    }
                    else
                    {
                        status = MarketBuyAttemptStatus.PriceParseFailed;
                        diagnostic = $"未能提取第 {idx + 1} 项有效单价 ({diagFields})";
                    }

                    return false;
                }

                unitPrice = rowPrice;
                var fullDiagFields = $"row={idx + 1}, skippedOwn={skippedOwnRetainerCount}, proxyWaiting={proxyWaiting}, proxyCount={proxyCount}, resultsLen={resultsLen}, rawRowText=[{rawRowText}]";
                if (maxUnitPrice > 0 && unitPrice > maxUnitPrice)
                {
                    exceededMaxPrice = true;
                    status = MarketBuyAttemptStatus.ExceededMaxPrice;
                    diagnostic = $"当前最低可购单价 {unitPrice:N0} 金币（第 {idx + 1} 项，跳过自己雇员 {skippedOwnRetainerCount} 条）高于设定上限 {maxUnitPrice:N0} 金币（来源: {priceSource}, {fullDiagFields}）";
                    _log.Information($"[MarketBoard] Lowest eligible unit price {unitPrice:N0} at #{idx} exceeded maxUnitPrice {maxUnitPrice:N0} (skippedOwn={skippedOwnRetainerCount}, source={priceSource}).");
                    return false;
                }

                Callback.Fire(&resultAddon->AtkUnitBase, true, 2, idx);
                clickedListingIndex = idx;
                status = MarketBuyAttemptStatus.ClickedPurchase;
                diagnostic = $"已点击购买第 {idx + 1} 项，单价 {unitPrice:N0} 金币（跳过自己雇员 {skippedOwnRetainerCount} 条，来源: {priceSource}）";
                _log.Information($"[MarketBoard] Clicked listing #{idx} at unitPrice={unitPrice:N0} (skippedOwn={skippedOwnRetainerCount}, maxUnitPrice={maxUnitPrice:N0}, source={priceSource}).");
                return true;
            }

            status = MarketBuyAttemptStatus.NoListings;
            diagnostic = $"从第 {effectiveStart + 1} 项起无可用他方挂单（已跳过自己雇员挂单 {skippedOwnRetainerCount} 条，共 {maxRows} 条）";
            return false;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryBuyLowestMarketListing failed.");
            status = MarketBuyAttemptStatus.PriceParseFailed;
            ReadInfoProxyMarketState(out var errProxyWaiting, out var errProxyCount);
            diagnostic = $"读取或点击挂单异常: {ex.Message} (proxyWaiting={errProxyWaiting}, proxyCount={errProxyCount})";
            return false;
        }
    }

    public bool TryReadMarketRemainingSummary(
        int maxUnitPrice,
        out int lowestRemainingPrice,
        out int remainingAffordableCount,
        bool skipFirstListing) =>
        TryReadMarketRemainingSummary(
            maxUnitPrice,
            out lowestRemainingPrice,
            out remainingAffordableCount,
            startIndex: skipFirstListing ? 1 : 0);

    public bool TryReadMarketRemainingSummary(
        int maxUnitPrice,
        out int lowestRemainingPrice,
        out int remainingAffordableCount,
        int startIndex = 0)
    {
        lowestRemainingPrice = 0;
        remainingAffordableCount = 0;

        try
        {
            var effectiveStart = Math.Max(0, startIndex);
            GetOwnRetainerIdentities(out var ownRetainerIds, out var ownRetainerNames);

            AddonItemSearchResult* readyAddon = null;
            AtkComponentList* uiList = null;
            if (GenericHelpers.TryGetAddonByName<AddonItemSearchResult>("ItemSearchResult", out var resultAddon) &&
                resultAddon != null &&
                GenericHelpers.IsAddonReady(&resultAddon->AtkUnitBase) &&
                resultAddon->AtkUnitBase.IsVisible)
            {
                readyAddon = resultAddon;
                uiList = ResolveMarketResultsList(readyAddon);
            }

            // 1. Primary path: InfoProxyItemSearch bounded strictly to proxy->ListingCount
            var proxy = InfoProxyItemSearch.Instance();
            if (proxy != null && !proxy->WaitingForListings && proxy->ListingCount > 0)
            {
                var listings = proxy->Listings;
                var validCount = Math.Min((int)proxy->ListingCount, listings.Length);
                if (effectiveStart < validCount)
                {
                    for (var i = effectiveStart; i < validCount; i++)
                    {
                        if (IsOwnRetainerListingRow(proxy, validCount, uiList, i, ownRetainerIds, ownRetainerNames))
                        {
                            continue;
                        }

                        var rawPrice = listings[i].UnitPrice;
                        if (rawPrice == 0 || rawPrice > int.MaxValue)
                        {
                            continue;
                        }

                        var price = (int)rawPrice;
                        if (lowestRemainingPrice == 0 || price < lowestRemainingPrice)
                        {
                            lowestRemainingPrice = price;
                        }

                        if (maxUnitPrice <= 0 || price <= maxUnitPrice)
                        {
                            remainingAffordableCount++;
                        }
                    }

                    if (lowestRemainingPrice > 0)
                    {
                        return true;
                    }
                }
            }

            // 2. Fallback path: scan AddonItemSearchResult->Results rows
            if (uiList != null && uiList->ItemRendererList != null)
            {
                var rowCount = Math.Min(uiList->ListLength, 32);
                for (var i = effectiveStart; i < rowCount; i++)
                {
                    if (IsOwnRetainerListingRow(null, 0, uiList, i, ownRetainerIds, ownRetainerNames))
                    {
                        continue;
                    }

                    var renderer = uiList->ItemRendererList[i].AtkComponentListItemRenderer;
                    if (renderer == null)
                    {
                        continue;
                    }

                    var candidates = ExtractNumericCandidatesFromComponent(&renderer->AtkComponentButton.AtkComponentBase, maxDepth: 4);
                    var rowUnitPrice = 0;
                    foreach (var candidate in candidates)
                    {
                        if (candidate >= 10 && (rowUnitPrice == 0 || candidate < rowUnitPrice))
                        {
                            rowUnitPrice = candidate;
                        }
                    }

                    if (rowUnitPrice <= 0)
                    {
                        continue;
                    }

                    if (lowestRemainingPrice == 0 || rowUnitPrice < lowestRemainingPrice)
                    {
                        lowestRemainingPrice = rowUnitPrice;
                    }

                    if (maxUnitPrice <= 0 || rowUnitPrice <= maxUnitPrice)
                    {
                        remainingAffordableCount++;
                    }
                }

                return lowestRemainingPrice > 0;
            }

            return false;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryReadMarketRemainingSummary failed.");
            return false;
        }
    }

    public string DescribeNearbyInteractables(float maxRange = 60f)
    {
        var playerPos = GetPlayerPosition();
        var items = new List<(string Label, float Distance)>();

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid() || !obj.IsTargetable)
                {
                    continue;
                }

                if (obj is IPlayerCharacter || obj.ObjectKind is ObjectKind.BattleNpc or ObjectKind.Companion)
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist > maxRange)
                {
                    continue;
                }

                var name = string.IsNullOrWhiteSpace(obj.Name.TextValue) ? "(无名)" : obj.Name.TextValue;
                items.Add(($"{name}[{obj.ObjectKind},{dist:F1}m]", dist));
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "DescribeNearbyInteractables failed.");
        }

        if (items.Count == 0)
        {
            return "周围 60m 无可交互 NPC/物体";
        }

        items.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return string.Join("；", items.Take(8).Select(static i => i.Label));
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

    public bool IsSaddlebagWindowOpen()
    {
        return IsAddonVisibleAndReady("InventoryBuddy") || IsAddonVisibleAndReady("InventoryBuddy2");
    }

    public bool TryOpenSaddlebag(bool preferAgentFallback = false)
    {
        try
        {
            if (IsSaddlebagWindowOpen())
            {
                return true;
            }

            if (_condition[ConditionFlag.InCombat] ||
                _condition[ConditionFlag.Casting] ||
                _condition[ConditionFlag.Casting87] ||
                _condition[ConditionFlag.BetweenAreas] ||
                _condition[ConditionFlag.BetweenAreas51] ||
                _condition[ConditionFlag.OccupiedInEvent] ||
                _condition[ConditionFlag.Occupied33] ||
                IsAnyMarketAddonOpen() ||
                IsMailWindowOpen())
            {
                return false;
            }

            if (!preferAgentFallback && TryOpenSaddlebagViaMainCommand())
            {
                return true;
            }

            if (TryOpenSaddlebagViaAgent())
            {
                return true;
            }

            if (preferAgentFallback && TryOpenSaddlebagViaMainCommand())
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryOpenSaddlebag failed.");
        }

        return false;
    }

    public bool CloseSaddlebagWindow()
    {
        var closed = false;
        try
        {
            closed |= TryCloseAddonByName("ContextMenu");
            closed |= TryCloseAddonByName("InventoryBuddy2");
            closed |= TryCloseAddonByName("InventoryBuddy");
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "CloseSaddlebagWindow failed.");
        }

        return closed;
    }

    public bool IsContextMenuOpen() => IsAddonVisibleAndReady("ContextMenu");

    public bool CloseContextMenu() => TryCloseAddonByName("ContextMenu");

    public bool TryMoveItemBetweenBagAndSaddlebagViaContext(
        InventoryType srcContainer,
        ushort srcSlot,
        bool toSaddlebag,
        out bool menuClicked,
        out string diag)
    {
        menuClicked = false;
        diag = string.Empty;

        try
        {
            // 1. If ContextMenu is open and ready, scan entries via PopupMenu (with UldManager/AtkValues fallback) and fire callback.
            if (GenericHelpers.TryGetAddonByName<AddonContextMenu>("ContextMenu", out var ctx) &&
                ctx != null &&
                ctx->AtkUnitBase.IsVisible &&
                GenericHelpers.IsAddonReady(&ctx->AtkUnitBase))
            {
                var entries = ReadContextMenuEntries(ctx);
                if (entries.Count == 0 || entries.All(static e => string.IsNullOrWhiteSpace(e)))
                {
                    diag = "ContextMenu 已打开但菜单项文本尚未填充";
                    return false;
                }

                var primaryKeywords = toSaddlebag ? SaddlebagStorePrimaryKeywords : SaddlebagRetrievePrimaryKeywords;
                var fallbackKeywords = toSaddlebag ? SaddlebagStoreFallbackKeywords : SaddlebagRetrieveFallbackKeywords;

                var matchedIndex = -1;
                for (var i = 0; i < entries.Count; i++)
                {
                    var text = entries[i];
                    if (string.IsNullOrWhiteSpace(text) || ContainsAnyKeyword(text, ContextMenuExcludeKeywords))
                    {
                        continue;
                    }

                    if (ContainsAnyKeyword(text, primaryKeywords))
                    {
                        matchedIndex = i;
                        break;
                    }
                }

                if (matchedIndex < 0)
                {
                    for (var i = 0; i < entries.Count; i++)
                    {
                        var text = entries[i];
                        if (string.IsNullOrWhiteSpace(text) || ContainsAnyKeyword(text, ContextMenuExcludeKeywords))
                        {
                            continue;
                        }

                        if (ContainsAnyKeyword(text, fallbackKeywords))
                        {
                            matchedIndex = i;
                            break;
                        }
                    }
                }

                var formattedEntries = string.Join(" | ", entries.Select(static (t, idx) => $"#{idx}:{t}"));
                if (matchedIndex >= 0)
                {
                    var matchedText = entries[matchedIndex];
                    Callback.Fire(&ctx->AtkUnitBase, true, 0, matchedIndex, 0u, 0, 0);
                    menuClicked = true;
                    diag = $"已点击右键菜单 #{matchedIndex} [{matchedText}] (container={srcContainer}, slot={srcSlot})";
                    _log.Information($"[SaddlebagContext] {diag}; entries=[{formattedEntries}]");
                    return true;
                }

                diag = $"右键菜单未匹配到{(toSaddlebag ? "放入陆行鸟鞍囊" : "放回背包")}项 (container={srcContainer}, slot={srcSlot}, entries=[{formattedEntries}])";
                _log.Warning($"[SaddlebagContext] {diag}");
                ctx->AtkUnitBase.Close(true);
                return false;
            }

            // If ContextMenu is visible but still finishing transition/readiness, wait until next tick.
            if (IsAddonOpen("ContextMenu"))
            {
                diag = "ContextMenu 正在加载中";
                return true;
            }

            // 2. ContextMenu is not open -> open it for the target slot via official AgentInventoryContext.
            var agent = AgentInventoryContext.Instance();
            if (agent == null)
            {
                diag = "AgentInventoryContext.Instance() 为空";
                return false;
            }

            var addonId = ResolveInventoryContextAddonId(srcContainer);
            agent->OpenForItemSlot(srcContainer, srcSlot, 0, addonId);
            diag = $"已打开槽位右键菜单 (container={srcContainer}, slot={srcSlot}, addonId={addonId})";
            _log.Debug($"[SaddlebagContext] {diag}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TryMoveItemBetweenBagAndSaddlebagViaContext failed (container={srcContainer}, slot={srcSlot}, toSaddlebag={toSaddlebag}).");
            diag = $"右键菜单异常: {ex.Message}";
            TryCloseAddonByName("ContextMenu");
            return false;
        }
    }

    private static ushort ResolveInventoryContextAddonId(InventoryType srcContainer)
    {
        ReadOnlySpan<string> addonPriority = srcContainer is InventoryType.SaddleBag2 or InventoryType.PremiumSaddleBag2
            ? ["InventoryBuddy2", "InventoryBuddy", "InventoryLarge", "InventoryExpansion", "Inventory"]
            : ["InventoryBuddy", "InventoryBuddy2", "InventoryLarge", "InventoryExpansion", "Inventory"];

        foreach (var addonName in addonPriority)
        {
            try
            {
                if (GenericHelpers.TryGetAddonByName<AtkUnitBase>(addonName, out var addon) &&
                    addon != null &&
                    addon->IsVisible &&
                    GenericHelpers.IsAddonReady(addon) &&
                    addon->Id != 0)
                {
                    return addon->Id;
                }
            }
            catch
            {
                // Continue probing fallback addons.
            }
        }

        return 0;
    }

    private static List<string> ReadContextMenuEntries(AddonContextMenu* ctx)
    {
        var entries = new List<string>();
        if (ctx == null)
        {
            return entries;
        }

        var unitBase = &ctx->AtkUnitBase;
        if (unitBase->UldManager.NodeList != null)
        {
            var nodeCount = unitBase->UldManager.NodeListCount;
            for (var n = 0; n < nodeCount; n++)
            {
                var node = unitBase->UldManager.NodeList[n];
                if (node == null || !node->IsVisible() || (int)node->Type < 1000)
                {
                    continue;
                }

                var compNode = (AtkComponentNode*)node;
                if (compNode->Component == null || compNode->Component->GetComponentType() != ComponentType.List)
                {
                    continue;
                }

                var list = (AtkComponentList*)compNode->Component;
                if (list->ListLength <= 0 || list->ItemRendererList == null)
                {
                    continue;
                }

                var cap = Math.Min(list->ListLength, 32);
                for (var i = 0; i < cap; i++)
                {
                    var text = string.Empty;
                    var renderer = list->ItemRendererList[i].AtkComponentListItemRenderer;
                    if (renderer != null)
                    {
                        if (renderer->AtkComponentButton.ButtonTextNode != null)
                        {
                            text = ReadCString(renderer->AtkComponentButton.ButtonTextNode->NodeText.StringPtr).Trim();
                        }

                        if (string.IsNullOrWhiteSpace(text))
                        {
                            text = ExtractAllTextFromComponent(&renderer->AtkComponentButton.AtkComponentBase, maxDepth: 3).Trim();
                        }
                    }

                    entries.Add(text);
                }

                if (entries.Any(static s => !string.IsNullOrWhiteSpace(s)))
                {
                    return entries;
                }

                entries.Clear();
            }
        }

        return entries;
    }

    private bool TryOpenSaddlebagViaMainCommand()
    {
        try
        {
            var actionManager = ActionManager.Instance();
            if (actionManager != null &&
                actionManager->UseAction(ActionType.MainCommand, ChocoboSaddlebagMainCommandId))
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "UseAction(ActionType.MainCommand, 79) failed.");
        }

        return false;
    }

    private bool TryOpenSaddlebagViaAgent()
    {
        try
        {
            var agentModule = AgentModule.Instance();
            if (agentModule != null)
            {
                var agent = agentModule->GetAgentByInternalId(AgentId.InventoryBuddy);
                if (agent != null)
                {
                    agent->Show();
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "AgentId.InventoryBuddy->Show() fallback failed.");
        }

        return false;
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

                var name = obj.Name.TextValue;
                if (!string.IsNullOrWhiteSpace(name) &&
                    (ContainsAnyKeyword(name, DoorKeywords) || ContainsAnyKeyword(name, ExitKeywords)))
                {
                    continue;
                }

                var isTreasure = obj.ObjectKind == ObjectKind.Treasure;
                if (!isTreasure && obj.ObjectKind == ObjectKind.EventObj)
                {
                    isTreasure = !string.IsNullOrWhiteSpace(name) && ContainsAnyKeyword(name, ChestKeywords);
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

    public IGameObject? FindDungeonExitObject(float maxRange = DungeonScanRadius)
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

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist > maxRange || dist >= bestDist)
                {
                    continue;
                }

                var name = obj.Name.TextValue;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (!ContainsAnyKeyword(name, ExitKeywords) ||
                    ContainsAnyKeyword(name, DoorKeywords) ||
                    ContainsAnyKeyword(name, ChestKeywords))
                {
                    continue;
                }

                bestDist = dist;
                best = obj;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindDungeonExitObject failed.");
        }

        return best;
    }

    public Vector3? FindDungeonEntryAdvanceTarget(out bool isSameFloorEventObj, float maxRange = 140f) =>
        FindDungeonEntryAdvanceTarget(
            excludedObjectIds: null,
            out isSameFloorEventObj,
            out _,
            out _,
            out _,
            maxRange);

    public Vector3? FindDungeonEntryAdvanceTarget(
        IReadOnlySet<ulong>? excludedObjectIds,
        out bool isSameFloorEventObj,
        out string targetName,
        out ulong targetObjectId,
        out bool isTargetable,
        float maxRange = 140f)
    {
        isSameFloorEventObj = false;
        targetName = string.Empty;
        targetObjectId = 0;
        isTargetable = false;

        var playerPos = GetPlayerPosition();
        var playerXz = new Vector2(playerPos.X, playerPos.Z);

        IGameObject? bestSameFloor = null;
        var bestSameFloorPriority = int.MaxValue;
        var bestSameFloorDist = float.MaxValue;

        IGameObject? bestFarObjective = null;
        var bestFarPriority = int.MaxValue;
        var bestFarDist = float.MaxValue;

        try
        {
            foreach (var obj in _objectTable)
            {
                if (obj == null || !obj.IsValid())
                {
                    continue;
                }

                if (excludedObjectIds != null && excludedObjectIds.Contains(obj.GameObjectId))
                {
                    continue;
                }

                if (obj.ObjectKind is not (ObjectKind.EventObj or ObjectKind.Treasure))
                {
                    continue;
                }

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (dist > maxRange)
                {
                    continue;
                }

                var name = obj.Name.TextValue?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(name) && ContainsAnyKeyword(name, ExitKeywords))
                {
                    continue;
                }

                var horizDist = Vector2.Distance(playerXz, new Vector2(obj.Position.X, obj.Position.Z));

                // (a) Same-floor non-exit EventObj (|dY| <= 5m): strictly match DungeonEntryTeleporterKeywords only.
                // Never fall back to arbitrary named EventObjs (prevents locking onto [大]/[小] High/Low markers or decorations).
                if (obj.ObjectKind == ObjectKind.EventObj &&
                    MathF.Abs(obj.Position.Y - playerPos.Y) <= 5f &&
                    !string.IsNullOrEmpty(name) &&
                    ContainsAnyKeyword(name, DungeonEntryTeleporterKeywords) &&
                    !ContainsAnyKeyword(name, DungeonEntryExcludeKeywords) &&
                    !ContainsAnyKeyword(name, DoorKeywords) &&
                    !ContainsAnyKeyword(name, ChestKeywords) &&
                    horizDist >= 1.5f)
                {
                    var priority = obj.IsTargetable ? 0 : 1;

                    if (priority < bestSameFloorPriority ||
                        (priority == bestSameFloorPriority && dist < bestSameFloorDist))
                    {
                        bestSameFloor = obj;
                        bestSameFloorPriority = priority;
                        bestSameFloorDist = dist;
                    }
                }

                // (b) Broad-range (up to maxRange, any height) chest / summoning altar / targetable door to determine horizontal advance direction.
                if (horizDist >= 1.5f)
                {
                    var isChest = (obj.ObjectKind == ObjectKind.Treasure ||
                                   (obj.ObjectKind == ObjectKind.EventObj &&
                                    !string.IsNullOrEmpty(name) &&
                                    ContainsAnyKeyword(name, ChestKeywords))) &&
                                  (string.IsNullOrEmpty(name) || !ContainsAnyKeyword(name, DoorKeywords));
                    var isAltar = !isChest &&
                                  obj.ObjectKind == ObjectKind.EventObj &&
                                  !string.IsNullOrEmpty(name) &&
                                  ContainsAnyKeyword(name, AltarKeywords);
                    var isDoor = !isChest &&
                                 !isAltar &&
                                 obj.IsTargetable &&
                                 obj.ObjectKind == ObjectKind.EventObj &&
                                 !string.IsNullOrEmpty(name) &&
                                 ContainsAnyKeyword(name, DoorKeywords) &&
                                 !ContainsAnyKeyword(name, DoorExcludeKeywords);

                    if (isChest || isAltar || isDoor)
                    {
                        var basePriority = (isChest || isAltar) ? 0 : 2;
                        var farPriority = basePriority + (obj.IsTargetable ? 0 : 1);
                        if (farPriority < bestFarPriority ||
                            (farPriority == bestFarPriority && dist < bestFarDist))
                        {
                            bestFarObjective = obj;
                            bestFarPriority = farPriority;
                            bestFarDist = dist;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "FindDungeonEntryAdvanceTarget failed.");
        }

        if (bestSameFloor != null)
        {
            isSameFloorEventObj = true;
            targetName = bestSameFloor.Name.TextValue?.Trim() ?? string.Empty;
            targetObjectId = bestSameFloor.GameObjectId;
            isTargetable = bestSameFloor.IsTargetable;
            return bestSameFloor.Position;
        }

        if (bestFarObjective != null)
        {
            isSameFloorEventObj = false;
            targetName = string.IsNullOrWhiteSpace(bestFarObjective.Name.TextValue)
                ? bestFarObjective.ObjectKind.ToString()
                : bestFarObjective.Name.TextValue.Trim();
            targetObjectId = bestFarObjective.GameObjectId;
            isTargetable = bestFarObjective.IsTargetable;
            return bestFarObjective.Position;
        }

        return null;
    }

    public string DescribeNearbyDungeonObjects(float maxRange = DungeonScanRadius)
    {
        var playerPos = GetPlayerPosition();
        var posPrefix = $"Pos({playerPos.X:F1},{playerPos.Y:F1},{playerPos.Z:F1})";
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
            return $"{posPrefix}；无任何 Treasure/EventObj 对象";
        }

        items.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return $"{posPrefix}；{string.Join("；", items.Take(8).Select(static i => i.Label))}";
    }

    public IBattleChara? FindNearbyHostileEnemy(float maxRange = 50f, bool aggroOnly = false)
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
                                battleChara.StatusFlags.HasFlag(StatusFlags.InCombat) ||
                                (battleChara.TargetObjectId != 0 && battleChara.TargetObjectId != SelfOrDefaultTargetId);

                if (isAggroed)
                {
                    if (dist < bestAggroDist)
                    {
                        bestAggroDist = dist;
                        bestAggroed = battleChara;
                    }
                }
                else if (!aggroOnly && dist < bestAttackableDist)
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

        return aggroOnly ? bestAggroed : (bestAggroed ?? bestAttackable);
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

    private static bool IsAddonVisibleAndReady(string addonName)
    {
        try
        {
            return GenericHelpers.TryGetAddonByName<AtkUnitBase>(addonName, out var addon) &&
                   addon != null &&
                   addon->IsVisible &&
                   GenericHelpers.IsAddonReady(addon);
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

    private static bool TrySetFirstVisibleTextInput(AtkUnitBase* addon, string text)
    {
        if (addon == null || addon->UldManager.NodeList == null)
        {
            return false;
        }

        var count = addon->UldManager.NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000)
            {
                continue;
            }

            var compNode = (AtkComponentNode*)node;
            if (compNode->Component == null || compNode->Component->GetComponentType() != ComponentType.TextInput)
            {
                continue;
            }

            var textInput = (AtkComponentTextInput*)compNode->Component;
            textInput->SetText(text);
            return true;
        }

        return false;
    }

    private static int FindItemIndexInBuffer(uint* buffer, int count, uint targetItemId)
    {
        if (buffer == null || count <= 0 || targetItemId == 0)
        {
            return -1;
        }

        var limit = Math.Min(count, 200);
        for (var i = 0; i < limit; i++)
        {
            if (buffer[i] == targetItemId)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindItemIndexInBuffer(ReadOnlySpan<uint> buffer, int count, uint targetItemId)
    {
        if (count <= 0 || targetItemId == 0)
        {
            return -1;
        }

        var limit = Math.Min(Math.Min(count, buffer.Length), 200);
        for (var i = 0; i < limit; i++)
        {
            if (buffer[i] == targetItemId)
            {
                return i;
            }
        }

        return -1;
    }

    private static int CountVisibleListRows(AtkUnitBase* addon)
    {
        if (addon == null || addon->UldManager.NodeList == null)
        {
            return 0;
        }

        var maxRows = 0;
        var count = addon->UldManager.NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000)
            {
                continue;
            }

            var compNode = (AtkComponentNode*)node;
            if (compNode->Component == null || compNode->Component->GetComponentType() != ComponentType.List)
            {
                continue;
            }

            var list = (AtkComponentList*)compNode->Component;
            if (list->ListLength > maxRows)
            {
                maxRows = list->ListLength;
            }
        }

        return maxRows;
    }

    private static bool TryClickMatchingListRow(AtkUnitBase* addon, string targetName, int callbackType, out int matchedIndex)
    {
        matchedIndex = -1;
        if (addon == null || addon->UldManager.NodeList == null)
        {
            return false;
        }

        var count = addon->UldManager.NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (int)node->Type < 1000)
            {
                continue;
            }

            var compNode = (AtkComponentNode*)node;
            if (compNode->Component == null || compNode->Component->GetComponentType() != ComponentType.List)
            {
                continue;
            }

            var list = (AtkComponentList*)compNode->Component;
            if (list->ListLength <= 0 || list->ItemRendererList == null)
            {
                continue;
            }

            var maxScan = Math.Min(list->ListLength, 64);
            var containsFallback = -1;

            for (var rowIdx = 0; rowIdx < maxScan; rowIdx++)
            {
                var renderer = list->ItemRendererList[rowIdx].AtkComponentListItemRenderer;
                if (renderer == null)
                {
                    continue;
                }

                var rowText = ExtractAllTextFromComponent(&renderer->AtkComponentButton.AtkComponentBase).Trim();
                if (string.IsNullOrWhiteSpace(rowText))
                {
                    continue;
                }

                if (string.Equals(rowText, targetName, StringComparison.Ordinal))
                {
                    Callback.Fire(addon, true, callbackType, rowIdx);
                    matchedIndex = rowIdx;
                    return true;
                }

                if (containsFallback < 0 && rowText.Contains(targetName, StringComparison.Ordinal))
                {
                    containsFallback = rowIdx;
                }
            }

            if (containsFallback >= 0)
            {
                Callback.Fire(addon, true, callbackType, containsFallback);
                matchedIndex = containsFallback;
                return true;
            }
        }

        return false;
    }

    private static void ReadInfoProxyMarketState(out bool proxyWaiting, out int proxyCount)
    {
        proxyWaiting = false;
        proxyCount = 0;

        try
        {
            var proxy = InfoProxyItemSearch.Instance();
            if (proxy != null)
            {
                proxyWaiting = proxy->WaitingForListings;
                proxyCount = (int)proxy->ListingCount;
            }
        }
        catch
        {
            proxyWaiting = false;
            proxyCount = 0;
        }
    }

    private static string DecodeFixedUtf8String(ReadOnlySpan<byte> buffer)
    {
        var len = 0;
        while (len < buffer.Length && buffer[len] != 0)
        {
            len++;
        }

        return len <= 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(buffer[..len]).Trim();
    }

    private static AtkComponentList* ResolveMarketResultsList(AddonItemSearchResult* resultAddon)
    {
        if (resultAddon == null)
        {
            return null;
        }

        if (resultAddon->Results != null && resultAddon->Results->ListLength > 0)
        {
            return resultAddon->Results;
        }

        var uldNodeList = resultAddon->AtkUnitBase.UldManager.NodeList;
        if (uldNodeList != null)
        {
            var count = resultAddon->AtkUnitBase.UldManager.NodeListCount;
            for (var i = 0; i < count; i++)
            {
                var node = uldNodeList[i];
                if (node == null || !node->IsVisible() || (int)node->Type < 1000)
                {
                    continue;
                }

                var compNode = (AtkComponentNode*)node;
                if (compNode->Component != null && compNode->Component->GetComponentType() == ComponentType.List)
                {
                    var list = (AtkComponentList*)compNode->Component;
                    if (list->ListLength > 0)
                    {
                        return list;
                    }
                }
            }
        }

        return resultAddon->Results;
    }

    private static bool IsOwnRetainerListingRow(
        InfoProxyItemSearch* proxy,
        int proxyValidCount,
        AtkComponentList* uiList,
        int rowIndex,
        HashSet<ulong> ownRetainerIds,
        HashSet<string> ownRetainerNames)
    {
        if (ownRetainerIds.Count == 0 && ownRetainerNames.Count == 0)
        {
            return false;
        }

        if (proxy != null && rowIndex >= 0 && rowIndex < proxyValidCount)
        {
            try
            {
                var item = proxy->Listings[rowIndex];
                if (ownRetainerIds.Count > 0 && item.RetainerId != 0 && ownRetainerIds.Contains(item.RetainerId))
                {
                    return true;
                }
            }
            catch
            {
                // Fall back to UI row text inspection below.
            }
        }

        if (ownRetainerNames.Count > 0 &&
            uiList != null &&
            uiList->ItemRendererList != null &&
            rowIndex >= 0 &&
            rowIndex < uiList->ListLength)
        {
            var renderer = uiList->ItemRendererList[rowIndex].AtkComponentListItemRenderer;
            if (renderer != null)
            {
                var parts = new List<string>();
                CollectVisibleTextsFromComponent(&renderer->AtkComponentButton.AtkComponentBase, parts, depth: 0, maxDepth: 4);
                foreach (var part in parts)
                {
                    if (!string.IsNullOrWhiteSpace(part) && ownRetainerNames.Contains(part.Trim()))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool TryReadMarketRowPrice(
        InfoProxyItemSearch* proxy,
        int proxyValidCount,
        AtkComponentList* uiList,
        int rowIndex,
        out int unitPrice,
        out string priceSource,
        out string rawRowText,
        out bool hasRenderer)
    {
        unitPrice = 0;
        priceSource = string.Empty;
        rawRowText = string.Empty;
        hasRenderer = false;

        if (proxy != null && rowIndex >= 0 && rowIndex < proxyValidCount)
        {
            try
            {
                var rawPrice = proxy->Listings[rowIndex].UnitPrice;
                if (rawPrice > 0 && rawPrice <= int.MaxValue)
                {
                    unitPrice = (int)rawPrice;
                    priceSource = "InfoProxyItemSearch";
                    hasRenderer = true;
                    return true;
                }
            }
            catch
            {
                // Fall back to UI row parsing below.
            }
        }

        if (uiList != null &&
            uiList->ItemRendererList != null &&
            rowIndex >= 0 &&
            rowIndex < uiList->ListLength)
        {
            var renderer = uiList->ItemRendererList[rowIndex].AtkComponentListItemRenderer;
            if (renderer != null)
            {
                hasRenderer = true;
                var rowComp = &renderer->AtkComponentButton.AtkComponentBase;
                rawRowText = ExtractAllTextFromComponent(rowComp, maxDepth: 4);
                var candidates = ExtractNumericCandidatesFromComponent(rowComp, maxDepth: 4);
                foreach (var candidate in candidates)
                {
                    if (candidate >= 10 && (unitPrice == 0 || candidate < unitPrice))
                    {
                        unitPrice = candidate;
                    }
                }

                if (unitPrice >= 10)
                {
                    priceSource = "AddonItemSearchResult.Results";
                    return true;
                }
            }
        }

        return false;
    }

    private static string ExtractAllTextFromComponent(AtkComponentBase* comp, int maxDepth = 4)
    {
        if (comp == null || maxDepth < 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        CollectVisibleTextsFromComponent(comp, parts, depth: 0, maxDepth: maxDepth);
        return parts.Count == 0 ? string.Empty : string.Join(" ", parts);
    }

    private static void CollectVisibleTextsFromComponent(
        AtkComponentBase* comp,
        List<string> parts,
        int depth,
        int maxDepth)
    {
        if (comp == null || depth > maxDepth || comp->UldManager.NodeList == null)
        {
            return;
        }

        var count = comp->UldManager.NodeListCount;
        for (var i = 0; i < count; i++)
        {
            var node = comp->UldManager.NodeList[i];
            if (node == null || !node->IsVisible())
            {
                continue;
            }

            if (node->Type == NodeType.Text)
            {
                var textNode = (AtkTextNode*)node;
                var text = ReadCString(textNode->NodeText.StringPtr);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text.Trim());
                }

                continue;
            }

            if (depth < maxDepth && (int)node->Type >= 1000)
            {
                var compNode = (AtkComponentNode*)node;
                if (compNode->Component != null && compNode->Component != comp)
                {
                    CollectVisibleTextsFromComponent(compNode->Component, parts, depth + 1, maxDepth);
                }
            }
        }
    }

    private static List<int> ExtractNumericCandidatesFromComponent(AtkComponentBase* comp, int maxDepth = 4)
    {
        var purePriceValues = new List<int>();
        var fallbackValues = new List<int>();
        if (comp == null || maxDepth < 0)
        {
            return purePriceValues;
        }

        var rawTexts = new List<string>();
        CollectVisibleTextsFromComponent(comp, rawTexts, depth: 0, maxDepth: maxDepth);

        foreach (var raw in rawTexts)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var strippedCurrency = raw.Replace("金币", string.Empty, StringComparison.OrdinalIgnoreCase)
                                      .Replace("gil", string.Empty, StringComparison.OrdinalIgnoreCase);
            var hasLetter = false;
            foreach (var ch in strippedCurrency)
            {
                if (char.IsLetter(ch))
                {
                    hasLetter = true;
                    break;
                }
            }

            var cleaned = strippedCurrency.Replace(",", string.Empty, StringComparison.Ordinal)
                                          .Replace("，", string.Empty, StringComparison.Ordinal)
                                          .Replace(" ", string.Empty, StringComparison.Ordinal)
                                          .Replace("\u00A0", string.Empty, StringComparison.Ordinal);
            if (cleaned.Length == 0)
            {
                continue;
            }

            var targetList = hasLetter ? fallbackValues : purePriceValues;
            foreach (Match match in DigitFragmentRegex.Matches(cleaned))
            {
                if (match.Success &&
                    int.TryParse(match.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed > 0)
                {
                    targetList.Add(parsed);
                }
            }
        }

        foreach (var candidate in purePriceValues)
        {
            if (candidate >= 10)
            {
                return purePriceValues;
            }
        }

        if (fallbackValues.Count > 0)
        {
            purePriceValues.AddRange(fallbackValues);
        }

        return purePriceValues;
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
