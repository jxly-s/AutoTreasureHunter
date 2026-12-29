using System.Diagnostics;
using System.Numerics;
using AutoTreasureHunter.Data;
using AutoTreasureHunter.IPC;
using AutoTreasureHunter.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter.Engine;

public sealed class HuntStateMachine : IDisposable
{
    private const long TickIntervalMs = 250;
    private const uint JumpGeneralActionId = 2;

    private enum MailPackStage
    {
        ClaimForSaddlebag,
        MoveClaimedToSaddlebag,
        ClaimForDecipher,
        CloseMailToDecipher,
        ReopenMailForMainBag,
        ClaimForMainBag,
    }

    private enum MarketPackStage
    {
        BuyForSaddlebag,
        MoveBoughtToSaddlebag,
        BuyForDecipher,
        CloseBoardToDecipher,
        ReopenBoardForMainBag,
        BuyForMainBag,
    }

    private enum SaddlebagDepositOutcome
    {
        Pending,
        FallbackToDirectDecipher,
    }

    private static readonly IReadOnlyDictionary<uint, Vector3> CityMoogleAnchors = new Dictionary<uint, Vector3>
    {
        [129] = new(-83.5f, 18.8f, 10.2f),   // 利姆萨·罗敏萨下层甲板大水晶旁邮差
        [132] = new(30.5f, 2.0f, 34.0f),     // 格里达尼亚新街大水晶旁邮差
        [130] = new(-140.0f, -3.1f, -163.5f),// 乌尔达哈现世回廊大水晶旁邮差
    };

    private static readonly IReadOnlyDictionary<uint, Vector3> CityMarketBoardAnchors = new Dictionary<uint, Vector3>
    {
        [129] = new(-121.0f, 18.0f, 19.5f),  // 利姆萨·罗敏萨下层甲板鹰狮桥市场布告板
        [130] = new(142.0f, 4.0f, -43.0f),   // 乌尔达哈现世回廊蓝玉大道市场布告板
    };

    private readonly Configuration _config;
    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly ICondition _condition;
    private readonly IDataManager _dataManager;
    private readonly ITargetManager _targetManager;
    private readonly IDutyState? _dutyState;
    private readonly IPluginLog _log;

    private readonly TreasureMapResolver _mapResolver;
    private readonly NavigationRouter _nav;
    private readonly LifestreamIpc _lifestream;
    private readonly CombatOrchestrator _combat;
    private readonly PluginDependencyChecker _dependencyChecker;
    private readonly InventoryService _inventory;
    private readonly GearsetService _gearset;
    private readonly GameInteractionService _interaction;
    private readonly NotificationService _notification;
    private readonly StatsService _stats;
    private readonly WatchdogService _watchdog;
    private readonly CrossWorldMarketService _crossWorldMarket;

    private readonly Stopwatch _tickThrottle = Stopwatch.StartNew();

    private HuntState _currentState = HuntState.Idle;
    private HuntState? _pausedFromState;
    private HuntState? _interruptedState;
    private string _lastPauseReason = string.Empty;
    private ResolvedMapTarget? _activeTarget;
    private NearestAetheryteResult? _targetAetheryte;
    private Vector3 _navDestination;

    private DateTime _stateEnteredUtc = DateTime.UtcNow;
    private DateTime _lastActionAttemptUtc = DateTime.MinValue;
    private DateTime _lastMoveIssuedUtc = DateTime.MinValue;
    private DateTime _rescueNudgeUntilUtc = DateTime.MinValue;
    private DateTime _nextActionAllowedAtUtc = DateTime.MinValue;

    // Mail restock transient tracking
    private bool _mailTeleportIssued;
    private bool _mailRestockArrivedAtDestination;
    private DateTime _mailTeleportIssuedUtc = DateTime.MinValue;
    private uint _mailTeleportOriginTerritoryId;
    private bool _mailDiagLogged;
    private bool _wasMailWindowOpen;
    private DateTime _mailWindowOpenedUtc = DateTime.MinValue;
    private DateTime _mailStageEnteredUtc = DateTime.UtcNow;
    private MailPackStage _mailPackStage = MailPackStage.ClaimForSaddlebag;

    // Market board restock transient tracking
    private bool _marketTeleportIssued;
    private DateTime _marketTeleportIssuedUtc = DateTime.MinValue;
    private uint _marketTeleportOriginTerritoryId;
    private bool _marketDiagLogged;
    private bool _wasMarketAddonOpen;
    private DateTime _marketBoardOpenedUtc = DateTime.MinValue;
    private DateTime _marketStageEnteredUtc = DateTime.UtcNow;
    private MarketPackStage _marketPackStage = MarketPackStage.BuyForSaddlebag;
    private int _marketSearchAttempts;
    private bool _marketSearchSubmitted;
    private DateTime _marketSearchSubmittedUtc = DateTime.MinValue;
    private bool _marketSearchResultCountLogged;
    private DateTime _marketResultOpenedUtc = DateTime.MinValue;
    private bool _marketBuyClickedForCurrentStage;
    private bool _marketResultDiagLogged;
    private MarketBuyAttemptStatus _lastMarketBuyStatus = MarketBuyAttemptStatus.WaitingForListings;
    private string _lastMarketBuyDiag = string.Empty;
    private int _marketListingStartIndex;
    private int _marketLastClickedListingIndex = -1;
    private int _marketSameListingClickCount;
    private DateTime _marketLastListingClickUtc = DateTime.MinValue;
    private int _marketLastClickBagCount;

    // Saddlebag window & item sync transient tracking
    private DateTime _saddlebagWindowOpenedUtc = DateTime.MinValue;
    private DateTime _saddlebagOperationStartedUtc = DateTime.MinValue;
    private DateTime _saddlebagMenuClickedUtc = DateTime.MinValue;
    private DateTime _saddlebagSyncConfirmedUtc = DateTime.MinValue;
    private int _saddlebagOpenAttempts;
    private int _saddlebagContextMismatchCount;
    private int _saddlebagWithdrawFailCount;
    private bool _saddlebagMoveDispatched;
    private string _lastSaddlebagContextDiag = string.Empty;
    private bool _saddlebagVerifiedEmptyThisCycle;
    private int _saddlebagProbeFailCount;

    // Safe approach progress / stall fallback tracking
    private ulong _approachTargetObjectId;
    private Vector3 _approachLastCheckPlayerPos;
    private DateTime _approachLastMoveCheckUtc = DateTime.MinValue;
    private int _approachStallCount;

    // Field hunt transient tracking
    private bool _fieldTeleportCompleted;
    private int _chocoboSummonAttempts;
    private DateTime _portalScanStartedUtc = DateTime.MinValue;
    private bool _portalRecordedForCurrentMap;
    private Vector3? _fieldCombatAnchor;
    private bool _fieldLeashReturning;
    private DateTime _fieldLeashStartedUtc = DateTime.MinValue;
    private DateTime _fieldLeashLastMoveUtc = DateTime.MinValue;
    private DateTime _fieldLeashCooldownUntilUtc = DateTime.MinValue;

    // Dungeon transient tracking
    private bool _wasInDungeonCombat;
    private int _dungeonRoomsCleared;
    private bool _dungeonDiagLogged;
    private DateTime? _dutyStartedObservedUtc;
    private bool _dutyWaitStartLogged;
    private Vector3 _dungeonEntryPosition;
    private readonly List<Vector2> _dungeonBlockedEntryDirections = [];
    private readonly HashSet<ulong> _dungeonBlockedEntryObjectIds = [];
    private bool _dungeonHasActiveAdvanceTarget;
    private bool _dungeonActiveAdvanceUseDirect;
    private Vector2 _dungeonActiveAdvanceDir;
    private Vector3 _dungeonActiveAdvanceTargetPos;
    private ulong _dungeonActiveAdvanceObjectId;
    private bool _dungeonActiveAdvanceIsTargetableObj;
    private string _dungeonActiveAdvanceLabel = string.Empty;
    private Vector2 _dungeonAdvanceCheckPosXz;
    private DateTime _dungeonAdvanceProgressTimestampUtc = DateTime.MinValue;
    private DateTime _dungeonLastForwardProbeUtc = DateTime.MinValue;
    private ulong _dungeonObjectiveId;
    private bool _dungeonObjectiveIsAltar;
    private ulong _dungeonExitObjectId;
    private bool _dungeonFullClearRecorded;
    private DateTime? _combatClearSinceUtc;
    private int _lastKnownDungeonChestCount;
    private int _highLowDeclineAttempts;
    private bool _wasHighLowActive;
    private ulong _selectedDoorId;
    private Vector3 _selectedDoorPosition;
    private Vector3 _preDoorPlayerPosition;
    private int _corridorProbeStepIndex;
    private DateTime? _corridorEndReachedUtc;
    private bool _corridorUseDirectMove;
    private bool _corridorDirectFallbackLogged;
    private Vector2 _corridorProgressCheckPosXz;
    private DateTime _corridorProgressTimestampUtc = DateTime.MinValue;
    private DateTime _doorAnimStartedUtc = DateTime.MinValue;

    // Death recovery transient tracking
    private bool _returnHomeDispatched;
    private DateTime _returnHomeDispatchedUtc = DateTime.MinValue;

    // Cross-world market transient tracking
    private uint _cwTargetWorldId;
    private string _cwTargetWorldName = string.Empty;
    private bool _cwLimsaTeleportIssued;
    private bool _cwTravelIssued;
    private DateTime _cwTravelIssuedUtc = DateTime.MinValue;
    private HuntState _cwReturnNextState = HuntState.ResolveMapCoords;
    private bool _cwReturnPauseOnArrival;
    private string _cwReturnAlertTitle = string.Empty;
    private string _cwReturnAlertReason = string.Empty;
    private DateTime _cwUniversalisStartedUtc = DateTime.MinValue;
    private bool _cwMidPurchaseContinuation;
    private int _cwLastObservedBuyPrice;
    private int _cwLastRemainingLowestPrice;
    private int _cwLastRemainingAffordableCount;
    private bool _cwHasRemainingSnapshot;
    private bool _marketFromMailFallback;

    public HuntStateMachine(
        Configuration config,
        IClientState clientState,
        IObjectTable objectTable,
        ICondition condition,
        IDataManager dataManager,
        ITargetManager targetManager,
        IPluginLog log,
        TreasureMapResolver mapResolver,
        VnavmeshIpc vnavmesh,
        LifestreamIpc lifestream,
        CombatOrchestrator combat,
        PluginDependencyChecker dependencyChecker,
        InventoryService inventory,
        GearsetService gearset,
        GameInteractionService interaction,
        NotificationService notification,
        StatsService stats,
        WatchdogService watchdog)
        : this(
            config,
            clientState,
            objectTable,
            condition,
            dataManager,
            targetManager,
            log,
            mapResolver,
            vnavmesh,
            lifestream,
            combat,
            dependencyChecker,
            inventory,
            gearset,
            interaction,
            notification,
            stats,
            watchdog,
            Svc.DutyState)
    {
    }

    public HuntStateMachine(
        Configuration config,
        IClientState clientState,
        IObjectTable objectTable,
        ICondition condition,
        IDataManager dataManager,
        ITargetManager targetManager,
        IPluginLog log,
        TreasureMapResolver mapResolver,
        VnavmeshIpc vnavmesh,
        LifestreamIpc lifestream,
        CombatOrchestrator combat,
        PluginDependencyChecker dependencyChecker,
        InventoryService inventory,
        GearsetService gearset,
        GameInteractionService interaction,
        NotificationService notification,
        StatsService stats,
        WatchdogService watchdog,
        IDutyState? dutyState,
        CrossWorldMarketService? crossWorldMarket = null)
        : this(
            config,
            clientState,
            objectTable,
            condition,
            dataManager,
            targetManager,
            log,
            mapResolver,
            new NavigationRouter(config, vnavmesh, new NavexIpc(Svc.PluginInterface, log)),
            lifestream,
            combat,
            dependencyChecker,
            inventory,
            gearset,
            interaction,
            notification,
            stats,
            watchdog,
            dutyState,
            crossWorldMarket)
    {
    }

    public HuntStateMachine(
        Configuration config,
        IClientState clientState,
        IObjectTable objectTable,
        ICondition condition,
        IDataManager dataManager,
        ITargetManager targetManager,
        IPluginLog log,
        TreasureMapResolver mapResolver,
        NavigationRouter nav,
        LifestreamIpc lifestream,
        CombatOrchestrator combat,
        PluginDependencyChecker dependencyChecker,
        InventoryService inventory,
        GearsetService gearset,
        GameInteractionService interaction,
        NotificationService notification,
        StatsService stats,
        WatchdogService watchdog,
        IDutyState? dutyState,
        CrossWorldMarketService? crossWorldMarket = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clientState);
        ArgumentNullException.ThrowIfNull(objectTable);
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(targetManager);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(mapResolver);
        ArgumentNullException.ThrowIfNull(nav);
        ArgumentNullException.ThrowIfNull(lifestream);
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(dependencyChecker);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(gearset);
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(watchdog);

        _config = config;
        _clientState = clientState;
        _objectTable = objectTable;
        _condition = condition;
        _dataManager = dataManager;
        _targetManager = targetManager;
        _dutyState = dutyState ?? Svc.DutyState;
        _log = log;
        _mapResolver = mapResolver;
        _nav = nav;
        _lifestream = lifestream;
        _combat = combat;
        _dependencyChecker = dependencyChecker;
        _inventory = inventory;
        _gearset = gearset;
        _interaction = interaction;
        _notification = notification;
        _stats = stats;
        _watchdog = watchdog;
        _crossWorldMarket = crossWorldMarket ?? new CrossWorldMarketService(config, objectTable, dataManager, log);
    }

    public HuntState CurrentState => _currentState;

    public string LastPauseReason => _lastPauseReason;

    public ResolvedMapTarget? ActiveTarget => _activeTarget;

    public bool IsRunning => _currentState is not (HuntState.Idle or HuntState.Paused or HuntState.Stopped);

    public bool IsPaused => _currentState == HuntState.Paused;

    public void Start()
    {
        try
        {
            if (!_clientState.IsLoggedIn || _objectTable.LocalPlayer == null)
            {
                _lastPauseReason = "角色尚未登录或未加载完毕，无法启动。";
                _stats.AddLog(_lastPauseReason);
                return;
            }

            var missing = _dependencyChecker.GetMissingDependencies(_config);
            if (missing.Count > 0)
            {
                _lastPauseReason = $"缺少必要联动插件：{string.Join("、", missing)}";
                _stats.AddLog(_lastPauseReason);
                _ = _notification.SendAlertAsync("启动失败：缺少依赖插件", _lastPauseReason);
                return;
            }

            ResetTransientState();
            _lastPauseReason = string.Empty;
            _watchdog.Reset();
            _stats.StartSession();

            var inDungeon = _mapResolver.IsInTreasureDungeon(_clientState.TerritoryType);
            var initialState = inDungeon ? HuntState.DungeonWaitZoneSettle : HuntState.PreCheckGearset;
            var selectedTierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);
            _stats.AddLog(inDungeon
                ? "检测到当前已在宝物库副本内，直接接管副本下底流程。"
                : $"开始自动挖宝流程，目标宝图：{selectedTierInfo.DisplayName} (道具名：{selectedTierInfo.Name}, ItemId：{selectedTierInfo.ItemId})");
            TransitionTo(initialState);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "HuntStateMachine.Start encountered an unexpected exception.");
        }
    }

    public void Pause(string reason)
    {
        try
        {
            var normalizedReason = string.IsNullOrWhiteSpace(reason) ? "用户暂停" : reason.Trim();
            _lastPauseReason = normalizedReason;

            if (!IsRunning)
            {
                return;
            }

            _pausedFromState = _currentState == HuntState.GlobalCombatInterrupt
                ? (_interruptedState ?? HuntState.PreCheckBagAndDurability)
                : _currentState;

            _interruptedState = null;
            SafeHaltAllActions(abortLifestream: true);
            _currentState = HuntState.Paused;
            _watchdog.Reset();
            _stats.StopSession();
            _stats.AddLog($"流程已暂停：{normalizedReason}");
        }
        catch (Exception ex)
        {
            _log.Error(ex, "HuntStateMachine.Pause failed.");
        }
    }

    public void Resume()
    {
        try
        {
            if (_currentState != HuntState.Paused)
            {
                return;
            }

            var missing = _dependencyChecker.GetMissingDependencies(_config);
            if (missing.Count > 0)
            {
                _lastPauseReason = $"缺少必要联动插件：{string.Join("、", missing)}";
                _stats.AddLog(_lastPauseReason);
                return;
            }

            _lastPauseReason = string.Empty;
            _watchdog.Reset();
            _stats.StartSession();

            HuntState targetState;
            if (_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
            {
                targetState = _pausedFromState is >= HuntState.DungeonWaitZoneSettle and <= HuntState.DungeonLeaveDuty
                    ? _pausedFromState.Value
                    : HuntState.DungeonScanRoom;
            }
            else
            {
                targetState = _pausedFromState is not null and not (HuntState.Idle or HuntState.Paused or HuntState.Stopped)
                    ? _pausedFromState.Value
                    : HuntState.PreCheckBagAndDurability;

                if (targetState is >= HuntState.DungeonWaitZoneSettle and <= HuntState.DungeonLeaveDuty)
                {
                    targetState = HuntState.PreCheckBagAndDurability;
                }
            }

            _pausedFromState = null;
            _lastMoveIssuedUtc = DateTime.MinValue;
            _lastActionAttemptUtc = DateTime.MinValue;
            _stats.AddLog($"从暂停状态恢复至：[{targetState.GetDisplayName()}]");
            TransitionTo(targetState);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "HuntStateMachine.Resume failed.");
        }
    }

    public void Stop(string reason)
    {
        StopInternal(reason, abortLifestream: true);
    }

    public void Tick()
    {
        if (!IsRunning)
        {
            return;
        }

        if (_tickThrottle.ElapsedMilliseconds < TickIntervalMs)
        {
            return;
        }

        _tickThrottle.Restart();

        try
        {
            if (!_clientState.IsLoggedIn)
            {
                return;
            }

            // 1. Highest-priority Guard: Death / Wipe Detection
            if (CheckAndTriggerDeathGuard())
            {
                return;
            }

            if (_currentState == HuntState.DeathRecoveryWaitZone)
            {
                TickDeathRecoveryWaitZone();
                CheckWatchdogForCurrentState();
                return;
            }

            if (_currentState == HuntState.DeathRecoveryReturnHome)
            {
                TickDeathRecoveryReturnHome();
                CheckWatchdogForCurrentState();
                return;
            }

            // If watchdog issued a short rescue nudge, let character move briefly before re-pathing.
            if (DateTime.UtcNow < _rescueNudgeUntilUtc)
            {
                return;
            }

            var inDungeon = _mapResolver.IsInTreasureDungeon(_clientState.TerritoryType);

            // 2. Global Guard: Overworld Stray Aggro Combat Interrupt
            // Exclude FieldInteractChest / FieldLootChest / combat states so chest guardian combat
            // transitions cleanly through FieldCombat -> FieldLootChest -> RecordMapDug.
            if (!inDungeon &&
                !IsBetweenAreas() &&
                _condition[ConditionFlag.InCombat] &&
                _currentState is not (
                    HuntState.FieldInteractChest or
                    HuntState.FieldLootChest or
                    HuntState.FieldCombat or
                    HuntState.DungeonCombat or
                    HuntState.GlobalCombatInterrupt))
            {
                _interruptedState = _currentState;
                _stats.AddLog($"野外遭遇敌袭，打断 [{_currentState.GetDisplayName()}] 进入迎战状态。");
                _nav.Stop();
                _lifestream.Abort();
                if (IsMounted())
                {
                    _interaction.Dismount();
                }

                _combat.EngageCombat(_config.EnableBossModAi);
                TransitionTo(HuntState.GlobalCombatInterrupt, resetWatchdogCounter: false, applyActionDelay: false);
                return;
            }

            // 3. Watchdog Guard
            if (CheckWatchdogForCurrentState())
            {
                return;
            }

            // 3.5 Configurable Step Action Delay Gate (keeps combat reactions immediate)
            if (IsActionDelayActive() &&
                _currentState is not (HuntState.FieldCombat or HuntState.DungeonCombat or HuntState.GlobalCombatInterrupt))
            {
                return;
            }

            // 4. Execute State Handler
            switch (_currentState)
            {
                case HuntState.PreCheckGearset:
                    TickPreCheckGearset();
                    break;
                case HuntState.PreCheckBagAndDurability:
                    TickPreCheckBagAndDurability();
                    break;
                case HuntState.PreCheckSelfRepair:
                    TickPreCheckSelfRepair();
                    break;
                case HuntState.RestockCheck:
                    TickRestockCheck();
                    break;
                case HuntState.RestockSaddlebagMove:
                    TickRestockSaddlebagMove();
                    break;
                case HuntState.RestockSaddlebagWaitSync:
                    TickRestockSaddlebagWaitSync();
                    break;
                case HuntState.RestockMailTeleport:
                    TickRestockMailTeleport();
                    break;
                case HuntState.RestockMailNavToMoogle:
                    TickRestockMailNavToMoogle();
                    break;
                case HuntState.RestockMailInteractMoogle:
                    TickRestockMailInteractMoogle();
                    break;
                case HuntState.RestockMailPackFullLoad:
                    TickRestockMailPackFullLoad();
                    break;
                case HuntState.RestockMarketUniversalisQuery:
                    TickRestockMarketUniversalisQuery();
                    break;
                case HuntState.RestockMarketCrossWorldTravel:
                    TickRestockMarketCrossWorldTravel();
                    break;
                case HuntState.RestockMarketTeleport:
                    TickRestockMarketTeleport();
                    break;
                case HuntState.RestockMarketNavToBoard:
                    TickRestockMarketNavToBoard();
                    break;
                case HuntState.RestockMarketInteractBoard:
                    TickRestockMarketInteractBoard();
                    break;
                case HuntState.RestockMarketBuyFullLoad:
                    TickRestockMarketBuyFullLoad();
                    break;
                case HuntState.CrossWorldReturnHome:
                    TickCrossWorldReturnHome();
                    break;
                case HuntState.DecipherMap:
                    TickDecipherMap();
                    break;
                case HuntState.WaitMapSync:
                    TickWaitMapSync();
                    break;
                case HuntState.ResolveMapCoords:
                    TickResolveMapCoords();
                    break;
                case HuntState.FieldTeleportAetheryte:
                    TickFieldTeleportAetheryte();
                    break;
                case HuntState.FieldWaitNavMesh:
                    TickFieldWaitNavMesh();
                    break;
                case HuntState.FieldMoveToSpot:
                    TickFieldMoveToSpot();
                    break;
                case HuntState.FieldLandAndDismount:
                    TickFieldLandAndDismount();
                    break;
                case HuntState.FieldCheckChocobo:
                    TickFieldCheckChocobo();
                    break;
                case HuntState.FieldDig:
                    TickFieldDig();
                    break;
                case HuntState.FieldInteractChest:
                    TickFieldInteractChest();
                    break;
                case HuntState.FieldCombat:
                    TickFieldCombat();
                    break;
                case HuntState.FieldLootChest:
                    TickFieldLootChest();
                    break;
                case HuntState.FieldWaitPortalScan:
                    TickFieldWaitPortalScan();
                    break;
                case HuntState.FieldEnterPortal:
                    TickFieldEnterPortal();
                    break;
                case HuntState.DungeonWaitZoneSettle:
                    TickDungeonWaitZoneSettle();
                    break;
                case HuntState.DungeonScanRoom:
                    TickDungeonScanRoom();
                    break;
                case HuntState.DungeonMoveToObjective:
                    TickDungeonMoveToObjective();
                    break;
                case HuntState.DungeonInteractObjective:
                    TickDungeonInteractObjective();
                    break;
                case HuntState.DungeonCombat:
                    TickDungeonCombat();
                    break;
                case HuntState.DungeonLootAllChests:
                    TickDungeonLootAllChests();
                    break;
                case HuntState.DungeonSelectDoor:
                    TickDungeonSelectDoor();
                    break;
                case HuntState.DungeonWaitingDoorAnimation:
                    TickDungeonWaitingDoorAnimation();
                    break;
                case HuntState.DungeonMoveCorridor:
                    TickDungeonMoveCorridor();
                    break;
                case HuntState.DungeonLeaveDuty:
                    TickDungeonLeaveDuty();
                    break;
                case HuntState.GlobalCombatInterrupt:
                    TickGlobalCombatInterrupt();
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Exception during HuntStateMachine.Tick in state {_currentState}.");
        }
    }

    public void Dispose()
    {
        StopInternal("插件卸载，安全终止自动挖宝流程。", abortLifestream: true);
    }

    private void StopInternal(string reason, bool abortLifestream)
    {
        try
        {
            SafeHaltAllActions(abortLifestream);
            ResetTransientState();
            _pausedFromState = null;
            _interruptedState = null;
            _lastPauseReason = reason?.Trim() ?? string.Empty;
            _currentState = HuntState.Stopped;
            _watchdog.Reset();
            _crossWorldMarket.OnSessionStopped();
            _stats.StopSession();

            if (!string.IsNullOrWhiteSpace(_lastPauseReason))
            {
                _stats.AddLog($"流程已停止：{_lastPauseReason}");
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "HuntStateMachine.StopInternal failed.");
        }
    }

    private void ResetTransientState()
    {
        _activeTarget = null;
        _targetAetheryte = null;
        _navDestination = Vector3.Zero;
        _mailTeleportIssued = false;
        _mailRestockArrivedAtDestination = false;
        _mailTeleportIssuedUtc = DateTime.MinValue;
        _mailTeleportOriginTerritoryId = 0;
        _mailDiagLogged = false;
        _wasMailWindowOpen = false;
        _mailPackStage = MailPackStage.ClaimForSaddlebag;
        _marketTeleportIssued = false;
        _marketTeleportIssuedUtc = DateTime.MinValue;
        _marketTeleportOriginTerritoryId = 0;
        _marketDiagLogged = false;
        _wasMarketAddonOpen = false;
        _marketPackStage = MarketPackStage.BuyForSaddlebag;
        ResetMarketSearchTracking();
        ResetMarketResultTracking();
        ResetSaddlebagTracking();
        _saddlebagWithdrawFailCount = 0;
        _saddlebagVerifiedEmptyThisCycle = false;
        _saddlebagProbeFailCount = 0;
        ResetApproachTracking();
        _fieldTeleportCompleted = false;
        _chocoboSummonAttempts = 0;
        _portalRecordedForCurrentMap = false;
        ResetFieldCombatLeash();
        _wasInDungeonCombat = false;
        _dungeonRoomsCleared = 0;
        _dungeonDiagLogged = false;
        _dutyStartedObservedUtc = null;
        _dutyWaitStartLogged = false;
        _dungeonEntryPosition = Vector3.Zero;
        ResetDungeonEntryAdvanceTracking();
        _dungeonObjectiveId = 0;
        _dungeonObjectiveIsAltar = false;
        _dungeonExitObjectId = 0;
        _dungeonFullClearRecorded = false;
        _combatClearSinceUtc = null;
        _lastKnownDungeonChestCount = 0;
        _highLowDeclineAttempts = 0;
        _wasHighLowActive = false;
        _selectedDoorId = 0;
        ResetCorridorAdvanceTracking();
        _returnHomeDispatched = false;
        _cwTargetWorldId = 0;
        _cwTargetWorldName = string.Empty;
        _cwLimsaTeleportIssued = false;
        _cwTravelIssued = false;
        _cwTravelIssuedUtc = DateTime.MinValue;
        _cwReturnPauseOnArrival = false;
        _cwReturnAlertTitle = string.Empty;
        _cwReturnAlertReason = string.Empty;
        _cwUniversalisStartedUtc = DateTime.MinValue;
        _cwMidPurchaseContinuation = false;
        _cwLastObservedBuyPrice = 0;
        _cwLastRemainingLowestPrice = 0;
        _cwLastRemainingAffordableCount = 0;
        _cwHasRemainingSnapshot = false;
        _rescueNudgeUntilUtc = DateTime.MinValue;
        _nextActionAllowedAtUtc = DateTime.MinValue;
    }

    private void SafeHaltAllActions(bool abortLifestream)
    {
        try
        {
            _combat.DisengageCombat();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "DisengageCombat ignored error during halt.");
        }

        try
        {
            _nav.Stop();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"{_nav.ActiveBackendName}.Stop ignored error during halt.");
        }

        if (abortLifestream)
        {
            try
            {
                _lifestream.Abort();
            }
            catch (Exception ex)
            {
                _log.Debug(ex, "Lifestream.Abort ignored error during halt.");
            }
        }
    }

    private void TransitionTo(HuntState nextState, bool resetWatchdogCounter = true, bool applyActionDelay = true)
    {
        var changed = _currentState != nextState;
        if (changed)
        {
            _log.Debug($"[HuntStateMachine] {_currentState} -> {nextState}");
            var keepSaddlebagWindowTimestamp =
                _currentState is HuntState.RestockSaddlebagMove or HuntState.RestockSaddlebagWaitSync &&
                nextState is HuntState.RestockSaddlebagMove or HuntState.RestockSaddlebagWaitSync;
            ResetSaddlebagTracking(preserveOpenWindowTimestamp: keepSaddlebagWindowTimestamp);
            ResetApproachTracking();
            _highLowDeclineAttempts = 0;
            _wasHighLowActive = false;

            if (_currentState == HuntState.FieldCombat || nextState is HuntState.FieldLootChest or HuntState.ResolveMapCoords)
            {
                ResetFieldCombatLeash();
            }

            if (nextState == HuntState.PreCheckBagAndDurability)
            {
                _saddlebagVerifiedEmptyThisCycle = false;
                _saddlebagProbeFailCount = 0;
            }

            if (nextState == HuntState.DungeonWaitZoneSettle)
            {
                _dutyStartedObservedUtc = null;
                _dutyWaitStartLogged = false;
            }
        }

        _currentState = nextState;
        _stateEnteredUtc = DateTime.UtcNow;
        _lastActionAttemptUtc = DateTime.MinValue;
        _lastMoveIssuedUtc = DateTime.MinValue;
        _watchdog.OnStateChanged(nextState.ToString());

        if (resetWatchdogCounter)
        {
            _watchdog.RecordRescueSuccess();
        }

        if (applyActionDelay &&
            changed &&
            nextState is not (
                HuntState.FieldCombat or
                HuntState.DungeonCombat or
                HuntState.GlobalCombatInterrupt or
                HuntState.DeathRecoveryWaitZone))
        {
            ScheduleActionDelay();
        }
    }

    private void PauseAndAlert(string alertTitle, string reason)
    {
        Pause(reason);
        _ = _notification.SendAlertAsync(alertTitle, reason);
    }

    private void StopAndAlert(string alertTitle, string reason, bool abortLifestream = true)
    {
        StopInternal(reason, abortLifestream);
        _ = _notification.SendAlertAsync(alertTitle, reason);
    }

    // =========================================================================
    // Global Guards: Death / Wipe & Watchdog
    // =========================================================================

    private bool CheckAndTriggerDeathGuard()
    {
        if (_currentState is HuntState.DeathRecoveryWaitZone or HuntState.DeathRecoveryReturnHome)
        {
            return false;
        }

        // Case 1: Ejected from dungeon directly during combat (solo wipe auto-kick).
        if (_wasInDungeonCombat &&
            !IsBetweenAreas() &&
            !_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _wasInDungeonCombat = false;
            TriggerWipeRecovery("检测到宝物库战斗中阵亡被移出副本，启动翻车安全回城流程。");
            return true;
        }

        if (IsBetweenAreas())
        {
            return false;
        }

        var player = _objectTable.LocalPlayer;
        if (player == null || !player.IsValid())
        {
            return false;
        }

        // Case 2: Explicit character death / unconscious state in field or inside dungeon.
        if (player.IsDead || _condition[ConditionFlag.Unconscious])
        {
            _wasInDungeonCombat = false;
            TriggerWipeRecovery("检测到角色阵亡，立刻停止战斗与导航，执行自动复活与安全回城。");
            return true;
        }

        return false;
    }

    private void TriggerWipeRecovery(string logMessage)
    {
        _stats.RecordWipe();
        _stats.AddLog(logMessage);
        SafeHaltAllActions(abortLifestream: true);
        _interruptedState = null;
        _returnHomeDispatched = false;
        TransitionTo(HuntState.DeathRecoveryWaitZone);
    }

    private void TickDeathRecoveryWaitZone()
    {
        if (IsBetweenAreas() || IsInCutscene())
        {
            return;
        }

        var player = _objectTable.LocalPlayer;
        if (player == null || !player.IsValid())
        {
            return;
        }

        if (player.IsDead || _condition[ConditionFlag.Unconscious])
        {
            if (CanAttemptAction(1.2))
            {
                _interaction.TryAcceptRevive();
            }

            return;
        }

        // If player died inside a treasure dungeon, wait until ejected to the overworld.
        if (_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            if (CanAttemptAction(1.5))
            {
                if (!_interaction.TryAcceptRevive() && _interaction.CanLeaveDuty())
                {
                    _interaction.LeaveDuty();
                }
            }

            return;
        }

        if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds < 2.0)
        {
            return;
        }

        _returnHomeDispatched = false;
        TransitionTo(HuntState.DeathRecoveryReturnHome);
    }

    private void TickDeathRecoveryReturnHome()
    {
        if (IsBetweenAreas() || IsCasting())
        {
            return;
        }

        if (_config.FallbackDestination is FallbackDestination.PersonalHouse or FallbackDestination.FreeCompanyHouse or FallbackDestination.Apartment &&
            !_crossWorldMarket.IsOnHomeWorld())
        {
            BeginCrossWorldReturnHome(
                nextState: HuntState.DeathRecoveryReturnHome,
                pauseOnArrival: false,
                alertTitle: string.Empty,
                alertReason: string.Empty,
                logReason: "翻车回城目标为住宅，先自动返回本服...");
            return;
        }

        if (!_returnHomeDispatched)
        {
            if (!CanAttemptAction(1.5))
            {
                return;
            }

            _stats.AddLog($"正在执行翻车回城：{_config.FallbackDestination.GetDisplayName()}");
            _lifestream.GoToDestination(_config.FallbackDestination, _config.FallbackAetheryteId);
            _returnHomeDispatched = true;
            _returnHomeDispatchedUtc = DateTime.UtcNow;
            return;
        }

        var elapsedSinceDispatch = (DateTime.UtcNow - _returnHomeDispatchedUtc).TotalSeconds;
        if (elapsedSinceDispatch < 3.0 || (_lifestream.IsBusy() && elapsedSinceDispatch < 55.0))
        {
            return;
        }

        StopAndAlert(
            "角色阵亡已安全回城",
            "检测到挖宝或宝物库过程中发生阵亡翻车，已完成复活并安全返回预设地点，自动挖宝已停止。",
            abortLifestream: false);
    }

    private bool CheckWatchdogForCurrentState()
    {
        var timeoutSeconds = GetWatchdogTimeout(_currentState);
        var action = _watchdog.CheckTimeout(_currentState.ToString(), timeoutSeconds);

        if (action == WatchdogAction.None)
        {
            return false;
        }

        if (action == WatchdogAction.Rescue)
        {
            PerformWatchdogRescue();
            return true;
        }

        if (action == WatchdogAction.PauseAndNotify)
        {
            _interaction.CloseContextMenu();
            _interaction.CloseMailAddons();
            _interaction.CloseMarketAddons();
            _interaction.CloseSaddlebagWindow();
            ResetSaddlebagTracking();
            ResetApproachTracking();
            PauseAndAlert(
                "卡死看门狗暂停告警",
                $"状态 [{_currentState.GetDisplayName()}] 连续 {WatchdogService.MaxRescueAttempts} 次超时自救未恢复，已自动暂停。");
            return true;
        }

        return false;
    }

    private static double GetWatchdogTimeout(HuntState state) => state switch
    {
        HuntState.RestockMailNavToMoogle or
        HuntState.RestockMarketNavToBoard or
        HuntState.FieldWaitNavMesh or
        HuntState.FieldMoveToSpot or
        HuntState.DungeonMoveToObjective or
        HuntState.DungeonMoveCorridor => WatchdogService.PathfindingTimeoutSeconds,

        HuntState.DungeonScanRoom or
        HuntState.DungeonLeaveDuty or
        HuntState.DungeonLootAllChests => 45.0,

        HuntState.FieldLandAndDismount or
        HuntState.FieldCheckChocobo or
        HuntState.FieldDig or
        HuntState.FieldInteractChest or
        HuntState.FieldLootChest or
        HuntState.FieldWaitPortalScan or
        HuntState.FieldEnterPortal or
        HuntState.DungeonInteractObjective or
        HuntState.DungeonSelectDoor => WatchdogService.InteractionTimeoutSeconds,

        HuntState.RestockMarketCrossWorldTravel or
        HuntState.CrossWorldReturnHome => 210.0,

        HuntState.RestockMarketUniversalisQuery => 25.0,

        HuntState.RestockMarketBuyFullLoad => 120.0,

        HuntState.RestockMailTeleport or
        HuntState.RestockMailInteractMoogle or
        HuntState.RestockMailPackFullLoad or
        HuntState.RestockMarketTeleport or
        HuntState.RestockMarketInteractBoard => WatchdogService.MailTimeoutSeconds,

        HuntState.FieldCombat or
        HuntState.DungeonCombat or
        HuntState.GlobalCombatInterrupt => WatchdogService.CombatTimeoutSeconds,

        HuntState.DungeonWaitZoneSettle or
        HuntState.DungeonWaitingDoorAnimation or
        HuntState.DeathRecoveryWaitZone or
        HuntState.DeathRecoveryReturnHome => WatchdogService.DoorCutsceneTimeoutSeconds,

        _ => WatchdogService.RestockAndDecipherTimeoutSeconds,
    };

    private void PerformWatchdogRescue()
    {
        if (_currentState is HuntState.RestockMarketCrossWorldTravel or HuntState.CrossWorldReturnHome)
        {
            _stats.AddLog("跨服排队/回服阶段看门狗触发检查，跳过跳跃位移避免打断 Lifestream。");
            return;
        }

        if (IsTransitioningOrOccupiedInEvent() ||
            _interaction.IsTreasureHighLowOpen() ||
            (_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType) &&
             !IsDungeonDutyStarted() &&
             (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds < 18.0))
        {
            return;
        }

        var attempt = _watchdog.ConsecutiveRescueAttempts;
        _stats.AddLog($"看门狗触发自救 ({attempt}/{WatchdogService.MaxRescueAttempts})：停止寻路 + 跳跃微移重算 [{_currentState.GetDisplayName()}]");

        _nav.Stop();
        TryUseJump();

        var player = _objectTable.LocalPlayer;
        if (player != null && player.IsValid() && !_condition[ConditionFlag.InCombat] && _nav.IsReady())
        {
            var angle = (float)(Random.Shared.NextDouble() * Math.PI * 2.0);
            var offset = new Vector3(MathF.Cos(angle) * 2.5f, 0f, MathF.Sin(angle) * 2.5f);
            var rawNudge = player.Position + offset;
            var nudgeTarget = _nav.PointOnFloor(rawNudge, false, 4f) ?? rawNudge;
            _nav.MoveTo(nudgeTarget, fly: _condition[ConditionFlag.InFlight]);
            _rescueNudgeUntilUtc = DateTime.UtcNow.AddSeconds(1.2);
        }

        _lastMoveIssuedUtc = DateTime.MinValue;
        _lastActionAttemptUtc = DateTime.MinValue;
    }

    private unsafe void TryUseJump()
    {
        try
        {
            if (IsBetweenAreas() || IsInCutscene() || IsCasting())
            {
                return;
            }

            var am = ActionManager.Instance();
            if (am != null)
            {
                _ = am->UseAction(ActionType.GeneralAction, JumpGeneralActionId);
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Watchdog jump attempt failed.");
        }
    }

    // =========================================================================
    // 1. Pre-Checks (Gearset, Bag Space, Durability & Self-Repair)
    // =========================================================================

    private void TickPreCheckGearset()
    {
        if (IsBetweenAreas() || IsInCutscene() || IsCasting())
        {
            return;
        }

        if (!_config.AutoSwitchGearset || _config.TargetGearsetId < 0)
        {
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (_gearset.GetCurrentGearsetId() == _config.TargetGearsetId)
        {
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        var validGearsets = _gearset.GetValidGearsets();
        if (validGearsets.All(g => g.Id != _config.TargetGearsetId))
        {
            _stats.AddLog($"目标套装 ID #{_config.TargetGearsetId + 1} 不存在或无效，跳过自动切职业。");
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        if (CanAttemptAction(1.0) && _gearset.TryEquipGearset(_config.TargetGearsetId))
        {
            var matched = validGearsets.FirstOrDefault(g => g.Id == _config.TargetGearsetId);
            _stats.AddLog($"已自动切换至指定套装：{matched?.Name ?? $"#{_config.TargetGearsetId + 1}"}");
            TransitionTo(HuntState.PreCheckBagAndDurability);
        }
    }

    private void TickPreCheckBagAndDurability()
    {
        if (IsBetweenAreas() || IsInCutscene())
        {
            return;
        }

        var emptySlots = _inventory.GetEmptyMainBagSlots();
        if (emptySlots < _config.MinFreeBagSlots)
        {
            PauseAndAlert(
                "背包剩余空间不足",
                $"当前主背包剩余空格 ({emptySlots}) 低于预设安全阈值 ({_config.MinFreeBagSlots})，请清理背包后点击【继续】。");
            return;
        }

        var lowestDurability = _inventory.GetLowestEquippedDurabilityPercent();
        if (lowestDurability <= _config.MinDurabilityPercent)
        {
            if (_config.EnableSelfRepair && _inventory.HasDarkMatter())
            {
                _stats.AddLog($"检测到装备最低耐久 ({lowestDurability}%) <= {_config.MinDurabilityPercent}%，执行原地自我修理。");
                TransitionTo(HuntState.PreCheckSelfRepair);
                return;
            }

            PauseAndAlert(
                "装备耐久度过低",
                !_config.EnableSelfRepair
                    ? $"检测到装备最低耐久 ({lowestDurability}%) <= 阈值 ({_config.MinDurabilityPercent}%)，未开启原地自我修理，请修理装备后点击【继续】。"
                    : $"检测到装备最低耐久 ({lowestDurability}%) <= 阈值 ({_config.MinDurabilityPercent}%)，主背包未携带暗物质无法自修，请修理装备后点击【继续】。");
            return;
        }

        TransitionTo(HuntState.RestockCheck);
    }

    private void TickPreCheckSelfRepair()
    {
        if (IsBetweenAreas() || IsCasting())
        {
            return;
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        var lowestDurability = _inventory.GetLowestEquippedDurabilityPercent();
        if (lowestDurability > _config.MinDurabilityPercent)
        {
            _stats.AddLog($"原地暗物质修理完成（当前最低耐久 {lowestDurability}%）。");
            TransitionTo(HuntState.RestockCheck);
            return;
        }

        if (!_inventory.HasDarkMatter())
        {
            PauseAndAlert(
                "暗物质不足，无法完成修理",
                $"暗物质已耗尽且装备最低耐久仍为 {lowestDurability}%（<= {_config.MinDurabilityPercent}%），请修理装备后点击【继续】。");
            return;
        }

        if (CanAttemptAction(0.9))
        {
            var repairRes = _inventory.TriggerSelfRepairDetailed();
            if (repairRes == SelfRepairResult.Unavailable)
            {
                PauseAndAlert(
                    "无法原地自我修理",
                    $"当前装备最低耐久 {lowestDurability}%，修理界面“全部修理”不可用（可能生产职业等级不足或暗物质等级不匹配），请手动修理装备后点击【继续】。");
            }
        }
    }

    // =========================================================================
    // 2. Three-Tier Restock Funnel (Active Map -> Main Bag -> Saddlebag -> Mail)
    // =========================================================================

    private void TickRestockCheck()
    {
        if (IsBetweenAreas())
        {
            return;
        }

        // Priority 0: Already holding an active deciphered map (verified via KeyItems + EventItemManager)
        if (_mapResolver.HasActiveDecipheredMap() && _mapResolver.TryResolveCurrentMap(out var existingTarget) && existingTarget != null)
        {
            _activeTarget = existingTarget;
            _stats.AddLog("检测到已有已解读宝图，直接跳过补货前往藏宝点。");
            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        var tierInfo = TreasureMapData.GetTierInfo(_config.SelectedMapTier);
        var mapItemId = tierInfo.ItemId;

        if (mapItemId == 0)
        {
            StopAndAlert(
                "未解析到宝图物品 ID",
                $"当前客户端数据表中未找到 [{tierInfo.DisplayName}] 的物品数据，请在配置中切换其他宝图档位。");
            return;
        }

        // Tier 1: Main Bag
        if (_inventory.CountInMainBag(mapItemId) > 0)
        {
            _stats.AddLog($"主背包持有 [{tierInfo.DisplayName}]，开始解读。");
            TransitionTo(HuntState.DecipherMap);
            return;
        }

        // Tier 2: Chocobo Saddlebag
        if (_config.EnableSaddlebagRestock)
        {
            if (_inventory.CountInSaddlebag(mapItemId) > 0)
            {
                _stats.AddLog($"从陆行鸟鞍囊提取 [{tierInfo.DisplayName}] 至主背包...");
                TransitionTo(HuntState.RestockSaddlebagMove);
                return;
            }

            if (!_saddlebagVerifiedEmptyThisCycle && _saddlebagProbeFailCount < 2)
            {
                _stats.AddLog($"主背包无 [{tierInfo.DisplayName}]，先打开陆行鸟鞍囊同步并检查库存...");
                ResetSaddlebagTracking();
                _saddlebagWithdrawFailCount = 0;
                TransitionTo(HuntState.RestockSaddlebagMove);
                return;
            }
        }

        // Tier 3/4: Empty Bag & Saddlebag Restock Mode Routing
        switch (_config.EmptyMapRestockMode)
        {
            case EmptyMapRestockMode.MailThenMarket:
            case EmptyMapRestockMode.MailOnly:
                _mailTeleportIssued = false;
                _mailRestockArrivedAtDestination = false;
                _mailTeleportIssuedUtc = DateTime.MinValue;
                _mailTeleportOriginTerritoryId = _clientState.TerritoryType;
                _mailDiagLogged = false;
                _mailPackStage = MailPackStage.ClaimForSaddlebag;
                _stats.AddLog($"主背包与鞍囊均无 [{tierInfo.DisplayName}]，前往 [{_config.MailRestockDestination.GetDisplayName()}] 找莫古力邮箱取藏宝图。");
                TransitionTo(HuntState.RestockMailTeleport);
                return;

            case EmptyMapRestockMode.MarketDirect:
                _mailRestockArrivedAtDestination = false;
                _stats.AddLog($"主背包与鞍囊均无 [{tierInfo.DisplayName}]，按配置跳过邮箱，直接前往市场布告板购买。");
                BeginMarketBoardRestock(tierInfo, fromMailFallback: false);
                return;

            case EmptyMapRestockMode.StopWhenEmpty:
            default:
                StopAndAlert(
                    "宝图库存耗尽",
                    $"所有已启用的补货渠道均已无 [{tierInfo.DisplayName}]，自动挖宝已完成全部任务并停机。");
                return;
        }
    }

    private void BeginMarketBoardRestock(MapTierInfo tierInfo, bool fromMailFallback = false)
    {
        _crossWorldMarket.EnsureItemScope(tierInfo.ItemId);
        _marketTeleportIssued = false;
        _marketTeleportIssuedUtc = DateTime.MinValue;
        _marketTeleportOriginTerritoryId = _clientState.TerritoryType;
        _marketDiagLogged = false;
        _cwMidPurchaseContinuation = false;
        _cwLastObservedBuyPrice = 0;
        _cwLastRemainingLowestPrice = 0;
        _cwLastRemainingAffordableCount = 0;
        _cwHasRemainingSnapshot = false;
        _marketFromMailFallback = fromMailFallback;
        _marketPackStage = DetermineNextMarketPackStage(tierInfo.ItemId);
        ResetMarketSearchTracking();

        // Cross-world Universalis pre-check or skipping overpriced current world.
        if (_config.EnableCrossWorldMarket && _config.MaxMarketUnitPrice > 0)
        {
            var (curWorldId, curWorldName, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
            if (_crossWorldMarket.ShouldRefreshUniversalis(tierInfo.ItemId))
            {
                _stats.AddLog($"正在通过 Universalis 查询全区 [{tierInfo.DisplayName}] 实时挂单价格...");
                _cwUniversalisStartedUtc = DateTime.UtcNow;
                _crossWorldMarket.BeginUniversalisQuery(tierInfo.ItemId);
                TransitionTo(HuntState.RestockMarketUniversalisQuery);
                return;
            }

            if (curWorldId != 0 && !_crossWorldMarket.ShouldStayOnCurrentWorld(curWorldId, _config.MaxMarketUnitPrice))
            {
                if (_crossWorldMarket.SelectNextCandidateWorld(curWorldId, _config.MaxMarketUnitPrice, out var nextId, out var nextName, out var reason))
                {
                    _stats.AddLog($"当前服 [{curWorldName}] 非最优或已超上限，直飞 [{nextName}]（{reason}）。");
                    StartCrossWorldTravelTo(nextId, nextName, preserveStage: false);
                    return;
                }

                if (_crossWorldMarket.IsWorldSkipped(curWorldId, out _))
                {
                    HandleAllWorldsOverpriced(tierInfo);
                    return;
                }
            }
        }

        // Exception: when falling back from mailbox to market board at the exact same destination
        // that this round's mail step already arrived at, reuse that arrival without re-teleporting.
        var canReuseMailArrival = fromMailFallback &&
                                  _mailRestockArrivedAtDestination &&
                                  _config.MarketRestockDestination == _config.MailRestockDestination;

        if (canReuseMailArrival)
        {
            _stats.AddLog($"市场板目的地 [{_config.MarketRestockDestination.GetDisplayName()}] 与本轮刚到达的邮箱目的地一致，免重复传送，直接寻找市场布告板购买 [{tierInfo.DisplayName}]。");
            TransitionTo(HuntState.RestockMarketNavToBoard);
            return;
        }

        // For major cities, only skip teleport when TerritoryType strictly matches the target city.
        // When currently visiting another world with a housing destination, route to Limsa Lower Decks market board
        // on the current world instead of bouncing back home.
        var effectiveDest = GetEffectiveMarketRestockDestination(out var divertedFromHouse);
        var targetTerritoryId = _mapResolver.GetRestockDestinationTerritoryId(effectiveDest);
        if (targetTerritoryId != 0 && _clientState.TerritoryType == targetTerritoryId)
        {
            _stats.AddLog(divertedFromHouse
                ? $"跨服状态下改用当前服海都市场布告板购买 [{tierInfo.DisplayName}]（买1入鞍囊 → 买1原地解读 → 买1入主背包）。"
                : $"当前已身处目标主城 [{effectiveDest.GetDisplayName()}]，直接前往市场布告板购买 [{tierInfo.DisplayName}]（买1入鞍囊 → 买1原地解读 → 买1入主背包）。");
            TransitionTo(HuntState.RestockMarketNavToBoard);
            return;
        }

        _stats.AddLog(divertedFromHouse
            ? $"跨服状态下自动改用当前服 [{effectiveDest.GetDisplayName()}] 市场布告板购买 [{tierInfo.DisplayName}]（买1入鞍囊 → 买1原地解读 → 买1入主背包）。"
            : $"前往 [{effectiveDest.GetDisplayName()}] 市场布告板购买 [{tierInfo.DisplayName}]（买1入鞍囊 → 买1原地解读 → 买1入主背包）。");
        TransitionTo(HuntState.RestockMarketTeleport);
    }

    private MarketPackStage DetermineNextMarketPackStage(uint mapItemId)
    {
        if (!_mapResolver.HasActiveDecipheredMap())
        {
            if (ShouldAttemptSaddlebagPack(mapItemId))
            {
                return _inventory.CountInMainBag(mapItemId) > 0
                    ? MarketPackStage.MoveBoughtToSaddlebag
                    : MarketPackStage.BuyForSaddlebag;
            }

            return _inventory.CountInMainBag(mapItemId) > 0
                ? MarketPackStage.CloseBoardToDecipher
                : MarketPackStage.BuyForDecipher;
        }

        return MarketPackStage.BuyForMainBag;
    }

    private void StartCrossWorldTravelTo(uint targetWorldId, string targetWorldName, bool preserveStage)
    {
        _cwTargetWorldId = targetWorldId;
        _cwTargetWorldName = targetWorldName;
        _cwLimsaTeleportIssued = false;
        _cwTravelIssued = false;
        _cwTravelIssuedUtc = DateTime.MinValue;
        _cwMidPurchaseContinuation = preserveStage;
        _cwLastRemainingLowestPrice = 0;
        _cwLastRemainingAffordableCount = 0;
        _cwHasRemainingSnapshot = false;
        _interaction.CloseContextMenu();
        _interaction.CloseMailAddons();
        _interaction.CloseMarketAddons();
        _interaction.CloseSaddlebagWindow();
        ResetMarketSearchTracking();
        ResetMarketResultTracking();
        TransitionTo(HuntState.RestockMarketCrossWorldTravel);
    }

    private void BeginCrossWorldReturnHome(
        HuntState nextState,
        bool pauseOnArrival,
        string alertTitle,
        string alertReason,
        string logReason)
    {
        _cwReturnNextState = nextState;
        _cwReturnPauseOnArrival = pauseOnArrival;
        _cwReturnAlertTitle = alertTitle;
        _cwReturnAlertReason = alertReason;
        _cwLimsaTeleportIssued = false;
        _cwTravelIssued = false;
        _cwTravelIssuedUtc = DateTime.MinValue;
        _interaction.CloseContextMenu();
        _interaction.CloseMailAddons();
        _interaction.CloseMarketAddons();
        _interaction.CloseSaddlebagWindow();
        _stats.AddLog(logReason);
        TransitionTo(HuntState.CrossWorldReturnHome);
    }

    private void TickRestockMarketUniversalisQuery()
    {
        var tierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);
        var timedOut = (DateTime.UtcNow - _cwUniversalisStartedUtc).TotalSeconds >= 8.0;

        if (!_crossWorldMarket.TryConsumeQueryResult(out _, out var summary) && !timedOut)
        {
            return;
        }

        _stats.AddLog(string.IsNullOrWhiteSpace(summary)
            ? (timedOut ? "Universalis 查价超时，降级为按全区顺序检查。" : "Universalis 查价完成。")
            : summary);

        var (curWorldId, curWorldName, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
        if (curWorldId != 0 && !_crossWorldMarket.ShouldStayOnCurrentWorld(curWorldId, _config.MaxMarketUnitPrice))
        {
            if (_crossWorldMarket.SelectNextCandidateWorld(curWorldId, _config.MaxMarketUnitPrice, out var nextId, out var nextName, out var reason))
            {
                _stats.AddLog($"根据比价结果，离开 [{curWorldName}] 直飞 [{nextName}]（{reason}）。");
                StartCrossWorldTravelTo(nextId, nextName, preserveStage: false);
                return;
            }

            if (_crossWorldMarket.IsWorldSkipped(curWorldId, out _))
            {
                HandleAllWorldsOverpriced(tierInfo);
                return;
            }
        }

        var canReuseMailArrival = _marketFromMailFallback &&
                                  _mailRestockArrivedAtDestination &&
                                  _config.MarketRestockDestination == _config.MailRestockDestination;
        if (canReuseMailArrival)
        {
            _stats.AddLog($"市场板目的地 [{_config.MarketRestockDestination.GetDisplayName()}] 与本轮刚到达的邮箱目的地一致，免重复传送，直接寻找市场布告板购买 [{tierInfo.DisplayName}]。");
            TransitionTo(HuntState.RestockMarketNavToBoard);
            return;
        }

        var effectiveDest = GetEffectiveMarketRestockDestination(out _);
        var targetTerritoryId = _mapResolver.GetRestockDestinationTerritoryId(effectiveDest);
        if (targetTerritoryId != 0 && _clientState.TerritoryType == targetTerritoryId)
        {
            TransitionTo(HuntState.RestockMarketNavToBoard);
        }
        else
        {
            TransitionTo(HuntState.RestockMarketTeleport);
        }
    }

    private void TickRestockMarketCrossWorldTravel()
    {
        if (IsBetweenAreas() || IsCasting())
        {
            return;
        }

        if (_condition[ConditionFlag.InCombat])
        {
            return;
        }

        if (Svc.Party.Length > 1)
        {
            PauseAndAlert("组队中无法跨服", "检测到当前处于组队状态，游戏不允许跨服比价买图，请退队后点击【继续】。");
            return;
        }

        var (curWorldId, _, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
        if (curWorldId != 0 && curWorldId == _cwTargetWorldId && !_lifestream.IsBusy())
        {
            _cwTravelIssued = false;
            _cwLimsaTeleportIssued = false;
            _marketTeleportIssued = false;
            _marketPackStage = DetermineNextMarketPackStage(TreasureMapData.GetInfo(_config.SelectedMapTier).ItemId);
            if (_clientState.TerritoryType == 129)
            {
                _stats.AddLog($"已成功跨服到达 [{_cwTargetWorldName}]，前往海都市场布告板继续买图！");
                TransitionTo(HuntState.RestockMarketNavToBoard);
            }
            else
            {
                _stats.AddLog($"已成功跨服到达 [{_cwTargetWorldName}]，传送前往市场布告板目的地继续买图！");
                TransitionTo(HuntState.RestockMarketTeleport);
            }

            return;
        }

        if (_interaction.IsAnyMarketAddonOpen())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.CloseMarketAddons();
            }

            return;
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        if (_cwTravelIssued)
        {
            var elapsed = (DateTime.UtcNow - _cwTravelIssuedUtc).TotalSeconds;
            if (_lifestream.IsBusy() && elapsed < 180.0)
            {
                return;
            }

            if (elapsed < 6.0)
            {
                return;
            }

            // Failed or timed out on this world: abort, record TravelFailed, move to next candidate.
            _lifestream.Abort();
            _crossWorldMarket.RecordTravelFailed(_cwTargetWorldId, _cwTargetWorldName);
            _stats.AddLog($"跨服前往 [{_cwTargetWorldName}] 失败或超时，已标记跳过并尝试下一服务器...");
            _cwTravelIssued = false;

            if (_crossWorldMarket.SelectNextCandidateWorld(curWorldId, _config.MaxMarketUnitPrice, out var nextId, out var nextName, out var reason))
            {
                StartCrossWorldTravelTo(nextId, nextName, _cwMidPurchaseContinuation);
            }
            else
            {
                HandleAllWorldsOverpriced(TreasureMapData.GetInfo(_config.SelectedMapTier));
            }

            return;
        }

        if (_lifestream.IsBusy())
        {
            return;
        }

        // Always travel via Limsa Lominsa Lower Decks main aetheryte for fast direct access to market board.
        const uint limsaTerritoryId = 129;
        if (_clientState.TerritoryType != limsaTerritoryId)
        {
            if (!_cwLimsaTeleportIssued && CanAttemptAction(2.0))
            {
                _stats.AddLog($"准备跨服前往 [{_cwTargetWorldName}]：先传送至海都利姆萨·罗敏萨大水晶...");
                if (_lifestream.TeleportToAetheryte(TreasureMapData.LimsaLominsaAetheryteId))
                {
                    _cwLimsaTeleportIssued = true;
                    ScheduleActionDelay();
                }
            }

            return;
        }

        if (CanAttemptAction(2.0))
        {
            _stats.AddLog($"正在通过 Lifestream 跨服前往 [{_cwTargetWorldName}]（排队时间较长请耐心等待）...");
            if (_lifestream.ChangeWorld(_cwTargetWorldName))
            {
                _cwTravelIssued = true;
                _cwTravelIssuedUtc = DateTime.UtcNow;
                ScheduleActionDelay();
            }
            else
            {
                _crossWorldMarket.RecordTravelFailed(_cwTargetWorldId, _cwTargetWorldName);
                if (_crossWorldMarket.SelectNextCandidateWorld(curWorldId, _config.MaxMarketUnitPrice, out var nextId, out var nextName, out _))
                {
                    StartCrossWorldTravelTo(nextId, nextName, _cwMidPurchaseContinuation);
                }
                else
                {
                    HandleAllWorldsOverpriced(TreasureMapData.GetInfo(_config.SelectedMapTier));
                }
            }
        }
    }

    private void TickCrossWorldReturnHome()
    {
        if (IsBetweenAreas() || IsCasting() || _condition[ConditionFlag.InCombat])
        {
            return;
        }

        var (curWorldId, curWorldName, homeWorldId, homeWorldName, _) = _crossWorldMarket.GetPlayerWorldInfo();
        if ((homeWorldId != 0 && curWorldId == homeWorldId) || string.IsNullOrWhiteSpace(homeWorldName))
        {
            if (_lifestream.IsBusy())
            {
                return;
            }

            _cwTravelIssued = false;
            _cwLimsaTeleportIssued = false;
            _stats.AddLog($"已成功返回本服 [{homeWorldName}]。");

            if (_cwReturnPauseOnArrival)
            {
                var title = _cwReturnAlertTitle;
                var reason = _cwReturnAlertReason;
                _cwReturnPauseOnArrival = false;
                PauseAndAlert(title, reason);
                return;
            }

            TransitionTo(_cwReturnNextState);
            return;
        }

        if (Svc.Party.Length > 1)
        {
            PauseAndAlert("组队中无法返回本服", $"当前在 [{curWorldName}] 且处于组队状态，请退队后点击【继续】返回本服 [{homeWorldName}]。");
            return;
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        if (_cwTravelIssued)
        {
            var elapsed = (DateTime.UtcNow - _cwTravelIssuedUtc).TotalSeconds;
            if (_lifestream.IsBusy() && elapsed < 180.0)
            {
                return;
            }

            if (elapsed >= 10.0)
            {
                _lifestream.Abort();
                _cwTravelIssued = false;
            }

            return;
        }

        if (_lifestream.IsBusy())
        {
            return;
        }

        const uint limsaTerritoryId = 129;
        if (_clientState.TerritoryType != limsaTerritoryId)
        {
            if (!_cwLimsaTeleportIssued && CanAttemptAction(2.0))
            {
                _stats.AddLog($"返回本服 [{homeWorldName}]：先传送至海都大水晶...");
                if (_lifestream.TeleportToAetheryte(TreasureMapData.LimsaLominsaAetheryteId))
                {
                    _cwLimsaTeleportIssued = true;
                    ScheduleActionDelay();
                }
            }

            return;
        }

        if (CanAttemptAction(2.0))
        {
            _stats.AddLog($"正在通过 Lifestream 返回本服 [{homeWorldName}]...");
            if (_lifestream.ChangeWorld(homeWorldName))
            {
                _cwTravelIssued = true;
                _cwTravelIssuedUtc = DateTime.UtcNow;
                ScheduleActionDelay();
            }
        }
    }

    private TreasureRestockDestination GetEffectiveMarketRestockDestination(out bool divertedFromHouse)
    {
        if (!_crossWorldMarket.IsOnHomeWorld() &&
            _config.MarketRestockDestination is TreasureRestockDestination.PersonalHouse or TreasureRestockDestination.FreeCompanyHouse)
        {
            divertedFromHouse = true;
            return TreasureRestockDestination.LimsaLominsa;
        }

        divertedFromHouse = false;
        return _config.MarketRestockDestination;
    }

    private void HandleAllWorldsOverpriced(MapTierInfo tierInfo)
    {
        if (_mapResolver.HasActiveDecipheredMap())
        {
            _stats.AddLog($"全区市场均无低于限价的 [{tierInfo.DisplayName}]，但身上已持有已解读宝图，先出发挖掘现有宝图！");
            if (_config.CrossWorldPostBuyBehavior == CrossWorldPostBuyBehavior.ReturnHomeImmediately &&
                !_crossWorldMarket.IsOnHomeWorld())
            {
                BeginCrossWorldReturnHome(
                    nextState: HuntState.ResolveMapCoords,
                    pauseOnArrival: false,
                    alertTitle: string.Empty,
                    alertReason: string.Empty,
                    logReason: "按策略先返回本服，再出发挖掘已解读宝图...");
                return;
            }

            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        var title = "全区市场宝图超限价";
        var reason = $"全区全部可用服务器的 [{tierInfo.DisplayName}] 最低价均高于设定上限 {_config.MaxMarketUnitPrice:N0} 金币（或断货/跨服失败），已返回本服并暂停。";
        if (!_crossWorldMarket.IsOnHomeWorld())
        {
            BeginCrossWorldReturnHome(
                nextState: HuntState.Paused,
                pauseOnArrival: true,
                alertTitle: title,
                alertReason: reason,
                logReason: "全区均无低于限价的宝图，正在返回本服后暂停告警...");
            return;
        }

        PauseAndAlert(title, reason);
    }

    private void FinishMarketFullLoad(MapTierInfo tierInfo, string successLog)
    {
        var (curWorldId, curWorldName, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
        var remPrice = 0;
        var remCount = 0;
        if (_interaction.TryReadMarketRemainingSummary(_config.MaxMarketUnitPrice, out var p, out var c, skipFirstListing: false))
        {
            remPrice = p;
            remCount = c;
        }
        else if (_cwHasRemainingSnapshot)
        {
            remPrice = _cwLastRemainingLowestPrice;
            remCount = _cwLastRemainingAffordableCount;
        }
        else if (_cwLastObservedBuyPrice > 0)
        {
            remPrice = _cwLastObservedBuyPrice;
        }

        _interaction.CloseMarketAddons();
        _stats.AddLog(successLog);

        if (_config.EnableCrossWorldMarket && curWorldId != 0)
        {
            var policyLog = _crossWorldMarket.OnFullLoadCompleted(curWorldId, curWorldName, remPrice, remCount, _config.MaxMarketUnitPrice);
            if (!string.IsNullOrWhiteSpace(policyLog))
            {
                _stats.AddLog(policyLog);
            }
        }

        if (_config.CrossWorldPostBuyBehavior == CrossWorldPostBuyBehavior.ReturnHomeImmediately &&
            !_crossWorldMarket.IsOnHomeWorld())
        {
            BeginCrossWorldReturnHome(
                nextState: HuntState.ResolveMapCoords,
                pauseOnArrival: false,
                alertTitle: string.Empty,
                alertReason: string.Empty,
                logReason: "按策略买完宝图后立刻返回本服，再出发挖宝...");
            return;
        }

        TransitionTo(HuntState.ResolveMapCoords);
    }

    private void TickRestockSaddlebagMove()
    {
        if (IsBetweenAreas())
        {
            return;
        }

        var tierInfo = TreasureMapData.GetTierInfo(_config.SelectedMapTier);
        var mapItemId = tierInfo.ItemId;
        if (_inventory.CountInMainBag(mapItemId) > 0)
        {
            if (_interaction.IsSaddlebagWindowOpen())
            {
                TransitionTo(HuntState.RestockSaddlebagWaitSync, applyActionDelay: false);
                return;
            }

            _interaction.CloseSaddlebagWindow();
            TransitionTo(HuntState.DecipherMap);
            return;
        }

        if (_interaction.IsMailWindowOpen())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.CloseMailAddons();
                ScheduleActionDelay();
            }

            return;
        }

        if (_interaction.IsAnyMarketAddonOpen())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.CloseMarketAddons();
                ScheduleActionDelay();
            }

            return;
        }

        if (!_interaction.IsContextMenuOpen() &&
            (_condition[ConditionFlag.InCombat] ||
             _condition[ConditionFlag.OccupiedInEvent] ||
             _condition[ConditionFlag.Occupied33] ||
             IsCasting()))
        {
            return;
        }

        if (_saddlebagOperationStartedUtc == DateTime.MinValue)
        {
            _saddlebagOperationStartedUtc = DateTime.UtcNow;
        }

        if ((DateTime.UtcNow - _saddlebagOperationStartedUtc).TotalSeconds > 10.0 ||
            _saddlebagContextMismatchCount >= 3)
        {
            _interaction.CloseContextMenu();
            _interaction.CloseSaddlebagWindow();

            if (!_inventory.IsSaddlebagLoaded() && _saddlebagContextMismatchCount == 0)
            {
                _saddlebagProbeFailCount++;
                if (_saddlebagProbeFailCount >= 2)
                {
                    _saddlebagVerifiedEmptyThisCycle = true;
                    _stats.AddLog($"连续 {_saddlebagProbeFailCount} 次打开陆行鸟鞍囊均未完成库存同步，本轮跳过鞍囊检查并继续后续补货流程。");
                    TransitionTo(HuntState.RestockCheck);
                    return;
                }

                _stats.AddLog($"打开陆行鸟鞍囊同步库存超时（第 {_saddlebagProbeFailCount}/2 次），重新打开鞍囊重试...");
                ResetSaddlebagTracking();
                return;
            }

            _saddlebagWithdrawFailCount++;
            var diagInfo = string.IsNullOrWhiteSpace(_lastSaddlebagContextDiag) ? "无附加诊断" : _lastSaddlebagContextDiag;
            if (_saddlebagWithdrawFailCount >= 3)
            {
                PauseAndAlert(
                    "陆行鸟鞍囊取图失败",
                    $"连续 3 次通过右键菜单从陆行鸟鞍囊取出宝图均未完成同步（{diagInfo}），已暂停以便检查。");
                return;
            }

            _stats.AddLog($"陆行鸟鞍囊右键取图操作超时/未匹配（第 {_saddlebagWithdrawFailCount}/3 次，{diagInfo}），重新打开鞍囊重试...");
            ResetSaddlebagTracking();
            return;
        }

        if (!_interaction.IsSaddlebagWindowOpen())
        {
            _saddlebagWindowOpenedUtc = DateTime.MinValue;
            if (CanAttemptAction(1.0))
            {
                var preferAgent = _saddlebagOpenAttempts > 0;
                _saddlebagOpenAttempts++;
                if (_interaction.TryOpenSaddlebag(preferAgent) && _saddlebagOpenAttempts == 1)
                {
                    _watchdog.RecordRescueSuccess();
                }
            }

            return;
        }

        if (_saddlebagWindowOpenedUtc == DateTime.MinValue)
        {
            _saddlebagWindowOpenedUtc = DateTime.UtcNow;
        }

        if (!_inventory.IsSaddlebagLoaded() ||
            (DateTime.UtcNow - _saddlebagWindowOpenedUtc).TotalSeconds < 0.6)
        {
            return;
        }

        _saddlebagProbeFailCount = 0;
        if (_inventory.CountInSaddlebag(mapItemId) <= 0)
        {
            _saddlebagVerifiedEmptyThisCycle = true;
            _interaction.CloseContextMenu();
            _interaction.CloseSaddlebagWindow();
            _stats.AddLog($"已打开陆行鸟鞍囊确认当前无 [{tierInfo.DisplayName}]，继续后续补货流程。");
            TransitionTo(HuntState.RestockCheck);
            return;
        }

        if (_inventory.FindFirstEmptyMainBagSlot() == null)
        {
            _interaction.CloseContextMenu();
            _interaction.CloseSaddlebagWindow();
            PauseAndAlert(
                "背包已满 (0格)",
                "从陆行鸟鞍囊取出宝图时检测到主背包剩余空格为 0，请清理背包后点击【继续】。");
            return;
        }

        var srcSlot = _inventory.FindItemSlot(InventoryService.SaddlebagContainers, mapItemId);
        if (srcSlot == null)
        {
            _interaction.CloseContextMenu();
            _interaction.CloseSaddlebagWindow();
            TransitionTo(HuntState.RestockCheck);
            return;
        }

        var contextOpen = _interaction.IsContextMenuOpen();
        if (CanAttemptAction(contextOpen ? 0.35 : 0.9))
        {
            var ok = _interaction.TryMoveItemBetweenBagAndSaddlebagViaContext(
                srcSlot.Value.Container,
                srcSlot.Value.Slot,
                toSaddlebag: false,
                out var menuClicked,
                out var diag);
            _lastSaddlebagContextDiag = diag;

            if (menuClicked)
            {
                _saddlebagMoveDispatched = true;
                _saddlebagMenuClickedUtc = DateTime.UtcNow;
                TransitionTo(HuntState.RestockSaddlebagWaitSync, applyActionDelay: false);
            }
            else if (!ok)
            {
                _saddlebagContextMismatchCount++;
            }
        }
    }

    private void TickRestockSaddlebagWaitSync()
    {
        var mapItemId = TreasureMapData.GetTierInfo(_config.SelectedMapTier).ItemId;
        if (_inventory.CountInMainBag(mapItemId) > 0)
        {
            _saddlebagWithdrawFailCount = 0;
            if (_saddlebagSyncConfirmedUtc == DateTime.MinValue)
            {
                _saddlebagSyncConfirmedUtc = DateTime.UtcNow;
                _interaction.CloseContextMenu();
                _watchdog.RecordRescueSuccess();
            }

            if ((DateTime.UtcNow - _saddlebagSyncConfirmedUtc).TotalSeconds < 0.6)
            {
                return;
            }

            _interaction.CloseContextMenu();
            _interaction.CloseSaddlebagWindow();
            _stats.AddLog("陆行鸟鞍囊宝图已通过右键菜单取回主背包并确认同步，已关闭鞍囊并开始解读。");
            TransitionTo(HuntState.DecipherMap);
            return;
        }

        if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 4.0)
        {
            _interaction.CloseContextMenu();
            _saddlebagWithdrawFailCount++;
            var diagInfo = string.IsNullOrWhiteSpace(_lastSaddlebagContextDiag) ? "无附加诊断" : _lastSaddlebagContextDiag;
            if (_saddlebagWithdrawFailCount >= 3)
            {
                _interaction.CloseSaddlebagWindow();
                PauseAndAlert(
                    "鞍囊取图超时未同步",
                    $"连续 3 次通过右键菜单从陆行鸟鞍囊取出宝图后均未收到服务端同步确认（{diagInfo}），已暂停以便检查。");
                return;
            }

            _stats.AddLog($"等待陆行鸟鞍囊取图服务端同步超时 (4s，第 {_saddlebagWithdrawFailCount}/3 次，{diagInfo})，重试右键取出...");
            TransitionTo(HuntState.RestockSaddlebagMove, resetWatchdogCounter: false);
        }
    }

    private void TickRestockMailTeleport()
    {
        if (IsBetweenAreas() || _lifestream.IsBusy() || IsCasting())
        {
            return;
        }

        var destination = _config.MailRestockDestination;
        var targetTerritoryId = _mapResolver.GetRestockDestinationTerritoryId(destination);

        if (destination is TreasureRestockDestination.PersonalHouse or TreasureRestockDestination.FreeCompanyHouse &&
            !_crossWorldMarket.IsOnHomeWorld())
        {
            BeginCrossWorldReturnHome(
                nextState: HuntState.RestockMailTeleport,
                pauseOnArrival: false,
                alertTitle: string.Empty,
                alertReason: string.Empty,
                logReason: $"取藏宝图目的地为 [{destination.GetDisplayName()}]，当前处于跨服状态，先自动返回本服...");
            return;
        }

        // Major city: only consider arrived when TerritoryType strictly matches the target city.
        // Never skip teleport merely because an unrelated mailbox/moogle happens to be nearby.
        if (targetTerritoryId != 0 && _clientState.TerritoryType == targetTerritoryId)
        {
            _mailTeleportIssued = false;
            _mailRestockArrivedAtDestination = true;
            TransitionTo(HuntState.RestockMailNavToMoogle);
            return;
        }

        if (_mailTeleportIssued)
        {
            // PersonalHouse / FreeCompanyHouse: wait for Lifestream & zone load to settle,
            // then proceed to scan for the mailbox once without re-issuing teleport.
            if (targetTerritoryId == 0)
            {
                var elapsed = (DateTime.UtcNow - _mailTeleportIssuedUtc).TotalSeconds;
                var zoneChanged = _mailTeleportOriginTerritoryId != 0 && _clientState.TerritoryType != _mailTeleportOriginTerritoryId;
                if ((zoneChanged && elapsed >= 1.5) || elapsed >= 4.0)
                {
                    _mailTeleportIssued = false;
                    _mailRestockArrivedAtDestination = true;
                    TransitionTo(HuntState.RestockMailNavToMoogle);
                }

                return;
            }

            // Still waiting for zone transition to target city; do not loop teleport.
            return;
        }

        if (CanAttemptAction(2.0))
        {
            _stats.AddLog($"传送前往取藏宝图目的地：{destination.GetDisplayName()}...");
            _mailTeleportOriginTerritoryId = _clientState.TerritoryType;
            var dispatched = destination switch
            {
                TreasureRestockDestination.PersonalHouse =>
                    _lifestream.GoToDestination(FallbackDestination.PersonalHouse, TreasureMapData.LimsaLominsaAetheryteId),
                TreasureRestockDestination.FreeCompanyHouse =>
                    _lifestream.GoToDestination(FallbackDestination.FreeCompanyHouse, TreasureMapData.LimsaLominsaAetheryteId),
                TreasureRestockDestination.LimsaLominsa =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.LimsaLominsaAetheryteId),
                TreasureRestockDestination.Gridania =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.GridaniaAetheryteId),
                TreasureRestockDestination.Uldah =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.UldahAetheryteId),
                _ =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.LimsaLominsaAetheryteId),
            };

            if (dispatched)
            {
                _mailTeleportIssued = true;
                _mailTeleportIssuedUtc = DateTime.UtcNow;
                ScheduleActionDelay();
            }
        }
    }

    private void TickRestockMailNavToMoogle()
    {
        if (IsBetweenAreas() || !_nav.IsReady())
        {
            return;
        }

        var moogle = _interaction.FindDeliveryMoogle();
        if (moogle == null)
        {
            if (CityMoogleAnchors.TryGetValue(_clientState.TerritoryType, out var anchor) &&
                Vector3.Distance(GetPlayerPosition(), anchor) > 8.0f)
            {
                if (ShouldIssueGroundMove(1.5, 3.5))
                {
                    var dest = _nav.PointOnFloor(anchor, false, 6f) ?? anchor;
                    _nav.MoveTo(dest, fly: false);
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                }

                return;
            }

            if (!_mailDiagLogged && (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds >= 4.0)
            {
                _mailDiagLogged = true;
                _stats.AddLog($"附近暂未找到莫古力邮差/庭院信箱。周边可交互对象：{_interaction.DescribeNearbyInteractables(60f)}");
            }

            return;
        }

        _mailDiagLogged = false;
        var dist = Vector3.Distance(GetPlayerPosition(), moogle.Position);
        if (dist <= 3.4f)
        {
            _nav.Stop();
            if (IsMounted())
            {
                if (CanAttemptAction(0.8))
                {
                    _interaction.Dismount();
                    ScheduleActionDelay();
                }

                return;
            }

            TransitionTo(HuntState.RestockMailInteractMoogle);
            return;
        }

        if (ShouldIssueGroundMove(1.5, 3.5))
        {
            var dest = _nav.PointOnFloor(moogle.Position, false, 3.5f) ?? moogle.Position;
            _nav.MoveTo(dest, fly: false);
            _lastMoveIssuedUtc = DateTime.UtcNow;
        }
    }

    private void TickRestockMailInteractMoogle()
    {
        if (_interaction.IsMailWindowOpen())
        {
            _wasMailWindowOpen = true;
            _mailWindowOpenedUtc = DateTime.UtcNow;
            SetMailPackStage(MailPackStage.ClaimForSaddlebag);
            TransitionTo(HuntState.RestockMailPackFullLoad);
            return;
        }

        var moogle = _interaction.FindDeliveryMoogle();
        if (moogle == null)
        {
            TransitionTo(HuntState.RestockMailNavToMoogle);
            return;
        }

        if (Vector3.Distance(GetPlayerPosition(), moogle.Position) > 4.0f)
        {
            TransitionTo(HuntState.RestockMailNavToMoogle);
            return;
        }

        if (CanAttemptAction(1.2))
        {
            _interaction.InteractWithObject(moogle);
        }
    }

    private void TickRestockMailPackFullLoad()
    {
        var tierInfo = TreasureMapData.GetTierInfo(_config.SelectedMapTier);
        var mapItemId = tierInfo.ItemId;

        var mailWindowOpen = _interaction.IsMailWindowOpen();
        if (mailWindowOpen && !_wasMailWindowOpen)
        {
            _mailWindowOpenedUtc = DateTime.UtcNow;
        }

        _wasMailWindowOpen = mailWindowOpen;

        // Allow InfoProxyLetter 1.0s after window opens to populate mail list.
        if (mailWindowOpen && (DateTime.UtcNow - _mailWindowOpenedUtc).TotalSeconds < 1.0)
        {
            return;
        }

        switch (_mailPackStage)
        {
            case MailPackStage.ClaimForSaddlebag:
            {
                if (!ShouldAttemptSaddlebagPack(mapItemId))
                {
                    SetMailPackStage(MailPackStage.ClaimForDecipher);
                    return;
                }

                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    SetMailPackStage(MailPackStage.MoveClaimedToSaddlebag);
                    return;
                }

                if (_interaction.IsSaddlebagWindowOpen())
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseSaddlebagWindow();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (!mailWindowOpen)
                {
                    var moogle = _interaction.FindDeliveryMoogle();
                    if (moogle == null || Vector3.Distance(GetPlayerPosition(), moogle.Position) > 4.0f)
                    {
                        TransitionTo(HuntState.RestockMailNavToMoogle);
                        return;
                    }

                    if (CanAttemptAction(1.2))
                    {
                        _interaction.InteractWithObject(moogle);
                        ScheduleActionDelay();
                    }

                    return;
                }

                var mailMatch = _interaction.FindMailWithItem(mapItemId);
                if (mailMatch == null)
                {
                    _interaction.CloseMailAddons();
                    if (_config.EmptyMapRestockMode == EmptyMapRestockMode.MailThenMarket)
                    {
                        _stats.AddLog($"莫古力邮箱内未找到 [{tierInfo.DisplayName}]，自动转至市场布告板购买！");
                        BeginMarketBoardRestock(tierInfo, fromMailFallback: true);
                        return;
                    }

                    StopAndAlert("邮箱无目标宝图", $"莫古力邮箱内未找到 [{tierInfo.DisplayName}]，已关闭邮箱并停止运行。");
                    return;
                }

                if (CanAttemptAction(1.4))
                {
                    _interaction.TakeMailAttachment(mailMatch.Value.LetterIndex, mailMatch.Value.AttachmentSlot);
                }

                break;
            }

            case MailPackStage.MoveClaimedToSaddlebag:
            {
                if (_inventory.CountInSaddlebag(mapItemId) > 0 && _inventory.CountInMainBag(mapItemId) == 0)
                {
                    if (_saddlebagSyncConfirmedUtc == DateTime.MinValue)
                    {
                        _saddlebagSyncConfirmedUtc = DateTime.UtcNow;
                        _interaction.CloseContextMenu();
                        _watchdog.RecordRescueSuccess();
                    }

                    if ((DateTime.UtcNow - _saddlebagSyncConfirmedUtc).TotalSeconds < 0.6)
                    {
                        return;
                    }

                    _interaction.CloseContextMenu();
                    _interaction.CloseSaddlebagWindow();
                    _saddlebagVerifiedEmptyThisCycle = false;
                    _saddlebagProbeFailCount = 0;
                    if (_saddlebagMoveDispatched)
                    {
                        _stats.AddLog($"邮箱满载打包 [1/3]：已通过右键菜单将 1 张 [{tierInfo.DisplayName}] 存入陆行鸟鞍囊并确认同步。");
                    }

                    ScheduleActionDelay();
                    SetMailPackStage(MailPackStage.ClaimForDecipher);
                    return;
                }

                if (!_saddlebagMoveDispatched && _inventory.CountInMainBag(mapItemId) == 0)
                {
                    if ((DateTime.UtcNow - _mailStageEnteredUtc).TotalSeconds > 4.0)
                    {
                        SetMailPackStage(MailPackStage.ClaimForSaddlebag);
                    }

                    return;
                }

                if (mailWindowOpen)
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseMailAddons();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (!_interaction.IsContextMenuOpen() &&
                    (_condition[ConditionFlag.InCombat] ||
                     _condition[ConditionFlag.OccupiedInEvent] ||
                     _condition[ConditionFlag.Occupied33] ||
                     IsCasting()))
                {
                    return;
                }

                if (DriveSaddlebagDepositAfterWindowsClosed(tierInfo) == SaddlebagDepositOutcome.FallbackToDirectDecipher)
                {
                    ScheduleActionDelay();
                    SetMailPackStage(MailPackStage.CloseMailToDecipher);
                }

                break;
            }

            case MailPackStage.ClaimForDecipher:
            {
                if (_interaction.IsSaddlebagWindowOpen())
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseSaddlebagWindow();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (_mapResolver.HasActiveDecipheredMap())
                {
                    SetMailPackStage(MailPackStage.ReopenMailForMainBag);
                    return;
                }

                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    SetMailPackStage(MailPackStage.CloseMailToDecipher);
                    return;
                }

                if (!mailWindowOpen)
                {
                    var moogle = _interaction.FindDeliveryMoogle();
                    if (moogle == null)
                    {
                        if (_inventory.CountInSaddlebag(mapItemId) > 0)
                        {
                            _stats.AddLog("未找到附近邮差续领第 2 张宝图，转入陆行鸟鞍囊取图解读。");
                            TransitionTo(HuntState.RestockSaddlebagMove);
                            return;
                        }

                        TransitionTo(HuntState.RestockMailNavToMoogle);
                        return;
                    }

                    if (Vector3.Distance(GetPlayerPosition(), moogle.Position) > 4.0f)
                    {
                        if (ShouldIssueGroundMove(1.5, 3.0))
                        {
                            var dest = _nav.PointOnFloor(moogle.Position, false, 3.5f) ?? moogle.Position;
                            _nav.MoveTo(dest, fly: false);
                            _lastMoveIssuedUtc = DateTime.UtcNow;
                        }

                        return;
                    }

                    _nav.Stop();
                    if (CanAttemptAction(1.2))
                    {
                        _interaction.InteractWithObject(moogle);
                        ScheduleActionDelay();
                    }

                    return;
                }

                var mailMatch = _interaction.FindMailWithItem(mapItemId);
                if (mailMatch == null)
                {
                    _interaction.CloseMailAddons();
                    if (_config.EmptyMapRestockMode == EmptyMapRestockMode.MailThenMarket)
                    {
                        _stats.AddLog($"莫古力邮箱内未找到 [{tierInfo.DisplayName}]，自动转至市场布告板购买！");
                        BeginMarketBoardRestock(tierInfo, fromMailFallback: true);
                        return;
                    }

                    if (_inventory.CountInSaddlebag(mapItemId) > 0)
                    {
                        _stats.AddLog("邮箱仅剩 1 张宝图（已入鞍囊），关闭邮箱转入鞍囊取图解读。");
                        TransitionTo(HuntState.RestockSaddlebagMove);
                        return;
                    }

                    StopAndAlert("邮箱无目标宝图", $"莫古力邮箱内未找到 [{tierInfo.DisplayName}]，已关闭邮箱并停止运行。");
                    return;
                }

                if (CanAttemptAction(1.4))
                {
                    _interaction.TakeMailAttachment(mailMatch.Value.LetterIndex, mailMatch.Value.AttachmentSlot);
                }

                break;
            }

            case MailPackStage.CloseMailToDecipher:
            {
                if (_interaction.IsSaddlebagWindowOpen())
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseSaddlebagWindow();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (mailWindowOpen)
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseMailAddons();
                    }

                    return;
                }

                if (_condition[ConditionFlag.OccupiedInEvent] || _condition[ConditionFlag.Occupied33] || IsCasting())
                {
                    return;
                }

                if (_mapResolver.HasActiveDecipheredMap())
                {
                    _interaction.TryCloseMapPopup();
                    _stats.AddLog($"邮箱满载打包 [2/3]：已原地解读第 2 张 [{tierInfo.DisplayName}]。");
                    SetMailPackStage(MailPackStage.ReopenMailForMainBag);
                    return;
                }

                if (_interaction.IsSelectIconStringOpen())
                {
                    if (CanAttemptAction(0.8) && _interaction.TrySelectIconStringByName(tierInfo.Name))
                    {
                        _stats.AddLog($"解读列表自动选择目标宝图：{tierInfo.Name}");
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (_interaction.TryConfirmSelectYesno())
                {
                    ScheduleActionDelay();
                    return;
                }

                if (CanAttemptAction(1.2))
                {
                    _interaction.UseDecipher(mapItemId);
                    ScheduleActionDelay();
                }

                break;
            }

            case MailPackStage.ReopenMailForMainBag:
            {
                _interaction.TryCloseMapPopup();
                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    _interaction.CloseMailAddons();
                    TransitionTo(HuntState.ResolveMapCoords);
                    return;
                }

                if (_interaction.IsMailWindowOpen())
                {
                    _mailWindowOpenedUtc = DateTime.UtcNow;
                    SetMailPackStage(MailPackStage.ClaimForMainBag);
                    return;
                }

                var moogle = _interaction.FindDeliveryMoogle();
                if (moogle == null)
                {
                    _stats.AddLog("未找到附近邮差续领第 3 张宝图，直接携带已解读宝图出发。");
                    TransitionTo(HuntState.ResolveMapCoords);
                    return;
                }

                if (CanAttemptAction(1.2))
                {
                    _interaction.InteractWithObject(moogle);
                }

                break;
            }

            case MailPackStage.ClaimForMainBag:
            {
                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    _interaction.CloseMailAddons();
                    _stats.AddLog($"邮箱满载打包 [3/3]：已再领 1 张 [{tierInfo.DisplayName}] 放入主背包，满载出发！");
                    TransitionTo(HuntState.ResolveMapCoords);
                    return;
                }

                var mailMatch = _interaction.FindMailWithItem(mapItemId);
                if (mailMatch == null)
                {
                    _interaction.CloseMailAddons();
                    if (_config.EmptyMapRestockMode == EmptyMapRestockMode.MailThenMarket)
                    {
                        _stats.AddLog($"莫古力邮箱内未找到 [{tierInfo.DisplayName}]，自动转至市场布告板购买！");
                        BeginMarketBoardRestock(tierInfo, fromMailFallback: true);
                        return;
                    }

                    _stats.AddLog("邮箱内剩余目标宝图已领完，携带当前已解读宝图出发。");
                    TransitionTo(HuntState.ResolveMapCoords);
                    return;
                }

                if (CanAttemptAction(1.4))
                {
                    _interaction.TakeMailAttachment(mailMatch.Value.LetterIndex, mailMatch.Value.AttachmentSlot);
                }

                break;
            }
        }
    }

    private void SetMailPackStage(MailPackStage stage)
    {
        _mailPackStage = stage;
        _mailStageEnteredUtc = DateTime.UtcNow;
        ResetSaddlebagTracking();
        _watchdog.RecordRescueSuccess();
    }

    // =========================================================================
    // 2.5 Market Board Auto-Buy Full-Load Packing (Saddlebag -> Decipher -> MainBag)
    // =========================================================================

    private void TickRestockMarketTeleport()
    {
        if (IsBetweenAreas() || _lifestream.IsBusy() || IsCasting())
        {
            return;
        }

        var destination = GetEffectiveMarketRestockDestination(out var divertedFromHouse);
        var targetTerritoryId = _mapResolver.GetRestockDestinationTerritoryId(destination);

        // Major city: only consider arrived when TerritoryType strictly matches the target city.
        // Never skip teleport merely because a market board happens to be nearby.
        if (targetTerritoryId != 0 && _clientState.TerritoryType == targetTerritoryId)
        {
            _marketTeleportIssued = false;
            TransitionTo(HuntState.RestockMarketNavToBoard);
            return;
        }

        if (_marketTeleportIssued)
        {
            if (targetTerritoryId == 0)
            {
                var elapsed = (DateTime.UtcNow - _marketTeleportIssuedUtc).TotalSeconds;
                var zoneChanged = _marketTeleportOriginTerritoryId != 0 && _clientState.TerritoryType != _marketTeleportOriginTerritoryId;
                if ((zoneChanged && elapsed >= 1.5) || elapsed >= 4.0)
                {
                    _marketTeleportIssued = false;
                    TransitionTo(HuntState.RestockMarketNavToBoard);
                }

                return;
            }

            return;
        }

        if (CanAttemptAction(2.0))
        {
            _stats.AddLog(divertedFromHouse
                ? $"跨服状态下改用当前服海都市场布告板：{destination.GetDisplayName()}..."
                : $"传送前往市场买图目的地：{destination.GetDisplayName()}...");
            _marketTeleportOriginTerritoryId = _clientState.TerritoryType;
            var dispatched = destination switch
            {
                TreasureRestockDestination.PersonalHouse =>
                    _lifestream.GoToDestination(FallbackDestination.PersonalHouse, TreasureMapData.LimsaLominsaAetheryteId),
                TreasureRestockDestination.FreeCompanyHouse =>
                    _lifestream.GoToDestination(FallbackDestination.FreeCompanyHouse, TreasureMapData.LimsaLominsaAetheryteId),
                TreasureRestockDestination.LimsaLominsa =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.LimsaLominsaAetheryteId),
                TreasureRestockDestination.Gridania =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.GridaniaAetheryteId),
                TreasureRestockDestination.Uldah =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.UldahAetheryteId),
                _ =>
                    _lifestream.TeleportToAetheryte(TreasureMapData.LimsaLominsaAetheryteId),
            };

            if (dispatched)
            {
                _marketTeleportIssued = true;
                _marketTeleportIssuedUtc = DateTime.UtcNow;
                ScheduleActionDelay();
            }
        }
    }

    private void TickRestockMarketNavToBoard()
    {
        if (IsBetweenAreas() || !_nav.IsReady())
        {
            return;
        }

        var board = _interaction.FindMarketBoard();
        if (board == null)
        {
            if (CityMarketBoardAnchors.TryGetValue(_clientState.TerritoryType, out var anchor) &&
                Vector3.Distance(GetPlayerPosition(), anchor) > 8.0f)
            {
                if (ShouldIssueGroundMove(1.5, 3.5))
                {
                    var dest = _nav.PointOnFloor(anchor, false, 6f) ?? anchor;
                    _nav.MoveTo(dest, fly: false);
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                }

                return;
            }

            if (!_marketDiagLogged && (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds >= 4.0)
            {
                _marketDiagLogged = true;
                _stats.AddLog($"附近暂未找到市场布告板（建议设置目的地为海都利姆萨·罗敏萨或带市场板的住宅区）。周边可交互对象：{_interaction.DescribeNearbyInteractables(60f)}");
            }

            return;
        }

        _marketDiagLogged = false;
        var dist = Vector3.Distance(GetPlayerPosition(), board.Position);
        if (dist <= 3.5f)
        {
            _nav.Stop();
            if (IsMounted())
            {
                if (CanAttemptAction(0.8))
                {
                    _interaction.Dismount();
                    ScheduleActionDelay();
                }

                return;
            }

            TransitionTo(HuntState.RestockMarketInteractBoard);
            return;
        }

        if (ShouldIssueGroundMove(1.5, 3.5))
        {
            var dest = _nav.PointOnFloor(board.Position, false, 3.5f) ?? board.Position;
            _nav.MoveTo(dest, fly: false);
            _lastMoveIssuedUtc = DateTime.UtcNow;
        }
    }

    private void TickRestockMarketInteractBoard()
    {
        if (_interaction.IsAnyMarketAddonOpen())
        {
            _wasMarketAddonOpen = true;
            _marketBoardOpenedUtc = DateTime.UtcNow;
            var mapItemId = TreasureMapData.GetInfo(_config.SelectedMapTier).ItemId;
            SetMarketPackStage(DetermineNextMarketPackStage(mapItemId));
            TransitionTo(HuntState.RestockMarketBuyFullLoad);
            return;
        }

        var board = _interaction.FindMarketBoard();
        if (board == null)
        {
            TransitionTo(HuntState.RestockMarketNavToBoard);
            return;
        }

        if (Vector3.Distance(GetPlayerPosition(), board.Position) > 4.0f)
        {
            TransitionTo(HuntState.RestockMarketNavToBoard);
            return;
        }

        if (CanAttemptAction(1.2))
        {
            _interaction.InteractWithObject(board);
            ScheduleActionDelay();
        }
    }

    private void TickRestockMarketBuyFullLoad()
    {
        var tierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);
        var mapItemId = tierInfo.ItemId;

        if (_marketPackStage is MarketPackStage.BuyForSaddlebag or MarketPackStage.BuyForDecipher or MarketPackStage.BuyForMainBag &&
            _interaction.TryConfirmSelectYesno())
        {
            _stats.AddLog($"已确认购买 [{tierInfo.Name}]。");
            _lastActionAttemptUtc = DateTime.UtcNow;
            _watchdog.RecordRescueSuccess();
            ResetMarketSearchTracking();
            ResetMarketResultTracking();
            ScheduleActionDelay();
            return;
        }

        var marketAddonOpen = _interaction.IsAnyMarketAddonOpen();
        if (marketAddonOpen && !_wasMarketAddonOpen)
        {
            _marketBoardOpenedUtc = DateTime.UtcNow;
        }

        _wasMarketAddonOpen = marketAddonOpen;

        if (marketAddonOpen && (DateTime.UtcNow - _marketBoardOpenedUtc).TotalSeconds < 0.8)
        {
            return;
        }

        switch (_marketPackStage)
        {
            case MarketPackStage.BuyForSaddlebag:
            {
                if (!ShouldAttemptSaddlebagPack(mapItemId))
                {
                    SetMarketPackStage(MarketPackStage.BuyForDecipher);
                    return;
                }

                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    SetMarketPackStage(MarketPackStage.MoveBoughtToSaddlebag);
                    return;
                }

                if (_interaction.IsSaddlebagWindowOpen())
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseSaddlebagWindow();
                        ScheduleActionDelay();
                    }

                    return;
                }

                TryDriveMarketPurchase(tierInfo);
                break;
            }

            case MarketPackStage.MoveBoughtToSaddlebag:
            {
                if (_inventory.CountInSaddlebag(mapItemId) > 0 && _inventory.CountInMainBag(mapItemId) == 0)
                {
                    if (_saddlebagSyncConfirmedUtc == DateTime.MinValue)
                    {
                        _saddlebagSyncConfirmedUtc = DateTime.UtcNow;
                        _interaction.CloseContextMenu();
                        _watchdog.RecordRescueSuccess();
                    }

                    if ((DateTime.UtcNow - _saddlebagSyncConfirmedUtc).TotalSeconds < 0.6)
                    {
                        return;
                    }

                    _interaction.CloseContextMenu();
                    _interaction.CloseSaddlebagWindow();
                    _saddlebagVerifiedEmptyThisCycle = false;
                    _saddlebagProbeFailCount = 0;
                    if (_saddlebagMoveDispatched)
                    {
                        _stats.AddLog($"市场满载买图 [1/3]：已购买并通过右键菜单将 1 张 [{tierInfo.DisplayName}] 放入陆行鸟鞍囊（已确认服务端同步）。");
                    }

                    ScheduleActionDelay();
                    SetMarketPackStage(MarketPackStage.BuyForDecipher);
                    return;
                }

                if (!_saddlebagMoveDispatched && _inventory.CountInMainBag(mapItemId) == 0)
                {
                    if ((DateTime.UtcNow - _marketStageEnteredUtc).TotalSeconds > 3.5)
                    {
                        SetMarketPackStage(MarketPackStage.BuyForSaddlebag);
                    }

                    return;
                }

                if (marketAddonOpen)
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseMarketAddons();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (!_interaction.IsContextMenuOpen() &&
                    (_condition[ConditionFlag.InCombat] ||
                     _condition[ConditionFlag.OccupiedInEvent] ||
                     _condition[ConditionFlag.Occupied33] ||
                     IsCasting()))
                {
                    return;
                }

                if (DriveSaddlebagDepositAfterWindowsClosed(tierInfo) == SaddlebagDepositOutcome.FallbackToDirectDecipher)
                {
                    ScheduleActionDelay();
                    SetMarketPackStage(MarketPackStage.CloseBoardToDecipher);
                }

                break;
            }

            case MarketPackStage.BuyForDecipher:
            {
                if (_interaction.IsSaddlebagWindowOpen())
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseSaddlebagWindow();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (_mapResolver.HasActiveDecipheredMap())
                {
                    SetMarketPackStage(MarketPackStage.ReopenBoardForMainBag);
                    return;
                }

                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    SetMarketPackStage(MarketPackStage.CloseBoardToDecipher);
                    return;
                }

                TryDriveMarketPurchase(tierInfo);
                break;
            }

            case MarketPackStage.CloseBoardToDecipher:
            {
                if (_interaction.IsSaddlebagWindowOpen())
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseSaddlebagWindow();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (marketAddonOpen)
                {
                    if (CanAttemptAction(0.8))
                    {
                        _interaction.CloseMarketAddons();
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (_condition[ConditionFlag.OccupiedInEvent] || _condition[ConditionFlag.Occupied33] || IsCasting())
                {
                    return;
                }

                if (_mapResolver.HasActiveDecipheredMap())
                {
                    _interaction.TryCloseMapPopup();
                    _stats.AddLog($"市场满载买图 [2/3]：已原地解读第 2 张 [{tierInfo.DisplayName}]，留在市场板旁继续购买第 3 张（暂不传送）。");
                    ScheduleActionDelay();
                    SetMarketPackStage(MarketPackStage.ReopenBoardForMainBag);
                    return;
                }

                if (_interaction.IsSelectIconStringOpen())
                {
                    if (CanAttemptAction(0.8) && _interaction.TrySelectIconStringByName(tierInfo.Name))
                    {
                        _stats.AddLog($"解读列表自动选择目标宝图：{tierInfo.Name}");
                        ScheduleActionDelay();
                    }

                    return;
                }

                if (_interaction.TryConfirmSelectYesno())
                {
                    ScheduleActionDelay();
                    return;
                }

                if (_inventory.CountInMainBag(mapItemId) <= 0)
                {
                    SetMarketPackStage(MarketPackStage.BuyForDecipher);
                    return;
                }

                if (CanAttemptAction(1.2))
                {
                    _interaction.UseDecipher(mapItemId);
                    ScheduleActionDelay();
                }

                break;
            }

            case MarketPackStage.ReopenBoardForMainBag:
            {
                _interaction.TryCloseMapPopup();

                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    FinishMarketFullLoad(
                        tierInfo,
                        $"市场满载买图 [3/3]：主背包已持有第 3 张 [{tierInfo.DisplayName}]（鞍囊1 + 已解读1 + 主背包1），出发挖宝！");
                    return;
                }

                if (_interaction.IsAnyMarketAddonOpen())
                {
                    _marketBoardOpenedUtc = DateTime.UtcNow;
                    SetMarketPackStage(MarketPackStage.BuyForMainBag);
                    return;
                }

                var board = _interaction.FindMarketBoard();
                if (board == null)
                {
                    _stats.AddLog("附近未找到市场布告板续买第 3 张宝图，携带当前已解读宝图出发。");
                    TransitionTo(HuntState.ResolveMapCoords);
                    return;
                }

                if (Vector3.Distance(GetPlayerPosition(), board.Position) > 3.8f)
                {
                    if (ShouldIssueGroundMove(1.5, 3.0))
                    {
                        var dest = _nav.PointOnFloor(board.Position, false, 3.5f) ?? board.Position;
                        _nav.MoveTo(dest, fly: false);
                        _lastMoveIssuedUtc = DateTime.UtcNow;
                    }

                    return;
                }

                _nav.Stop();
                if (CanAttemptAction(1.2))
                {
                    _interaction.InteractWithObject(board);
                    ScheduleActionDelay();
                }

                break;
            }

            case MarketPackStage.BuyForMainBag:
            {
                if (_inventory.CountInMainBag(mapItemId) > 0)
                {
                    FinishMarketFullLoad(
                        tierInfo,
                        $"市场满载买图 [3/3]：已买到第 3 张 [{tierInfo.DisplayName}] 放入主背包（鞍囊1 + 已解读1 + 主背包1），出发挖宝！");
                    return;
                }

                TryDriveMarketPurchase(tierInfo);
                break;
            }
        }
    }

    private void TryDriveMarketPurchase(MapTierInfo tierInfo)
    {
        if (_interaction.TryConfirmSelectYesno())
        {
            _stats.AddLog($"已确认购买 [{tierInfo.Name}]。");
            _lastActionAttemptUtc = DateTime.UtcNow;
            _watchdog.RecordRescueSuccess();
            ResetMarketSearchTracking();
            ResetMarketResultTracking();
            ScheduleActionDelay();
            return;
        }

        if (!_interaction.IsAnyMarketAddonOpen())
        {
            ResetMarketSearchTracking();
            ResetMarketResultTracking();
            var board = _interaction.FindMarketBoard();
            if (board == null)
            {
                TransitionTo(HuntState.RestockMarketNavToBoard);
                return;
            }

            if (Vector3.Distance(GetPlayerPosition(), board.Position) > 3.8f)
            {
                TransitionTo(HuntState.RestockMarketNavToBoard);
                return;
            }

            if (CanAttemptAction(1.2))
            {
                _interaction.InteractWithObject(board);
                ScheduleActionDelay();
            }

            return;
        }

        if (_interaction.IsItemSearchResultOpen())
        {
            ResetMarketSearchTracking();
            if (_marketResultOpenedUtc == DateTime.MinValue)
            {
                _marketResultOpenedUtc = DateTime.UtcNow;
                _marketBuyClickedForCurrentStage = false;
                _marketResultDiagLogged = false;
                _lastMarketBuyStatus = MarketBuyAttemptStatus.WaitingForListings;
                _lastMarketBuyDiag = string.Empty;
            }

            var maxUnitPrice = _config.MaxMarketUnitPrice;
            var curBagCount = _inventory.CountInMainBag(tierInfo.ItemId);
            if (_marketLastClickedListingIndex >= 0 &&
                _marketSameListingClickCount >= 2 &&
                (DateTime.UtcNow - _marketLastListingClickUtc).TotalSeconds >= 1.2 &&
                curBagCount <= _marketLastClickBagCount)
            {
                _stats.AddLog($"市场板第 {_marketLastClickedListingIndex + 1} 项点击未弹出购买确认（可能为自己雇员出售或已售罄），自动跳过并尝试下一项！");
                _marketListingStartIndex = _marketLastClickedListingIndex + 1;
                _marketLastClickedListingIndex = -1;
                _marketSameListingClickCount = 0;
                _marketLastListingClickUtc = DateTime.MinValue;
                _marketBuyClickedForCurrentStage = false;
                _marketResultDiagLogged = false;
            }

            if (CanAttemptAction(1.0))
            {
                if (_interaction.TryBuyLowestMarketListing(
                        maxUnitPrice,
                        _marketListingStartIndex,
                        out var unitPrice,
                        out var exceeded,
                        out var clickedListingIndex,
                        out var skippedOwnRetainerCount,
                        out var buyStatus,
                        out var buyDiag))
                {
                    _marketBuyClickedForCurrentStage = true;
                    _marketResultDiagLogged = false;
                    if (_marketLastClickedListingIndex == clickedListingIndex)
                    {
                        _marketSameListingClickCount++;
                    }
                    else
                    {
                        _marketLastClickedListingIndex = clickedListingIndex;
                        _marketSameListingClickCount = 1;
                    }

                    _marketLastListingClickUtc = DateTime.UtcNow;
                    _marketLastClickBagCount = curBagCount;
                    if (skippedOwnRetainerCount > 0)
                    {
                        _stats.AddLog($"已自动跳过 {skippedOwnRetainerCount} 条自己雇员出售的挂单，改为购买第 {clickedListingIndex + 1} 项（单价 {unitPrice:N0} 金币）。");
                    }

                    if (unitPrice > 0)
                    {
                        _cwLastObservedBuyPrice = unitPrice;
                        var (cwId, cwName, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
                        var remLow = unitPrice;
                        var remCnt = 0;
                        if (_interaction.TryReadMarketRemainingSummary(maxUnitPrice, out var nextLow, out var nextCnt, startIndex: clickedListingIndex + 1))
                        {
                            remLow = nextLow;
                            remCnt = nextCnt;
                            _cwLastRemainingLowestPrice = nextLow;
                            _cwLastRemainingAffordableCount = nextCnt;
                            _cwHasRemainingSnapshot = true;
                        }
                        else
                        {
                            _cwLastRemainingLowestPrice = 0;
                            _cwLastRemainingAffordableCount = 0;
                            _cwHasRemainingSnapshot = false;
                        }

                        _crossWorldMarket.RecordLiveObservation(cwId, cwName, remLow, remCnt, maxUnitPrice);
                        if (skippedOwnRetainerCount == 0)
                        {
                            var limitText = maxUnitPrice > 0 ? $"{maxUnitPrice:N0}" : "不限";
                            _stats.AddLog($"市场板最低单价 {unitPrice:N0} 金币（上限 {limitText}），已点击购买第 {clickedListingIndex + 1} 项。");
                        }
                    }
                    else if (skippedOwnRetainerCount == 0)
                    {
                        _stats.AddLog($"市场板未解析到单价但无价格上限限制，已直接点击购买第 {clickedListingIndex + 1} 项。");
                    }

                    _watchdog.RecordRescueSuccess();
                    ScheduleActionDelay();
                    return;
                }

                _lastMarketBuyStatus = buyStatus;
                _lastMarketBuyDiag = buyDiag;

                if (exceeded)
                {
                    var (cwId, cwName, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
                    _crossWorldMarket.RecordLiveObservation(cwId, cwName, unitPrice, 0, maxUnitPrice);
                    _stats.AddLog($"市场板挂单诊断 [{cwName} 最低价超过上限]：{buyDiag}");
                    _interaction.CloseMarketAddons();
                    ResetMarketResultTracking();

                    if (_config.EnableCrossWorldMarket && maxUnitPrice > 0)
                    {
                        if (_crossWorldMarket.SelectNextCandidateWorld(cwId, maxUnitPrice, out var nextId, out var nextName, out var reason))
                        {
                            _stats.AddLog($"[{cwName}] 当前最低价 {unitPrice:N0} 高于上限 {maxUnitPrice:N0}，保留当前打包进度，自动前往海都大水晶跨服至 [{nextName}]（{reason}）...");
                            StartCrossWorldTravelTo(nextId, nextName, preserveStage: true);
                            return;
                        }

                        HandleAllWorldsOverpriced(tierInfo);
                        return;
                    }

                    PauseAndAlert(
                        "市场宝图价格超出限价",
                        $"[{tierInfo.DisplayName}] 当前最低价 {unitPrice:N0} 金币高于设定上限 {maxUnitPrice:N0} 金币，已关闭市场板并暂停。");
                    return;
                }
            }

            if (!_marketBuyClickedForCurrentStage &&
                _lastMarketBuyStatus == MarketBuyAttemptStatus.NoListings &&
                (DateTime.UtcNow - _marketResultOpenedUtc).TotalSeconds >= 3.5)
            {
                if (TryHopCrossWorldOnUnavailable(tierInfo, "当前暂无在售挂单"))
                {
                    return;
                }
            }

            if (!_marketBuyClickedForCurrentStage &&
                !_marketResultDiagLogged &&
                (DateTime.UtcNow - _marketResultOpenedUtc).TotalSeconds >= 3.0)
            {
                _marketResultDiagLogged = true;
                var category = _lastMarketBuyStatus switch
                {
                    MarketBuyAttemptStatus.PriceParseFailed => "价格解析失败",
                    MarketBuyAttemptStatus.ExceededMaxPrice => "最低价超过上限",
                    MarketBuyAttemptStatus.NoListings => "当前暂无在售挂单",
                    _ => "等待挂单加载",
                };
                var detailText = string.IsNullOrWhiteSpace(_lastMarketBuyDiag)
                    ? "挂单列表仍在同步中"
                    : _lastMarketBuyDiag;
                _stats.AddLog($"市场板打开挂单列表已超 3 秒仍未触发购买 [{category}]：{detailText}");
            }

            return;
        }

        ResetMarketResultTracking();

        // Wait until ItemSearch addon is visible and ready.
        if (!_interaction.IsItemSearchReady())
        {
            return;
        }

        var resultCount = _interaction.GetMarketSearchResultCount();

        if (_marketSearchSubmitted)
        {
            if (resultCount > 0)
            {
                if (!_marketSearchResultCountLogged)
                {
                    _marketSearchResultCountLogged = true;
                    _stats.AddLog($"搜索结果数: {resultCount}");
                }

                if (CanAttemptAction(1.0) &&
                    _interaction.TrySelectMarketSearchResult(tierInfo.ItemId, tierInfo.Name, out var selectedIndex))
                {
                    _stats.AddLog($"已选中搜索结果第 {selectedIndex + 1} 项 [{tierInfo.Name}]，正在打开挂单列表...");
                    _watchdog.RecordRescueSuccess();
                    ScheduleActionDelay();
                    return;
                }
            }

            // Wait up to 5 seconds for search results to appear and open ItemSearchResult.
            var elapsedSinceSearch = (DateTime.UtcNow - _marketSearchSubmittedUtc).TotalSeconds;
            if (elapsedSinceSearch < 5.0)
            {
                return;
            }

            _stats.AddLog($"搜索结果等待超时 (5s)，搜索结果数: {resultCount}（第 {_marketSearchAttempts}/3 次）。");
            _marketSearchSubmitted = false;
            _marketSearchResultCountLogged = false;

            if (_marketSearchAttempts >= 3)
            {
                if (resultCount == 0 && TryHopCrossWorldOnUnavailable(tierInfo, "搜索无匹配在售结果"))
                {
                    return;
                }

                _interaction.CloseMarketAddons();
                ResetMarketSearchTracking();
                PauseAndAlert(
                    "市场板搜索失败",
                    $"市场布告板连续 3 次聚焦搜索 [{tierInfo.Name}] 均未获得可打开的匹配结果，已关闭市场板并暂停。");
                return;
            }
        }

        if (_marketSearchAttempts >= 3)
        {
            _interaction.CloseMarketAddons();
            ResetMarketSearchTracking();
            PauseAndAlert(
                "市场板搜索失败",
                $"市场布告板连续 3 次聚焦搜索 [{tierInfo.Name}] 均失败，已关闭市场板并暂停。");
            return;
        }

        if (CanAttemptAction(1.2))
        {
            _marketSearchAttempts++;
            if (_interaction.TryFocusAndRunMarketSearch(tierInfo.Name, _marketSearchAttempts, out var detail))
            {
                _stats.AddLog($"已聚焦搜索栏并输入道具名：{tierInfo.Name}");
                _stats.AddLog($"已执行搜索：{tierInfo.Name}（第 {_marketSearchAttempts}/3 次，{detail}）");
                _marketSearchSubmitted = true;
                _marketSearchSubmittedUtc = DateTime.UtcNow;
                _marketSearchResultCountLogged = false;
                _watchdog.RecordRescueSuccess();
                ScheduleActionDelay();
            }
            else
            {
                _stats.AddLog($"聚焦搜索栏失败（第 {_marketSearchAttempts}/3 次）：{detail}");
                ScheduleActionDelay();
            }
        }
    }

    private bool TryHopCrossWorldOnUnavailable(MapTierInfo tierInfo, string reasonDesc)
    {
        if (!_config.EnableCrossWorldMarket)
        {
            return false;
        }

        var (cwId, cwName, _, _, _) = _crossWorldMarket.GetPlayerWorldInfo();
        _crossWorldMarket.RecordSoldOut(cwId, cwName);
        _interaction.CloseMarketAddons();
        ResetMarketSearchTracking();
        ResetMarketResultTracking();

        if (_crossWorldMarket.SelectNextCandidateWorld(cwId, _config.MaxMarketUnitPrice, out var nextId, out var nextName, out var reason))
        {
            _stats.AddLog($"[{cwName}] {reasonDesc}，已标记跳过并保留当前打包进度，自动前往海都大水晶跨服至 [{nextName}]（{reason}）...");
            StartCrossWorldTravelTo(nextId, nextName, preserveStage: true);
            return true;
        }

        HandleAllWorldsOverpriced(tierInfo);
        return true;
    }

    private void ResetMarketSearchTracking()
    {
        _marketSearchAttempts = 0;
        _marketSearchSubmitted = false;
        _marketSearchSubmittedUtc = DateTime.MinValue;
        _marketSearchResultCountLogged = false;
    }

    private void ResetMarketResultTracking()
    {
        _marketResultOpenedUtc = DateTime.MinValue;
        _marketBuyClickedForCurrentStage = false;
        _marketResultDiagLogged = false;
        _lastMarketBuyStatus = MarketBuyAttemptStatus.WaitingForListings;
        _lastMarketBuyDiag = string.Empty;
        _marketListingStartIndex = 0;
        _marketLastClickedListingIndex = -1;
        _marketSameListingClickCount = 0;
        _marketLastListingClickUtc = DateTime.MinValue;
        _marketLastClickBagCount = 0;
    }

    private void SetMarketPackStage(MarketPackStage stage)
    {
        _marketPackStage = stage;
        _marketStageEnteredUtc = DateTime.UtcNow;
        ResetMarketSearchTracking();
        ResetMarketResultTracking();
        ResetSaddlebagTracking();
        _watchdog.RecordRescueSuccess();
    }

    private bool ShouldAttemptSaddlebagPack(uint mapItemId)
    {
        if (!_config.EnableSaddlebagRestock)
        {
            return false;
        }

        if (!_inventory.IsSaddlebagLoaded())
        {
            return true;
        }

        return _inventory.CountInSaddlebag(mapItemId) == 0 &&
               _inventory.FindFirstEmptySaddlebagSlot() != null;
    }

    private void ResetSaddlebagTracking(bool preserveOpenWindowTimestamp = false)
    {
        if (!preserveOpenWindowTimestamp || !_interaction.IsSaddlebagWindowOpen())
        {
            _saddlebagWindowOpenedUtc = DateTime.MinValue;
        }

        if (!preserveOpenWindowTimestamp)
        {
            _lastSaddlebagContextDiag = string.Empty;
        }

        _saddlebagOperationStartedUtc = DateTime.MinValue;
        _saddlebagMenuClickedUtc = DateTime.MinValue;
        _saddlebagSyncConfirmedUtc = DateTime.MinValue;
        _saddlebagOpenAttempts = 0;
        _saddlebagContextMismatchCount = 0;
        _saddlebagMoveDispatched = false;
    }

    private SaddlebagDepositOutcome DriveSaddlebagDepositAfterWindowsClosed(MapTierInfo tierInfo)
    {
        var mapItemId = tierInfo.ItemId;

        if (_saddlebagOperationStartedUtc == DateTime.MinValue)
        {
            _saddlebagOperationStartedUtc = DateTime.UtcNow;
        }

        if ((DateTime.UtcNow - _saddlebagOperationStartedUtc).TotalSeconds > 10.0 ||
            _saddlebagContextMismatchCount >= 3)
        {
            _interaction.CloseContextMenu();
            _interaction.CloseSaddlebagWindow();
            var diagSuffix = string.IsNullOrWhiteSpace(_lastSaddlebagContextDiag)
                ? string.Empty
                : $"（诊断: {_lastSaddlebagContextDiag}）";
            _stats.AddLog($"通过右键菜单放入陆行鸟鞍囊未完成服务端同步{diagSuffix}，关闭鞍囊改为直接解读主背包 [{tierInfo.DisplayName}]。");
            return SaddlebagDepositOutcome.FallbackToDirectDecipher;
        }

        if (!_interaction.IsSaddlebagWindowOpen())
        {
            _saddlebagWindowOpenedUtc = DateTime.MinValue;
            if (CanAttemptAction(1.0))
            {
                var preferAgent = _saddlebagOpenAttempts > 0;
                _saddlebagOpenAttempts++;
                if (_interaction.TryOpenSaddlebag(preferAgent))
                {
                    _watchdog.RecordRescueSuccess();
                }
            }

            return SaddlebagDepositOutcome.Pending;
        }

        if (_saddlebagWindowOpenedUtc == DateTime.MinValue)
        {
            _saddlebagWindowOpenedUtc = DateTime.UtcNow;
        }

        if (!_inventory.IsSaddlebagLoaded() ||
            (DateTime.UtcNow - _saddlebagWindowOpenedUtc).TotalSeconds < 0.5)
        {
            return SaddlebagDepositOutcome.Pending;
        }

        if (!_saddlebagMoveDispatched)
        {
            if (_inventory.CountInSaddlebag(mapItemId) > 0)
            {
                _saddlebagVerifiedEmptyThisCycle = false;
                _saddlebagProbeFailCount = 0;
                _interaction.CloseContextMenu();
                _interaction.CloseSaddlebagWindow();
                _stats.AddLog($"打开陆行鸟鞍囊后检测到鞍囊内已有 [{tierInfo.DisplayName}]，关闭鞍囊改为直接解读主背包宝图。");
                return SaddlebagDepositOutcome.FallbackToDirectDecipher;
            }

            if (_inventory.FindFirstEmptySaddlebagSlot() == null)
            {
                _interaction.CloseContextMenu();
                _interaction.CloseSaddlebagWindow();
                _stats.AddLog("打开陆行鸟鞍囊后检测到鞍囊已无空位，关闭鞍囊改为直接解读主背包宝图。");
                return SaddlebagDepositOutcome.FallbackToDirectDecipher;
            }
        }

        // Wait up to 2.5s after clicking the context menu item for the server inventory packet before retrying.
        if (_saddlebagMoveDispatched &&
            (DateTime.UtcNow - _saddlebagMenuClickedUtc).TotalSeconds < 2.5)
        {
            return SaddlebagDepositOutcome.Pending;
        }

        var srcSlot = _inventory.FindItemSlot(InventoryService.MainBagContainers, mapItemId);
        if (srcSlot != null)
        {
            var contextOpen = _interaction.IsContextMenuOpen();
            if (CanAttemptAction(contextOpen ? 0.35 : 0.9))
            {
                var ok = _interaction.TryMoveItemBetweenBagAndSaddlebagViaContext(
                    srcSlot.Value.Container,
                    srcSlot.Value.Slot,
                    toSaddlebag: true,
                    out var menuClicked,
                    out var diag);
                _lastSaddlebagContextDiag = diag;

                if (menuClicked)
                {
                    _saddlebagMoveDispatched = true;
                    _saddlebagMenuClickedUtc = DateTime.UtcNow;
                    _watchdog.RecordRescueSuccess();
                }
                else if (!ok)
                {
                    _saddlebagContextMismatchCount++;
                }
            }
        }

        return SaddlebagDepositOutcome.Pending;
    }

    private void TickDecipherMap()
    {
        if (IsBetweenAreas())
        {
            return;
        }

        if (_mapResolver.TryResolveCurrentMap(out var existing) && existing != null)
        {
            _activeTarget = existing;
            _interaction.TryCloseMapPopup();
            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
                ScheduleActionDelay();
            }

            return;
        }

        if (IsCasting())
        {
            TransitionTo(HuntState.WaitMapSync, applyActionDelay: false);
            return;
        }

        var tierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);

        if (_interaction.IsSelectIconStringOpen())
        {
            if (CanAttemptAction(0.8) && _interaction.TrySelectIconStringByName(tierInfo.Name))
            {
                _stats.AddLog($"解读选择框已自动选中目标宝图：{tierInfo.Name}");
                ScheduleActionDelay();
                TransitionTo(HuntState.WaitMapSync);
            }

            return;
        }

        if (_interaction.TryConfirmSelectYesno())
        {
            ScheduleActionDelay();
            return;
        }

        var mapItemId = tierInfo.ItemId;
        if (_inventory.CountInMainBag(mapItemId) <= 0)
        {
            TransitionTo(HuntState.RestockCheck);
            return;
        }

        if (CanAttemptAction(1.3) && _interaction.UseDecipher(mapItemId))
        {
            ScheduleActionDelay();
            TransitionTo(HuntState.WaitMapSync);
        }
    }

    private void TickWaitMapSync()
    {
        var tierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);

        if (_interaction.IsSelectIconStringOpen())
        {
            if (CanAttemptAction(0.8) && _interaction.TrySelectIconStringByName(tierInfo.Name))
            {
                _stats.AddLog($"解读选择框已自动选中目标宝图：{tierInfo.Name}");
                _stateEnteredUtc = DateTime.UtcNow;
                ScheduleActionDelay();
            }

            return;
        }

        if (_interaction.TryConfirmSelectYesno())
        {
            ScheduleActionDelay();
            return;
        }

        if (IsCasting())
        {
            return;
        }

        if (_mapResolver.TryResolveCurrentMap(out var resolved) && resolved != null)
        {
            _activeTarget = resolved;
            _interaction.TryCloseMapPopup();
            _stats.AddLog($"宝图解读完成：{resolved.ZoneName} ({resolved.WorldPosition.X:F1}, {resolved.WorldPosition.Z:F1})");
            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 6.0)
        {
            TransitionTo(HuntState.DecipherMap, resetWatchdogCounter: false);
        }
    }

    // =========================================================================
    // 3. Field Treasure Hunt Flow
    // =========================================================================

    private void TickResolveMapCoords()
    {
        _interaction.TryCloseMapPopup();

        if (_activeTarget == null)
        {
            if (!_mapResolver.TryResolveCurrentMap(out var resolved) || resolved == null)
            {
                TransitionTo(HuntState.RestockCheck);
                return;
            }

            _activeTarget = resolved;
        }

        _targetAetheryte = _mapResolver.FindNearestAetheryte(_activeTarget.TerritoryId, _activeTarget.WorldPosition);
        _fieldTeleportCompleted = false;
        _stats.AddLog(
            $"目标坐标：{_activeTarget.ZoneName} ({_activeTarget.WorldPosition.X:F1}, {_activeTarget.WorldPosition.Z:F1})" +
            (_targetAetheryte != null ? $"，最近大水晶：{_targetAetheryte.Name}" : "（无直达大水晶）"));

        TransitionTo(HuntState.FieldTeleportAetheryte);
    }

    private void TickFieldTeleportAetheryte()
    {
        _interaction.TryCloseMapPopup();

        if (_activeTarget == null)
        {
            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        if (IsBetweenAreas() || _lifestream.IsBusy() || IsCasting())
        {
            return;
        }

        if (_clientState.TerritoryType == _activeTarget.TerritoryId)
        {
            var distToSpot = Vector2.Distance(
                new Vector2(GetPlayerPosition().X, GetPlayerPosition().Z),
                new Vector2(_activeTarget.WorldPosition.X, _activeTarget.WorldPosition.Z));

            if (_fieldTeleportCompleted ||
                _targetAetheryte == null ||
                distToSpot <= _targetAetheryte.Distance + 45f)
            {
                TransitionTo(HuntState.FieldWaitNavMesh);
                return;
            }
        }

        if (_targetAetheryte == null)
        {
            PauseAndAlert(
                "目标区域无直传大水晶",
                $"目标地图 [{_activeTarget.ZoneName}] 无可用以太之光，请手动进入该地图后点击【继续】。");
            return;
        }

        if (CanAttemptAction(5.0))
        {
            _lifestream.TeleportToAetheryte(_targetAetheryte.AetheryteId);
            _fieldTeleportCompleted = true;
            ScheduleActionDelay();
        }
    }

    private void TickFieldWaitNavMesh()
    {
        if (IsBetweenAreas() || _lifestream.IsBusy())
        {
            return;
        }

        if (_activeTarget == null)
        {
            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        if (_clientState.TerritoryType != _activeTarget.TerritoryId)
        {
            _fieldTeleportCompleted = false;
            TransitionTo(HuntState.FieldTeleportAetheryte);
            return;
        }

        if (!_nav.IsReady())
        {
            return;
        }

        var rawPos = _activeTarget.WorldPosition;
        var floorPos = MathF.Abs(rawPos.Y) > 0.01f
            ? _nav.PointOnFloor(rawPos, false, 8f)
            : null;

        _navDestination = floorPos ?? rawPos;
        TransitionTo(HuntState.FieldMoveToSpot);
    }

    private void TickFieldMoveToSpot()
    {
        if (_activeTarget == null)
        {
            TransitionTo(HuntState.ResolveMapCoords);
            return;
        }

        var playerPos = GetPlayerPosition();
        var planarDist = Vector2.Distance(
            new Vector2(playerPos.X, playerPos.Z),
            new Vector2(_navDestination.X, _navDestination.Z));

        if (planarDist < 65f && MathF.Abs(_navDestination.Y) < 0.01f)
        {
            var snapped = _nav.PointOnFloor(
                new Vector3(_navDestination.X, playerPos.Y + 25f, _navDestination.Z),
                false,
                60f);
            if (snapped.HasValue)
            {
                _navDestination = snapped.Value;
            }
        }

        var verticalOk = MathF.Abs(_navDestination.Y) < 0.01f || MathF.Abs(playerPos.Y - _navDestination.Y) <= 5.5f;
        if (planarDist <= 3.5f && verticalOk)
        {
            _nav.Stop();
            TransitionTo(HuntState.FieldLandAndDismount);
            return;
        }

        var dist3D = MathF.Abs(_navDestination.Y) < 0.01f
            ? planarDist
            : Vector3.Distance(playerPos, _navDestination);

        // Distance > 30m: mount up and force flying navigation.
        if (dist3D > 30f && !IsMounted() && !_condition[ConditionFlag.InCombat])
        {
            if (_nav.IsMovingOrPathfinding())
            {
                _nav.Stop();
            }

            if (!IsCasting() && CanAttemptAction(1.2))
            {
                _interaction.MountUp();
            }

            return;
        }

        var useFly = dist3D > 30f || IsMounted() || _condition[ConditionFlag.InFlight];
        if (ShouldIssueGroundMove(1.5, 4.0))
        {
            _nav.MoveTo(_navDestination, fly: useFly);
            _lastMoveIssuedUtc = DateTime.UtcNow;
        }
    }

    private void TickFieldLandAndDismount()
    {
        if (_condition[ConditionFlag.InFlight])
        {
            var playerPos = GetPlayerPosition();
            var ground = _nav.PointOnFloor(playerPos, false, 35f);
            if (ground.HasValue && playerPos.Y - ground.Value.Y > 3.5f)
            {
                if (ShouldIssueGroundMove(1.5, 2.5))
                {
                    _nav.MoveTo(ground.Value, fly: true);
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                }

                return;
            }
        }

        if (_nav.IsMovingOrPathfinding())
        {
            _nav.Stop();
        }

        if (IsMounted() || _condition[ConditionFlag.InFlight])
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        _chocoboSummonAttempts = 0;
        TransitionTo(HuntState.FieldCheckChocobo);
    }

    private void TickFieldCheckChocobo()
    {
        if (IsCasting())
        {
            return;
        }

        if (_interaction.GetChocoboTimeLeftSeconds() >= 60f ||
            !_inventory.HasGysahlGreens() ||
            _chocoboSummonAttempts >= 2)
        {
            TransitionTo(HuntState.FieldDig);
            return;
        }

        if (CanAttemptAction(1.6))
        {
            _chocoboSummonAttempts++;
            _stats.AddLog("正在使用基萨尔野菜召唤陆行鸟搭档助战...");
            _interaction.SummonChocobo();
        }
    }

    private void ResetFieldCombatLeash()
    {
        _fieldCombatAnchor = null;
        _fieldLeashReturning = false;
        _fieldLeashStartedUtc = DateTime.MinValue;
        _fieldLeashLastMoveUtc = DateTime.MinValue;
        _fieldLeashCooldownUntilUtc = DateTime.MinValue;
    }

    private void TickFieldDig()
    {
        var chest = _interaction.FindFieldTreasureChest();
        if (chest != null && Vector3.Distance(GetPlayerPosition(), chest.Position) <= 30f)
        {
            _fieldCombatAnchor = chest.Position;
            _activeTarget = null;
            _stats.AddLog($"已挖出宝箱：{chest.Name.TextValue}");
            TransitionTo(HuntState.FieldInteractChest);
            return;
        }

        if (IsCasting() || _condition[ConditionFlag.OccupiedInEvent])
        {
            return;
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        if (CanAttemptAction(1.5))
        {
            _interaction.UseDig();
            ScheduleActionDelay();
        }
    }

    private void TickFieldInteractChest()
    {
        if (_condition[ConditionFlag.InCombat])
        {
            _nav.Stop();
            if (IsMounted())
            {
                _interaction.Dismount();
            }

            var preChest = _interaction.FindFieldTreasureChest();
            if (preChest != null)
            {
                _fieldCombatAnchor = preChest.Position;
            }

            _fieldCombatAnchor ??= _activeTarget?.WorldPosition ?? GetPlayerPosition();
            _stats.AddLog("宝箱守卫已刷出，进入野外宝箱战斗！");
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.FieldCombat, applyActionDelay: false);
            return;
        }

        if (IsBetweenAreas() || IsCasting())
        {
            return;
        }

        if (IsMounted() || _condition[ConditionFlag.InFlight])
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
                ScheduleActionDelay();
            }

            return;
        }

        if (_interaction.TryConfirmSelectYesno())
        {
            _stats.AddLog("已确认开启宝箱弹窗。");
            ScheduleActionDelay();
            return;
        }

        var chest = _interaction.FindFieldTreasureChest();
        if (chest == null)
        {
            if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 3.5)
            {
                _portalScanStartedUtc = DateTime.UtcNow;
                _portalRecordedForCurrentMap = false;
                TransitionTo(HuntState.FieldWaitPortalScan);
            }

            return;
        }

        _fieldCombatAnchor = chest.Position;
        var playerPos = GetPlayerPosition();
        var dist = Vector3.Distance(playerPos, chest.Position);
        if (dist > 2.8f)
        {
            IssueSafeApproachToTarget(
                chest,
                playerPos,
                dist,
                interactRange: 2.8f,
                initialLogMessage: $"靠近野外宝箱：{chest.Name.TextValue} (当前距离 {dist:F1}m > 2.8m)");
            return;
        }

        if (dist <= 3.0f)
        {
            ResetApproachTracking();
            _nav.Stop();
            if (CanAttemptAction(1.2))
            {
                var ok = _interaction.InteractWithObject(chest);
                _stats.AddLog($"尝试开启野外宝箱：{chest.Name.TextValue} (距离:{dist:F1}m, IsTargetable:{chest.IsTargetable}, 交互结果:{ok})");
                ScheduleActionDelay();
            }
        }
    }

    private void TickFieldCombat()
    {
        // Strict movement exclusivity: navigation backend MUST stop unless actively leash-returning to chest.
        if (!_fieldLeashReturning && _nav.IsMovingOrPathfinding())
        {
            _nav.Stop();
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        var liveChest = _interaction.FindFieldTreasureChest();
        if (liveChest != null)
        {
            _fieldCombatAnchor = liveChest.Position;
        }

        _fieldCombatAnchor ??= _activeTarget?.WorldPosition ?? GetPlayerPosition();

        // Only consider genuinely aggroed / in-combat enemies in the overworld so distant passive mobs
        // never trap the state machine or get pulled by auto-targeting rotation plugins.
        var aggroEnemy = _interaction.FindNearbyHostileEnemy(35f, aggroOnly: true);

        if (_condition[ConditionFlag.InCombat] || aggroEnemy != null)
        {
            _combatClearSinceUtc = null;

            if (aggroEnemy != null)
            {
                var currentTarget = _targetManager.Target;
                var currentIsPassiveOrInvalid =
                    currentTarget == null ||
                    !currentTarget.IsValid() ||
                    currentTarget.IsDead ||
                    !currentTarget.IsTargetable ||
                    (currentTarget is IBattleChara bc &&
                     !bc.StatusFlags.HasFlag(Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) &&
                     bc.TargetObjectId == 0 &&
                     Vector3.Distance(GetPlayerPosition(), currentTarget.Position) > 20f);

                if (currentIsPassiveOrInvalid)
                {
                    _targetManager.Target = aggroEnemy;
                }
            }

            if (_config.FieldCombatMaxChestDistance >= 6.0f && _fieldCombatAnchor.HasValue)
            {
                var anchor = _fieldCombatAnchor.Value;
                var playerPos = GetPlayerPosition();
                var distToChest = Vector2.Distance(
                    new Vector2(playerPos.X, playerPos.Z),
                    new Vector2(anchor.X, anchor.Z));
                var returnTargetDist = MathF.Min(5.0f, _config.FieldCombatMaxChestDistance * 0.45f);

                if (_fieldLeashReturning)
                {
                    var leashElapsed = (DateTime.UtcNow - _fieldLeashStartedUtc).TotalSeconds;
                    var timedOut = distToChest > returnTargetDist && leashElapsed >= 6.0;
                    if (distToChest <= returnTargetDist || leashElapsed >= 6.0)
                    {
                        _nav.Stop();
                        _fieldLeashReturning = false;
                        _fieldLeashCooldownUntilUtc = DateTime.UtcNow.AddSeconds(1.2);
                        if (_config.EnableBossModAi)
                        {
                            _combat.SetBossModAiEnabled(true);
                        }

                        _stats.AddLog(timedOut
                            ? $"拉回宝箱超时 ({distToChest:F1}m)，恢复 BossMod AI 自动走位。"
                            : $"已回到宝箱附近 ({distToChest:F1}m)，恢复 BossMod AI 自动走位。");
                    }
                    else if ((DateTime.UtcNow - _fieldLeashLastMoveUtc).TotalSeconds >= 0.8 &&
                             !_nav.IsMovingOrPathfinding())
                    {
                        var floorAnchor = _nav.PointOnFloor(anchor, false, 4f) ?? anchor;
                        if (leashElapsed >= 2.0 || !_nav.MoveTo(floorAnchor, fly: false, tolerance: 2.0f))
                        {
                            _nav.MoveDirect(floorAnchor, fly: false, tolerance: 2.0f);
                        }

                        _fieldLeashLastMoveUtc = DateTime.UtcNow;
                    }
                }
                else if (distToChest > _config.FieldCombatMaxChestDistance &&
                         DateTime.UtcNow >= _fieldLeashCooldownUntilUtc)
                {
                    _fieldLeashReturning = true;
                    _fieldLeashStartedUtc = DateTime.UtcNow;
                    _combat.SetBossModAiEnabled(false);
                    var floorAnchor = _nav.PointOnFloor(anchor, false, 4f) ?? anchor;
                    if (!_nav.MoveTo(floorAnchor, fly: false, tolerance: 2.0f))
                    {
                        _nav.MoveDirect(floorAnchor, fly: false, tolerance: 2.0f);
                    }

                    _fieldLeashLastMoveUtc = DateTime.UtcNow;
                    _stats.AddLog(
                        $"检测到野外战斗偏离宝箱过远 ({distToChest:F1}m > {_config.FieldCombatMaxChestDistance:F1}m)，暂时暂停 BossMod AI 并拉回宝箱附近防止怪物脱战无敌！");
                }
            }

            if (CanAttemptAction(3.0))
            {
                _combat.EngageCombat(_config.EnableBossModAi && !_fieldLeashReturning);
            }

            return;
        }

        // Immediately disengage combat plugin & clear target on the very first out-of-combat tick
        // so rotation auto-targeters cannot lock onto distant passive overworld mobs before we loot.
        if (_combatClearSinceUtc == null)
        {
            if (_fieldLeashReturning)
            {
                _nav.Stop();
            }

            _combat.DisengageCombat();
            _interaction.ClearTarget();
            _combatClearSinceUtc = DateTime.UtcNow;
            return;
        }

        if ((DateTime.UtcNow - _combatClearSinceUtc.Value).TotalSeconds < 0.6)
        {
            return;
        }

        if (_fieldLeashReturning)
        {
            _nav.Stop();
        }

        ResetFieldCombatLeash();
        _combatClearSinceUtc = null;
        _combat.DisengageCombat();
        _interaction.ClearTarget();
        _stats.AddLog("野外宝箱守卫已全部清理（已关闭自动输出并清除目标），上前开启宝箱拾取掉落。");
        ScheduleActionDelay();
        TransitionTo(HuntState.FieldLootChest);
    }

    private void TickFieldLootChest()
    {
        if (_condition[ConditionFlag.InCombat])
        {
            _nav.Stop();
            var combatChest = _interaction.FindFieldTreasureChest();
            if (combatChest != null)
            {
                _fieldCombatAnchor = combatChest.Position;
            }

            _fieldCombatAnchor ??= _activeTarget?.WorldPosition ?? GetPlayerPosition();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.FieldCombat, applyActionDelay: false);
            return;
        }

        if (IsBetweenAreas() || IsCasting())
        {
            return;
        }

        if (_interaction.TryConfirmSelectYesno())
        {
            ScheduleActionDelay();
            return;
        }

        var chest = _interaction.FindFieldTreasureChest();
        if (chest == null)
        {
            _nav.Stop();
            _stats.RecordMapDug();
            _saddlebagVerifiedEmptyThisCycle = false;
            _saddlebagProbeFailCount = 0;
            _portalScanStartedUtc = DateTime.UtcNow;
            _portalRecordedForCurrentMap = false;
            ScheduleActionDelay();
            TransitionTo(HuntState.FieldWaitPortalScan);
            return;
        }

        // Prevent residual auto-targeter lock on distant mobs from interfering with chest looting.
        if (_targetManager.Target != null && _targetManager.Target.GameObjectId != chest.GameObjectId)
        {
            _combat.DisengageCombat();
            _interaction.ClearTarget();
        }

        if (_inventory.GetEmptyMainBagSlots() <= 0)
        {
            _nav.Stop();
            PauseAndAlert(
                "背包已满 (0格)",
                "拾取野外宝箱时检测到主背包剩余空格为 0，已原地暂停（清理背包后点击【继续】即可拾取）。");
            return;
        }

        var playerPos = GetPlayerPosition();
        var dist = Vector3.Distance(playerPos, chest.Position);
        if (dist > 2.8f)
        {
            IssueSafeApproachToTarget(
                chest,
                playerPos,
                dist,
                interactRange: 2.8f,
                initialLogMessage: $"上前拾取野外宝箱：{chest.Name.TextValue} (当前距离 {dist:F1}m > 2.8m)");
            return;
        }

        ResetApproachTracking();
        _nav.Stop();
        if (CanAttemptAction(1.0))
        {
            _combat.DisengageCombat();
            var ok = _interaction.InteractWithObject(chest);
            _stats.AddLog($"尝试拾取野外宝箱：{chest.Name.TextValue} (距离:{dist:F1}m, IsTargetable:{chest.IsTargetable}, 交互结果:{ok})");
            ScheduleActionDelay();
        }
    }

    private void TickFieldWaitPortalScan()
    {
        var portal = _interaction.FindTransferPortal();
        if (portal != null)
        {
            if (!_portalRecordedForCurrentMap)
            {
                _portalRecordedForCurrentMap = true;
                _stats.RecordPortalSpawned();
            }

            TransitionTo(HuntState.FieldEnterPortal);
            return;
        }

        var tierInfo = TreasureMapData.GetTierInfo(_config.SelectedMapTier);
        if (tierInfo.PortalDungeonType == PortalDungeonType.None)
        {
            _stats.AddLog($"[{tierInfo.DisplayName}] 无宝物库魔纹机制，直接进入下一轮挖宝循环。");
            _fieldTeleportCompleted = false;
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if ((DateTime.UtcNow - _portalScanStartedUtc).TotalSeconds >= 4.0)
        {
            _stats.AddLog("原地扫描 4 秒未发现传送魔纹，进入下一轮挖宝循环。");
            _fieldTeleportCompleted = false;
            TransitionTo(HuntState.PreCheckBagAndDurability);
        }
    }

    private void TickFieldEnterPortal()
    {
        if (IsBetweenAreas() || IsInCutscene() || _condition[ConditionFlag.Occupied39])
        {
            return;
        }

        if (_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            if (_condition[ConditionFlag.OccupiedInEvent] || _condition[ConditionFlag.Occupied33])
            {
                return;
            }

            TransitionTo(HuntState.DungeonWaitZoneSettle);
            return;
        }

        if (_interaction.TryConfirmSelectYesno())
        {
            ScheduleActionDelay();
            return;
        }

        if (_condition[ConditionFlag.OccupiedInEvent] || _condition[ConditionFlag.Occupied33])
        {
            return;
        }

        var portal = _interaction.FindTransferPortal();
        if (portal == null)
        {
            if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 4.0)
            {
                TransitionTo(HuntState.PreCheckBagAndDurability);
            }

            return;
        }

        var portalPlayerPos = GetPlayerPosition();
        var portalDist = Vector3.Distance(portalPlayerPos, portal.Position);
        if (portalDist > 3.2f)
        {
            IssueSafeApproachToTarget(
                portal,
                portalPlayerPos,
                portalDist,
                interactRange: 3.2f,
                initialLogMessage: null);
            return;
        }

        ResetApproachTracking();
        if (_nav.IsMovingOrPathfinding())
        {
            _nav.Stop();
        }

        if (CanAttemptAction(1.0))
        {
            _interaction.InteractWithObject(portal);
            ScheduleActionDelay();
        }
    }

    // =========================================================================
    // 4. Treasure Dungeon Full-Clear Flow (Door & Roulette Compatible)
    // =========================================================================

    private void TickDungeonWaitZoneSettle()
    {
        _wasInDungeonCombat = false;
        _dungeonRoomsCleared = 0;
        _dungeonDiagLogged = false;
        _selectedDoorId = 0;
        _dungeonExitObjectId = 0;
        _dungeonFullClearRecorded = false;
        ResetCorridorAdvanceTracking();

        // Strictly avoid any MoveTo / MoveDirect / Stop call before duty has started and barrier is down.
        if (IsTransitioningOrOccupiedInEvent())
        {
            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _dutyStartedObservedUtc = null;
            _dutyWaitStartLogged = false;
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        var stateElapsedSec = (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds;
        if (!IsDungeonDutyStarted() && stateElapsedSec < 18.0)
        {
            _dutyStartedObservedUtc = null;
            if (!_dutyWaitStartLogged)
            {
                _dutyWaitStartLogged = true;
                _stats.AddLog("等待副本任务开始（屏障解除）...");
            }

            return;
        }

        _dutyStartedObservedUtc ??= DateTime.UtcNow;
        if (!_nav.IsReady() || (DateTime.UtcNow - _dutyStartedObservedUtc.Value).TotalSeconds < 1.0)
        {
            return;
        }

        _dutyStartedObservedUtc = null;
        _dutyWaitStartLogged = false;
        _dungeonEntryPosition = GetPlayerPosition();
        ResetDungeonEntryAdvanceTracking();
        _stats.AddLog($"宝物库场景 [{_mapResolver.GetZoneName(_clientState.TerritoryType)}] 已就绪，开始扫描房间。");
        TransitionTo(HuntState.DungeonScanRoom);
    }

    private void TickDungeonScanRoom()
    {
        if (IsBetweenAreas())
        {
            if (_dungeonAdvanceProgressTimestampUtc != DateTime.MinValue)
            {
                _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
            }

            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _stats.AddLog("已被移出宝物库，切回野外继续下一轮挖宝。");
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (TryHandleDungeonHighLowTrap(alwaysConfirmYesno: false))
        {
            return;
        }

        if (IsTransitioningOrOccupiedInEvent())
        {
            if (_dungeonAdvanceProgressTimestampUtc != DateTime.MinValue)
            {
                _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
            }

            return;
        }

        if (!IsDungeonDutyStarted() && (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds < 18.0)
        {
            if (_dungeonAdvanceProgressTimestampUtc != DateTime.MinValue)
            {
                _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
            }

            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(GameInteractionService.DungeonScanRadius) != null)
        {
            _dungeonDiagLogged = false;
            _dungeonEntryPosition = Vector3.Zero;
            ResetDungeonEntryAdvanceTracking();
            _nav.Stop();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat, applyActionDelay: false);
            return;
        }

        var chests = _interaction.FindAllLootChests(GameInteractionService.DungeonScanRadius);
        if (chests.Count > 0)
        {
            _dungeonDiagLogged = false;
            _dungeonEntryPosition = Vector3.Zero;
            ResetDungeonEntryAdvanceTracking();
            _nav.Stop();
            _dungeonObjectiveId = chests[0].GameObjectId;
            _dungeonObjectiveIsAltar = false;
            TransitionTo(HuntState.DungeonMoveToObjective);
            return;
        }

        var altar = _interaction.FindDungeonSummoningAltar(GameInteractionService.DungeonScanRadius);
        if (altar != null)
        {
            _dungeonDiagLogged = false;
            _dungeonEntryPosition = Vector3.Zero;
            ResetDungeonEntryAdvanceTracking();
            _nav.Stop();
            _dungeonObjectiveId = altar.GameObjectId;
            _dungeonObjectiveIsAltar = true;
            TransitionTo(HuntState.DungeonMoveToObjective);
            return;
        }

        var doors = _interaction.FindDungeonDoors(GameInteractionService.DungeonScanRadius);
        if (doors.Count > 0)
        {
            _dungeonDiagLogged = false;
            _dungeonEntryPosition = Vector3.Zero;
            ResetDungeonEntryAdvanceTracking();
            _nav.Stop();
            _selectedDoorId = 0;
            TransitionTo(HuntState.DungeonSelectDoor);
            return;
        }

        var exitObj = _interaction.FindDungeonExitObject(GameInteractionService.DungeonScanRadius);
        if (exitObj != null)
        {
            _dungeonDiagLogged = false;
            _dungeonEntryPosition = Vector3.Zero;
            ResetDungeonEntryAdvanceTracking();
            _nav.Stop();
            _dungeonExitObjectId = exitObj.GameObjectId;
            if (!_dungeonFullClearRecorded)
            {
                _dungeonFullClearRecorded = true;
                _stats.RecordFullClear();
            }

            _stats.AddLog($"检测到宝物库最终层出副本交互物体 [{exitObj.Name.TextValue}]，前往交互离开宝物库！");
            TransitionTo(HuntState.DungeonLeaveDuty);
            return;
        }

        // Never guess full clear or leave duty from an empty scan!
        // Regardless of _dungeonRoomsCleared (0 or > 0), when no enemy/chest/altar/door/exit is visible,
        // advance intelligently to find the teleporter pad / corridor to the next arena.
        DriveDungeonEntrySmartAdvance();
    }

    private void DriveDungeonEntrySmartAdvance()
    {
        var playerPos = GetPlayerPosition();
        var playerXz = new Vector2(playerPos.X, playerPos.Z);

        if (_dungeonEntryPosition == Vector3.Zero)
        {
            _dungeonEntryPosition = playerPos;
        }

        // Detect floor teleporter drop (height difference > 4.5m or displacement > 28m) and reset entry anchor & blocked directions.
        if (_dungeonEntryPosition != Vector3.Zero &&
            (MathF.Abs(playerPos.Y - _dungeonEntryPosition.Y) > 4.5f ||
             Vector3.Distance(playerPos, _dungeonEntryPosition) > 28f))
        {
            _nav.Stop();
            _dungeonEntryPosition = playerPos;
            ResetDungeonEntryAdvanceTracking();
            _dungeonDiagLogged = false;
            _watchdog.RecordRescueSuccess();
            _stats.AddLog("检测到已通过传送阵落至新一层房间，重新扫描可交互目标...");
            return;
        }

        // After clearing a room, allow 1.2s for doors or final exit object to become targetable before advancing.
        if (_dungeonRoomsCleared > 0 && (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds < 1.2)
        {
            return;
        }

        if (_nav.IsReady())
        {
            var advPos = _interaction.FindDungeonEntryAdvanceTarget(
                _dungeonBlockedEntryObjectIds,
                out var isSameFloorEventObj,
                out var advName,
                out var advObjId,
                out var advIsTargetable,
                maxRange: 140f);

            // Immediately lock onto a newly discovered same-floor entry EventObj if not already navigating to it.
            if (advPos.HasValue &&
                isSameFloorEventObj &&
                (!_dungeonHasActiveAdvanceTarget || _dungeonActiveAdvanceObjectId != advObjId))
            {
                var toObjXz = new Vector2(advPos.Value.X - playerPos.X, advPos.Value.Z - playerPos.Z);
                var dirXz = toObjXz.LengthSquared() > 0.001f ? Vector2.Normalize(toObjXz) : new Vector2(0f, -1f);
                var snappedPos = _nav.PointOnFloor(advPos.Value, false, 4f) ?? advPos.Value;
                SetActiveEntryAdvanceTarget(
                    dirXz,
                    snappedPos,
                    advObjId,
                    advIsTargetable,
                    $"同层入口对象 [{advName}]",
                    playerXz);
            }

            // Wall-collision / stall detection:
            // - Regular MoveTo (!useDirect): if 1.5s horizontal displacement < 0.3m (or 2.0s < 0.8m), switch to same-direction MoveDirect once and reset timer.
            // - MoveDirect (useDirect): if 2.5s horizontal displacement < 0.8m, mark direction blocked and switch to next candidate direction.
            if (_dungeonHasActiveAdvanceTarget && _dungeonLastForwardProbeUtc != DateTime.MinValue)
            {
                var horizMoved = Vector2.Distance(playerXz, _dungeonAdvanceCheckPosXz);
                var stallElapsed = _dungeonAdvanceProgressTimestampUtc != DateTime.MinValue
                    ? (DateTime.UtcNow - _dungeonAdvanceProgressTimestampUtc).TotalSeconds
                    : 0.0;

                if (horizMoved >= 0.8f)
                {
                    _dungeonAdvanceCheckPosXz = playerXz;
                    _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
                    _watchdog.RecordRescueSuccess();
                }
                else if (!_dungeonActiveAdvanceUseDirect &&
                         ((stallElapsed >= 1.5 && horizMoved < 0.3f) ||
                          (stallElapsed >= 2.0 && horizMoved < 0.8f)))
                {
                    _nav.Stop();
                    _dungeonActiveAdvanceUseDirect = true;
                    var curDistXz = Vector2.Distance(
                        playerXz,
                        new Vector2(_dungeonActiveAdvanceTargetPos.X, _dungeonActiveAdvanceTargetPos.Z));
                    if (_dungeonActiveAdvanceObjectId == 0 && curDistXz < 2.5f)
                    {
                        _dungeonActiveAdvanceTargetPos =
                            playerPos + (new Vector3(_dungeonActiveAdvanceDir.X, 0f, _dungeonActiveAdvanceDir.Y) * 10f);
                    }

                    _dungeonAdvanceCheckPosXz = playerXz;
                    _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
                    _stats.AddLog(
                        $"宝物库入口常规寻路位移不足（{stallElapsed:F1}s 水平位移 {horizMoved:F2}m），切换同方向直走重试：{_dungeonActiveAdvanceLabel}");
                    _nav.MoveDirect(_dungeonActiveAdvanceTargetPos, fly: false);
                    _dungeonLastForwardProbeUtc = DateTime.UtcNow;
                }
                else if (_dungeonActiveAdvanceUseDirect &&
                         stallElapsed >= 2.5 &&
                         horizMoved < 0.8f)
                {
                    _nav.Stop();
                    BlockEntryAdvanceDirection(_dungeonActiveAdvanceDir, _dungeonActiveAdvanceObjectId);
                    _stats.AddLog(
                        $"宝物库入口直走推进受阻（{_dungeonActiveAdvanceLabel}，2.5s 水平位移 {horizMoved:F2}m < 0.8m），立即停止并切换下一可走方向。");
                    ClearActiveEntryAdvanceTarget();
                }
            }

            // Check arrival or extend along current walkable / direct ray.
            if (_dungeonHasActiveAdvanceTarget)
            {
                var distToTargetXz = Vector2.Distance(
                    playerXz,
                    new Vector2(_dungeonActiveAdvanceTargetPos.X, _dungeonActiveAdvanceTargetPos.Z));

                if (_dungeonActiveAdvanceObjectId != 0)
                {
                    if (_dungeonActiveAdvanceIsTargetableObj && distToTargetXz <= 3.0f)
                    {
                        var entryObj = _objectTable.SearchById(_dungeonActiveAdvanceObjectId);
                        if (entryObj != null && entryObj.IsValid() && entryObj.IsTargetable && CanAttemptAction(1.0))
                        {
                            _interaction.InteractWithObject(entryObj);
                        }
                    }
                }
                else if (distToTargetXz <= 1.8f)
                {
                    if (ProbeWalkableFloorAlongDirection(playerPos, _dungeonActiveAdvanceDir, out var extendedFloor, out _) &&
                        Vector2.Distance(playerXz, new Vector2(extendedFloor.X, extendedFloor.Z)) > 2.0f)
                    {
                        _dungeonActiveAdvanceTargetPos = extendedFloor;
                        _dungeonActiveAdvanceUseDirect = false;
                        _dungeonLastForwardProbeUtc = DateTime.MinValue;
                        _watchdog.RecordRescueSuccess();
                    }
                    else if (_dungeonActiveAdvanceUseDirect)
                    {
                        _dungeonActiveAdvanceTargetPos =
                            playerPos + (new Vector3(_dungeonActiveAdvanceDir.X, 0f, _dungeonActiveAdvanceDir.Y) * 10f);
                        _dungeonLastForwardProbeUtc = DateTime.MinValue;
                        _watchdog.RecordRescueSuccess();
                    }
                    else
                    {
                        _nav.Stop();
                        BlockEntryAdvanceDirection(_dungeonActiveAdvanceDir, 0);
                        ClearActiveEntryAdvanceTarget();
                    }
                }
            }

            if (!_dungeonHasActiveAdvanceTarget)
            {
                SelectNextDungeonEntryAdvanceTarget(playerPos, playerXz);
            }

            if (_dungeonHasActiveAdvanceTarget)
            {
                var distToTargetXz = Vector2.Distance(
                    playerXz,
                    new Vector2(_dungeonActiveAdvanceTargetPos.X, _dungeonActiveAdvanceTargetPos.Z));

                var probeElapsed = (DateTime.UtcNow - _dungeonLastForwardProbeUtc).TotalSeconds;
                if (distToTargetXz > 0.8f &&
                    probeElapsed >= 1.5 &&
                    (_dungeonActiveAdvanceUseDirect || !_nav.IsPathfinding()) &&
                    (!_nav.IsRunning() || probeElapsed >= 3.0))
                {
                    if (_dungeonLastForwardProbeUtc == DateTime.MinValue)
                    {
                        _stats.AddLog(
                            $"宝物库入口智能推进：{_dungeonActiveAdvanceLabel} -> ({_dungeonActiveAdvanceTargetPos.X:F1}, {_dungeonActiveAdvanceTargetPos.Z:F1})");
                        _dungeonAdvanceCheckPosXz = playerXz;
                        _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
                    }

                    if (_dungeonActiveAdvanceUseDirect)
                    {
                        _nav.MoveDirect(_dungeonActiveAdvanceTargetPos, fly: false);
                    }
                    else if (!_nav.MoveTo(_dungeonActiveAdvanceTargetPos, fly: false))
                    {
                        _dungeonActiveAdvanceUseDirect = true;
                        _nav.MoveDirect(_dungeonActiveAdvanceTargetPos, fly: false);
                    }

                    _dungeonLastForwardProbeUtc = DateTime.UtcNow;
                }
            }
        }

        if (!_dungeonDiagLogged && (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds >= 6.0)
        {
            _dungeonDiagLogged = true;
            var stageLabel = _dungeonRoomsCleared == 0 ? "宝物库首层" : $"宝物库（已清 {_dungeonRoomsCleared} 间）";
            _stats.AddLog($"{stageLabel}未见交互目标与出口，持续智能推进寻找传送阵/通道（严禁无出口退本）。附近对象：{_interaction.DescribeNearbyDungeonObjects(GameInteractionService.DungeonScanRadius)}");
        }
    }

    private void SelectNextDungeonEntryAdvanceTarget(Vector3 playerPos, Vector2 playerXz)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var advPos = _interaction.FindDungeonEntryAdvanceTarget(
                _dungeonBlockedEntryObjectIds,
                out var isSameFloorEventObj,
                out var advName,
                out var advObjId,
                out var advIsTargetable,
                maxRange: 140f);

            // 1a. Same-floor non-exit EventObj (teleporter pad / entry device)
            if (advPos.HasValue && isSameFloorEventObj)
            {
                var toObjXz = new Vector2(advPos.Value.X - playerPos.X, advPos.Value.Z - playerPos.Z);
                var dirXz = toObjXz.LengthSquared() > 0.001f ? Vector2.Normalize(toObjXz) : new Vector2(0f, -1f);
                var snappedPos = _nav.PointOnFloor(advPos.Value, false, 4f) ?? advPos.Value;
                SetActiveEntryAdvanceTarget(
                    dirXz,
                    snappedPos,
                    advObjId,
                    advIsTargetable,
                    $"同层入口对象 [{advName}]",
                    playerXz);
                return;
            }

            // 1b. Far / different-floor target (chest / altar / door): probe horizontal direction on current floor
            Vector2? farTargetDir = null;
            if (advPos.HasValue)
            {
                var toFarXz = new Vector2(advPos.Value.X - playerPos.X, advPos.Value.Z - playerPos.Z);
                if (toFarXz.LengthSquared() > 1.0f)
                {
                    var dir = Vector2.Normalize(toFarXz);
                    farTargetDir = dir;
                    if (!IsEntryDirectionBlocked(dir) &&
                        ProbeWalkableFloorAlongDirection(playerPos, dir, out var farFloorPos, out var farReachDist))
                    {
                        SetActiveEntryAdvanceTarget(
                            dir,
                            farFloorPos,
                            0,
                            false,
                            $"远端目标 [{advName}] 水平方向 ({farReachDist:F0}m)",
                            playerXz);
                        return;
                    }
                }
            }

            // 2. Walkable navmesh direction probing: North (0,-1) first -> Center (>8m) -> S/E/W -> 4 Diagonals -> Player Facing fallback
            var candidates = BuildEntryCandidateDirections(playerPos);
            var bestReachDist = 0f;
            var bestFloorPos = Vector3.Zero;
            var bestDir = Vector2.Zero;
            var bestLabel = string.Empty;
            var bestFarAlignment = float.NegativeInfinity;

            foreach (var (dir, label) in candidates)
            {
                if (IsEntryDirectionBlocked(dir))
                {
                    continue;
                }

                if (!ProbeWalkableFloorAlongDirection(playerPos, dir, out var floorPos, out var reachDist))
                {
                    continue;
                }

                var farAlignment = farTargetDir.HasValue ? Vector2.Dot(dir, farTargetDir.Value) : 0f;
                var isBetter = reachDist > bestReachDist + 0.01f ||
                               (farTargetDir.HasValue &&
                                MathF.Abs(reachDist - bestReachDist) <= 0.01f &&
                                farAlignment > bestFarAlignment + 0.05f);

                if (isBetter)
                {
                    bestReachDist = reachDist;
                    bestFloorPos = floorPos;
                    bestDir = dir;
                    bestLabel = label;
                    bestFarAlignment = farAlignment;
                }
            }

            if (bestReachDist > 0f)
            {
                SetActiveEntryAdvanceTarget(
                    bestDir,
                    bestFloorPos,
                    0,
                    false,
                    $"网格可走方向 [{bestLabel}] ({bestReachDist:F0}m)",
                    playerXz,
                    useDirect: false);
                return;
            }

            // 3. Critical meshless fallback: when PointOnFloor returns null across all candidate rays (e.g. Excitatron 6000
            // entry platform / rainbow pad without navmesh polygons), advance via MoveDirect along the first unblocked direction (North first).
            foreach (var (dir, label) in candidates)
            {
                if (IsEntryDirectionBlocked(dir))
                {
                    continue;
                }

                var directTarget = playerPos + (new Vector3(dir.X, 0f, dir.Y) * 10f);
                SetActiveEntryAdvanceTarget(
                    dir,
                    directTarget,
                    0,
                    false,
                    $"无网格直走方向 [{label}] (10m)",
                    playerXz,
                    useDirect: true);
                return;
            }

            // If all attempted directions/objects were blocked, clear the blocked set and retry once.
            if (pass == 0 && (_dungeonBlockedEntryDirections.Count > 0 || _dungeonBlockedEntryObjectIds.Count > 0))
            {
                _dungeonBlockedEntryDirections.Clear();
                _dungeonBlockedEntryObjectIds.Clear();
                _stats.AddLog("宝物库入口候选方向均已尝试，清空阻塞方向记录重新探测...");
                continue;
            }

            break;
        }
    }

    private List<(Vector2 Dir, string Label)> BuildEntryCandidateDirections(Vector3 playerPos)
    {
        const float Diag = 0.70710677f;
        var list = new List<(Vector2 Dir, string Label)>(10);

        // Priority 1: Due North (0, 0, -1), matching Excitatron 6000 / standard dungeon entry -> first teleporter pad axis.
        AddUniqueDirectionCandidate(list, new Vector2(0f, -1f), "北");

        // Priority 2: Toward arena origin (0, 0) if > 8m away (deduplicated against North when already aligned).
        var toCenterXz = new Vector2(-playerPos.X, -playerPos.Z);
        if (toCenterXz.Length() > 8f)
        {
            AddUniqueDirectionCandidate(list, Vector2.Normalize(toCenterXz), "朝场地中心");
        }

        AddUniqueDirectionCandidate(list, new Vector2(0f, 1f), "南");
        AddUniqueDirectionCandidate(list, new Vector2(1f, 0f), "东");
        AddUniqueDirectionCandidate(list, new Vector2(-1f, 0f), "西");

        AddUniqueDirectionCandidate(list, new Vector2(Diag, -Diag), "东北");
        AddUniqueDirectionCandidate(list, new Vector2(-Diag, -Diag), "西北");
        AddUniqueDirectionCandidate(list, new Vector2(Diag, Diag), "东南");
        AddUniqueDirectionCandidate(list, new Vector2(-Diag, Diag), "西南");

        var playerRot = _objectTable.LocalPlayer?.Rotation ?? 0f;
        var facingDir = new Vector2(MathF.Sin(playerRot), MathF.Cos(playerRot));
        if (facingDir.LengthSquared() > 0.001f)
        {
            AddUniqueDirectionCandidate(list, Vector2.Normalize(facingDir), "当前朝向兜底");
        }

        return list;
    }

    private static void AddUniqueDirectionCandidate(List<(Vector2 Dir, string Label)> list, Vector2 dir, string label)
    {
        foreach (var (existingDir, _) in list)
        {
            if (Vector2.Dot(existingDir, dir) >= 0.96f)
            {
                return;
            }
        }

        list.Add((dir, label));
    }

    private bool ProbeWalkableFloorAlongDirection(
        Vector3 playerPos,
        Vector2 dirXz,
        out Vector3 furthestFloorPoint,
        out float maxReachableDist)
    {
        furthestFloorPoint = Vector3.Zero;
        maxReachableDist = 0f;

        if (dirXz.LengthSquared() < 0.001f)
        {
            return false;
        }

        var unitXz = Vector2.Normalize(dirXz);
        var dir3 = new Vector3(unitXz.X, 0f, unitXz.Y);
        ReadOnlySpan<float> probeDistances = [4f, 8f, 12f, 16f];

        foreach (var d in probeDistances)
        {
            var samplePos = playerPos + (dir3 * d);
            var floor = _nav.PointOnFloor(samplePos, false, 2.5f);
            if (!floor.HasValue)
            {
                break;
            }

            var f = floor.Value;
            if (MathF.Abs(f.Y - playerPos.Y) > 2.5f)
            {
                break;
            }

            var horizOffset = Vector2.Distance(
                new Vector2(samplePos.X, samplePos.Z),
                new Vector2(f.X, f.Z));
            if (horizOffset >= 1.8f)
            {
                break;
            }

            furthestFloorPoint = f;
            maxReachableDist = d;
        }

        return maxReachableDist > 0f;
    }

    private bool IsEntryDirectionBlocked(Vector2 dirXz)
    {
        if (dirXz.LengthSquared() < 0.001f)
        {
            return false;
        }

        var unit = Vector2.Normalize(dirXz);
        foreach (var blocked in _dungeonBlockedEntryDirections)
        {
            if (Vector2.Dot(blocked, unit) >= 0.90f)
            {
                return true;
            }
        }

        return false;
    }

    private void BlockEntryAdvanceDirection(Vector2 dirXz, ulong objectId)
    {
        if (objectId != 0)
        {
            _dungeonBlockedEntryObjectIds.Add(objectId);
        }

        if (dirXz.LengthSquared() > 0.001f && !IsEntryDirectionBlocked(dirXz))
        {
            _dungeonBlockedEntryDirections.Add(Vector2.Normalize(dirXz));
        }
    }

    private void SetActiveEntryAdvanceTarget(
        Vector2 dirXz,
        Vector3 targetPos,
        ulong objectId,
        bool isTargetableObj,
        string label,
        Vector2 playerXz,
        bool useDirect = false)
    {
        _dungeonHasActiveAdvanceTarget = true;
        _dungeonActiveAdvanceUseDirect = useDirect;
        _dungeonActiveAdvanceDir = dirXz.LengthSquared() > 0.001f ? Vector2.Normalize(dirXz) : new Vector2(0f, -1f);
        _dungeonActiveAdvanceTargetPos = targetPos;
        _dungeonActiveAdvanceObjectId = objectId;
        _dungeonActiveAdvanceIsTargetableObj = isTargetableObj;
        _dungeonActiveAdvanceLabel = label;
        _dungeonAdvanceCheckPosXz = playerXz;
        _dungeonAdvanceProgressTimestampUtc = DateTime.UtcNow;
        _dungeonLastForwardProbeUtc = DateTime.MinValue;
    }

    private void ClearActiveEntryAdvanceTarget()
    {
        _dungeonHasActiveAdvanceTarget = false;
        _dungeonActiveAdvanceUseDirect = false;
        _dungeonActiveAdvanceDir = Vector2.Zero;
        _dungeonActiveAdvanceTargetPos = Vector3.Zero;
        _dungeonActiveAdvanceObjectId = 0;
        _dungeonActiveAdvanceIsTargetableObj = false;
        _dungeonActiveAdvanceLabel = string.Empty;
        _dungeonAdvanceProgressTimestampUtc = DateTime.MinValue;
        _dungeonLastForwardProbeUtc = DateTime.MinValue;
    }

    private void ResetDungeonEntryAdvanceTracking()
    {
        _dungeonBlockedEntryDirections.Clear();
        _dungeonBlockedEntryObjectIds.Clear();
        ClearActiveEntryAdvanceTarget();
    }

    private void ResetCorridorAdvanceTracking()
    {
        _corridorProbeStepIndex = 0;
        _corridorEndReachedUtc = null;
        _corridorUseDirectMove = false;
        _corridorDirectFallbackLogged = false;
        _corridorProgressCheckPosXz = Vector2.Zero;
        _corridorProgressTimestampUtc = DateTime.MinValue;
    }

    private bool TryHandleDungeonHighLowTrap(bool alwaysConfirmYesno)
    {
        var highLowOpen = _interaction.IsTreasureHighLowOpen();
        if (!highLowOpen)
        {
            _highLowDeclineAttempts = 0;
        }
        else
        {
            _wasHighLowActive = true;
        }

        if ((alwaysConfirmYesno || highLowOpen || _wasHighLowActive) &&
            _interaction.TryConfirmSelectYesno())
        {
            _nav.Stop();
            if (highLowOpen || _wasHighLowActive)
            {
                _stats.AddLog("已确认强欲陷阱【不挑战解除陷阱】弹窗，等待宝箱开启消失...");
            }

            _watchdog.RecordRescueSuccess();
            ScheduleActionDelay();
            return true;
        }

        if (highLowOpen)
        {
            _nav.Stop();
            if (CanAttemptAction(0.9))
            {
                var attempt = _highLowDeclineAttempts++;
                var clicked = _interaction.TryDeclineTreasureHighLow(attempt, out var diag);
                _stats.AddLog(
                    $"检测到强欲陷阱，自动选择【不挑战解除陷阱】... (第 {attempt + 1} 次，{(clicked ? "已触发" : "等待就绪")}：{diag})");
                if (attempt < 4)
                {
                    _watchdog.RecordRescueSuccess();
                }

                ScheduleActionDelay();
            }

            return true;
        }

        if (_wasHighLowActive &&
            !_condition[ConditionFlag.OccupiedInEvent] &&
            !_condition[ConditionFlag.Occupied33])
        {
            _wasHighLowActive = false;
        }

        return false;
    }

    private void TickDungeonMoveToObjective()
    {
        if (!IsBetweenAreas() && !_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _fieldTeleportCompleted = false;
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(35f) != null)
        {
            _nav.Stop();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat);
            return;
        }

        var targetObj = ResolveCurrentDungeonObjective();
        if (targetObj == null || !targetObj.IsValid() || !targetObj.IsTargetable)
        {
            _nav.Stop();
            TransitionTo(HuntState.DungeonScanRoom);
            return;
        }

        var playerPos = GetPlayerPosition();
        var dist = Vector3.Distance(playerPos, targetObj.Position);
        if (dist <= 3.2f)
        {
            ResetApproachTracking();
            _nav.Stop();
            TransitionTo(HuntState.DungeonInteractObjective);
            return;
        }

        IssueSafeApproachToTarget(
            targetObj,
            playerPos,
            dist,
            interactRange: 3.2f,
            initialLogMessage: null);
    }

    private void TickDungeonInteractObjective()
    {
        if (IsBetweenAreas())
        {
            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _stats.AddLog("转盘/机关触发驱逐退场，切回野外继续下一轮挖宝。");
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (TryHandleDungeonHighLowTrap(alwaysConfirmYesno: true))
        {
            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(40f) != null)
        {
            _nav.Stop();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat);
            return;
        }

        if (IsTransitioningOrOccupiedInEvent())
        {
            return;
        }

        var targetObj = ResolveCurrentDungeonObjective();
        if (targetObj == null || !targetObj.IsValid() || !targetObj.IsTargetable)
        {
            // For roulette summoning altar, wait briefly while wheel finishes spinning and spawns monsters/atomos.
            if (_dungeonObjectiveIsAltar && (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds < 6.0)
            {
                return;
            }

            if (!_dungeonObjectiveIsAltar)
            {
                _dungeonRoomsCleared++;
            }

            TransitionTo(HuntState.DungeonScanRoom);
            return;
        }

        if (!_dungeonObjectiveIsAltar && _inventory.GetEmptyMainBagSlots() <= 0)
        {
            _nav.Stop();
            PauseAndAlert(
                "背包已满 (0格)",
                "副本内交互宝箱时检测到主背包剩余空格为 0，已原地暂停（清理背包后点击【继续】即可恢复）。");
            return;
        }

        if (Vector3.Distance(GetPlayerPosition(), targetObj.Position) > 3.5f)
        {
            TransitionTo(HuntState.DungeonMoveToObjective);
            return;
        }

        if (CanAttemptAction(1.0))
        {
            _interaction.InteractWithObject(targetObj);
            ScheduleActionDelay();
        }
    }

    private IGameObject? ResolveCurrentDungeonObjective()
    {
        if (_dungeonObjectiveId != 0)
        {
            var byId = _objectTable.SearchById(_dungeonObjectiveId);
            if (byId != null && byId.IsValid() && byId.IsTargetable)
            {
                return byId;
            }
        }

        return _dungeonObjectiveIsAltar
            ? _interaction.FindDungeonSummoningAltar()
            : _interaction.FindFieldTreasureChest();
    }

    private void TickDungeonCombat()
    {
        _wasInDungeonCombat = true;

        // Strict movement exclusivity: prevent navigation backend from fighting BossMod AI dodging.
        if (_nav.IsMovingOrPathfinding())
        {
            _nav.Stop();
        }

        var enemy = _interaction.FindNearbyHostileEnemy(45f);
        if (enemy != null && (_targetManager.Target == null || _targetManager.Target.IsDead || !_targetManager.Target.IsTargetable))
        {
            _targetManager.Target = enemy;
        }

        if (_condition[ConditionFlag.InCombat] || enemy != null)
        {
            _combatClearSinceUtc = null;
            if (CanAttemptAction(3.0))
            {
                _combat.EngageCombat(_config.EnableBossModAi);
            }

            return;
        }

        _combatClearSinceUtc ??= DateTime.UtcNow;
        if ((DateTime.UtcNow - _combatClearSinceUtc.Value).TotalSeconds < 1.3)
        {
            return;
        }

        _combatClearSinceUtc = null;
        _wasInDungeonCombat = false;
        _combat.DisengageCombat();
        _lastKnownDungeonChestCount = _interaction.FindAllLootChests().Count;
        _stats.AddLog($"房间怪物已清完，检测到 {_lastKnownDungeonChestCount} 个战利品宝箱待拾取。");
        TransitionTo(HuntState.DungeonLootAllChests);
    }

    private void TickDungeonLootAllChests()
    {
        if (IsBetweenAreas())
        {
            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (TryHandleDungeonHighLowTrap(alwaysConfirmYesno: true))
        {
            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(35f) != null)
        {
            _nav.Stop();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat);
            return;
        }

        if (IsTransitioningOrOccupiedInEvent())
        {
            return;
        }

        var chests = _interaction.FindAllLootChests(GameInteractionService.DungeonScanRadius);
        if (chests.Count == 0)
        {
            _nav.Stop();
            _dungeonRoomsCleared++;
            _stats.AddLog($"当前层战利品宝箱已全部清空（已通关房间数：{_dungeonRoomsCleared}），返回扫描选门或出口。");
            ScheduleActionDelay();
            TransitionTo(HuntState.DungeonScanRoom);
            return;
        }

        if (chests.Count < _lastKnownDungeonChestCount)
        {
            _lastKnownDungeonChestCount = chests.Count;
            _watchdog.RecordRescueSuccess();
        }

        if (_inventory.GetEmptyMainBagSlots() <= 0)
        {
            _nav.Stop();
            PauseAndAlert(
                "背包已满 (0格)",
                $"副本内尚有 {chests.Count} 个宝箱未拾取，但主背包剩余空格为 0，已原地暂停（清理背包后点击【继续】即可恢复）。");
            return;
        }

        var nearestChest = chests[0];
        var playerPos = GetPlayerPosition();
        var dist = Vector3.Distance(playerPos, nearestChest.Position);
        if (dist > 3.2f)
        {
            IssueSafeApproachToTarget(
                nearestChest,
                playerPos,
                dist,
                interactRange: 3.2f,
                initialLogMessage: null);
            return;
        }

        ResetApproachTracking();
        _nav.Stop();
        if (CanAttemptAction(0.9))
        {
            _interaction.InteractWithObject(nearestChest);
            ScheduleActionDelay();
        }
    }

    private void TickDungeonSelectDoor()
    {
        if (IsBetweenAreas())
        {
            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (TryHandleDungeonHighLowTrap(alwaysConfirmYesno: false))
        {
            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(35f) != null)
        {
            _nav.Stop();
            _selectedDoorId = 0;
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat);
            return;
        }

        if (IsInCutscene())
        {
            return;
        }

        IGameObject? door = _selectedDoorId != 0 ? _objectTable.SearchById(_selectedDoorId) : null;
        var doorAnimStarted = door != null && door.IsValid() && !door.IsTargetable;
        if (!doorAnimStarted)
        {
            var remainingChests = _interaction.FindAllLootChests(GameInteractionService.DungeonScanRadius);
            if (remainingChests.Count > 0)
            {
                _nav.Stop();
                _selectedDoorId = 0;
                _lastKnownDungeonChestCount = remainingChests.Count;
                _stats.AddLog($"选门阶段检测到房间内仍有 {remainingChests.Count} 个宝箱未开启，优先前往开完宝箱再选门！");
                TransitionTo(HuntState.DungeonLootAllChests);
                return;
            }
        }

        if (door == null || !door.IsValid())
        {
            var chosen = _interaction.SelectDungeonDoor(_config.DoorPreference);
            if (chosen == null)
            {
                TransitionTo(HuntState.DungeonScanRoom);
                return;
            }

            door = chosen;
            _selectedDoorId = door.GameObjectId;
            _selectedDoorPosition = door.Position;
            _preDoorPlayerPosition = GetPlayerPosition();
            var doorPrefLabel = _config.DoorPreference switch
            {
                DoorPreference.Left => "固定左门",
                DoorPreference.Right => "固定右门",
                DoorPreference.Random => "随机选门",
                _ => _config.DoorPreference.ToString(),
            };
            _stats.AddLog($"按选门策略 [{doorPrefLabel}] 锁定目标门：{door.Name.TextValue}");
        }

        if (!door.IsTargetable)
        {
            _nav.Stop();
            _selectedDoorId = 0;
            _doorAnimStartedUtc = DateTime.UtcNow;
            TransitionTo(HuntState.DungeonWaitingDoorAnimation);
            return;
        }

        var doorPlayerPos = GetPlayerPosition();
        var doorDist = Vector3.Distance(doorPlayerPos, door.Position);
        if (doorDist > 3.2f)
        {
            IssueSafeApproachToTarget(
                door,
                doorPlayerPos,
                doorDist,
                interactRange: 3.2f,
                initialLogMessage: null);
            return;
        }

        ResetApproachTracking();
        _nav.Stop();
        _selectedDoorPosition = door.Position;

        if (_interaction.TryConfirmSelectYesno())
        {
            _selectedDoorId = 0;
            _doorAnimStartedUtc = DateTime.UtcNow;
            ScheduleActionDelay();
            TransitionTo(HuntState.DungeonWaitingDoorAnimation);
            return;
        }

        if (CanAttemptAction(1.0))
        {
            _interaction.InteractWithObject(door);
            ScheduleActionDelay();
        }
    }

    private void TickDungeonWaitingDoorAnimation()
    {
        _interaction.TryConfirmSelectYesno();

        // Wait patiently through dramatic door opening, black-screen fade, and rainbow-door fake-out revival.
        if (IsTransitioningOrOccupiedInEvent())
        {
            return;
        }

        if ((DateTime.UtcNow - _doorAnimStartedUtc).TotalSeconds < 2.8)
        {
            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _stats.AddLog("选门未命中，已被传送出宝物库，准备开启下一张宝图。");
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        _dungeonRoomsCleared++;
        ResetCorridorAdvanceTracking();
        _stats.AddLog("大门已成功开启（或触发彩虹门逆转），穿过门前往下一层传送阵！");
        TransitionTo(HuntState.DungeonMoveCorridor);
    }

    private void TickDungeonMoveCorridor()
    {
        if (IsTransitioningOrOccupiedInEvent())
        {
            if (_corridorProgressTimestampUtc != DateTime.MinValue)
            {
                _corridorProgressTimestampUtc = DateTime.UtcNow;
            }

            return;
        }

        if (!_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            ResetCorridorAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        var playerPos = GetPlayerPosition();

        // Detect floor drop / teleporter pad transfer to the next floor relative to the opened door position.
        if (_selectedDoorPosition != Vector3.Zero &&
            (MathF.Abs(playerPos.Y - _selectedDoorPosition.Y) > 4.5f ||
             Vector3.Distance(playerPos, _selectedDoorPosition) > 28f))
        {
            _nav.Stop();
            _dungeonEntryPosition = playerPos;
            ResetDungeonEntryAdvanceTracking();
            ResetCorridorAdvanceTracking();
            _dungeonDiagLogged = false;
            _stats.AddLog("检测到已通过门后传送阵进入下一层，切换扫描新房间！");
            TransitionTo(HuntState.DungeonScanRoom);
            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(35f) != null)
        {
            _nav.Stop();
            ResetCorridorAdvanceTracking();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat);
            return;
        }

        var chests = _interaction.FindAllLootChests();
        var altar = _interaction.FindDungeonSummoningAltar();
        var exitObj = _interaction.FindDungeonExitObject();
        if (chests.Count > 0 || altar != null || exitObj != null)
        {
            _nav.Stop();
            _dungeonEntryPosition = playerPos;
            ResetDungeonEntryAdvanceTracking();
            ResetCorridorAdvanceTracking();
            TransitionTo(HuntState.DungeonScanRoom);
            return;
        }

        var forward = _selectedDoorPosition - _preDoorPlayerPosition;
        forward.Y = 0f;

        if (forward.LengthSquared() < 0.25f)
        {
            var rot = _objectTable.LocalPlayer?.Rotation ?? 0f;
            forward = new Vector3(MathF.Sin(rot), 0f, MathF.Cos(rot));
        }

        forward = Vector3.Normalize(forward);

        var playerXz = new Vector2(playerPos.X, playerPos.Z);

        // Step progressively deeper behind the door [10m, 16m, 22m, 28m] so the player walks all the way
        // through the doorway onto the rainbow teleporter pad (never stopping early at 6-8m).
        ReadOnlySpan<float> probeDistances = [10f, 16f, 22f, 28f];
        var stepIdx = Math.Clamp(_corridorProbeStepIndex, 0, probeDistances.Length - 1);
        var stepDist = probeDistances[stepIdx];
        var rawStepTarget = _selectedDoorPosition + (forward * stepDist);

        Vector3? snappedTarget = null;
        if (!_corridorUseDirectMove)
        {
            var snapped = _nav.PointOnFloor(rawStepTarget, false, 4.5f);
            if (snapped.HasValue &&
                MathF.Abs(snapped.Value.Y - playerPos.Y) <= 3.0f &&
                Vector3.Dot(snapped.Value - _selectedDoorPosition, forward) >= stepDist - 3.5f)
            {
                snappedTarget = snapped.Value;
            }
        }

        if (!snappedTarget.HasValue && !_corridorUseDirectMove)
        {
            _corridorUseDirectMove = true;
            if (!_corridorDirectFallbackLogged)
            {
                _corridorDirectFallbackLogged = true;
                _stats.AddLog($"门后 {stepDist:F0}m 无有效同层导航网格，持续直走穿门踩彩虹传送阵...");
            }
        }

        var activeTarget = _corridorUseDirectMove ? rawStepTarget : snappedTarget!.Value;
        var distToTargetXz = Vector2.Distance(playerXz, new Vector2(activeTarget.X, activeTarget.Z));

        // Advance through intermediate steps [10f -> 16f -> 22f -> 28f]; do not return to DungeonScanRoom before the final step!
        while (distToTargetXz <= 1.8f && stepIdx < probeDistances.Length - 1)
        {
            stepIdx++;
            _corridorProbeStepIndex = stepIdx;
            _corridorEndReachedUtc = null;
            _lastMoveIssuedUtc = DateTime.MinValue;
            _corridorProgressCheckPosXz = playerXz;
            _corridorProgressTimestampUtc = DateTime.UtcNow;
            _watchdog.RecordRescueSuccess();

            stepDist = probeDistances[stepIdx];
            rawStepTarget = _selectedDoorPosition + (forward * stepDist);
            snappedTarget = null;
            if (!_corridorUseDirectMove)
            {
                var snapped = _nav.PointOnFloor(rawStepTarget, false, 4.5f);
                if (snapped.HasValue &&
                    MathF.Abs(snapped.Value.Y - playerPos.Y) <= 3.0f &&
                    Vector3.Dot(snapped.Value - _selectedDoorPosition, forward) >= stepDist - 3.5f)
                {
                    snappedTarget = snapped.Value;
                }
                else
                {
                    _corridorUseDirectMove = true;
                    if (!_corridorDirectFallbackLogged)
                    {
                        _corridorDirectFallbackLogged = true;
                        _stats.AddLog($"门后 {stepDist:F0}m 无有效同层导航网格，切换直走继续穿门踩彩虹传送阵...");
                    }
                }
            }

            activeTarget = _corridorUseDirectMove ? rawStepTarget : snappedTarget!.Value;
            distToTargetXz = Vector2.Distance(playerXz, new Vector2(activeTarget.X, activeTarget.Z));
        }

        // Only after reaching the final step (28m) and dwelling >= 3.0s without teleporting or finding new targets, return to DungeonScanRoom.
        if (distToTargetXz <= 1.8f && stepIdx >= probeDistances.Length - 1)
        {
            _nav.Stop();
            _corridorEndReachedUtc ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - _corridorEndReachedUtc.Value).TotalSeconds >= 3.0)
            {
                ResetCorridorAdvanceTracking();
                _dungeonEntryPosition = playerPos;
                ResetDungeonEntryAdvanceTracking();
                TransitionTo(HuntState.DungeonScanRoom);
            }

            return;
        }

        // Monitor movement progress: switch MoveTo -> MoveDirect if stalled >= 1.5s (< 0.3m).
        if (_corridorProgressTimestampUtc != DateTime.MinValue)
        {
            var corridorMoved = Vector2.Distance(playerXz, _corridorProgressCheckPosXz);
            if (corridorMoved >= 0.6f)
            {
                _corridorProgressCheckPosXz = playerXz;
                _corridorProgressTimestampUtc = DateTime.UtcNow;
                _watchdog.RecordRescueSuccess();
            }
            else
            {
                var stallSec = (DateTime.UtcNow - _corridorProgressTimestampUtc).TotalSeconds;
                if (!_corridorUseDirectMove &&
                    !_nav.IsPathfinding() &&
                    stallSec >= 1.5 &&
                    corridorMoved < 0.3f)
                {
                    _nav.Stop();
                    _corridorUseDirectMove = true;
                    _corridorProgressCheckPosXz = playerXz;
                    _corridorProgressTimestampUtc = DateTime.UtcNow;
                    _corridorEndReachedUtc = null;
                    if (!_corridorDirectFallbackLogged)
                    {
                        _corridorDirectFallbackLogged = true;
                        _stats.AddLog($"门后走廊常规寻路 1.5s 位移不足，切换直走穿门踩传送阵 ({stepDist:F0}m)...");
                    }

                    _nav.MoveDirect(rawStepTarget, fly: false);
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                    return;
                }

                if (_corridorUseDirectMove && stallSec >= 2.2 && corridorMoved < 0.4f)
                {
                    if (stepIdx < probeDistances.Length - 1)
                    {
                        _corridorProbeStepIndex = stepIdx + 1;
                        _corridorProgressCheckPosXz = playerXz;
                        _corridorProgressTimestampUtc = DateTime.UtcNow;
                        _lastMoveIssuedUtc = DateTime.MinValue;
                        return;
                    }

                    _nav.Stop();
                    _corridorEndReachedUtc ??= DateTime.UtcNow;
                    if ((DateTime.UtcNow - _corridorEndReachedUtc.Value).TotalSeconds >= 3.0)
                    {
                        ResetCorridorAdvanceTracking();
                        _dungeonEntryPosition = playerPos;
                        ResetDungeonEntryAdvanceTracking();
                        TransitionTo(HuntState.DungeonScanRoom);
                    }

                    return;
                }
            }
        }

        _corridorEndReachedUtc = null;
        var shouldDispatch = _corridorUseDirectMove
            ? ((DateTime.UtcNow - _lastMoveIssuedUtc).TotalSeconds >= 1.5 &&
               (!_nav.IsRunning() || (DateTime.UtcNow - _lastMoveIssuedUtc).TotalSeconds >= 2.5))
            : ShouldIssueGroundMove(1.5, 2.5);

        if (shouldDispatch)
        {
            if (_corridorProgressTimestampUtc == DateTime.MinValue)
            {
                _corridorProgressCheckPosXz = playerXz;
                _corridorProgressTimestampUtc = DateTime.UtcNow;
            }

            if (_corridorUseDirectMove)
            {
                _nav.MoveDirect(rawStepTarget, fly: false);
            }
            else if (!_nav.MoveTo(activeTarget, fly: false))
            {
                _corridorUseDirectMove = true;
                _nav.MoveDirect(rawStepTarget, fly: false);
            }

            _lastMoveIssuedUtc = DateTime.UtcNow;
        }
    }

    private void TickDungeonLeaveDuty()
    {
        _wasInDungeonCombat = false;

        if (!IsBetweenAreas() && !_mapResolver.IsInTreasureDungeon(_clientState.TerritoryType))
        {
            if (!_dungeonFullClearRecorded)
            {
                _dungeonFullClearRecorded = true;
                _stats.RecordFullClear();
            }

            _dungeonExitObjectId = 0;
            _stats.AddLog("宝物库下底通关退本完成，切回野外继续下一张宝图。");
            _fieldTeleportCompleted = false;
            ResetDungeonEntryAdvanceTracking();
            TransitionTo(HuntState.PreCheckBagAndDurability);
            return;
        }

        if (IsBetweenAreas() || IsInCutscene() || _condition[ConditionFlag.Occupied39])
        {
            return;
        }

        if (_interaction.TryConfirmSelectYesno())
        {
            _nav.Stop();
            if (!_dungeonFullClearRecorded)
            {
                _dungeonFullClearRecorded = true;
                _stats.RecordFullClear();
            }

            ScheduleActionDelay();
            return;
        }

        if (_condition[ConditionFlag.InCombat] || _interaction.FindNearbyHostileEnemy(35f) != null)
        {
            _nav.Stop();
            _combat.EngageCombat(_config.EnableBossModAi);
            TransitionTo(HuntState.DungeonCombat);
            return;
        }

        IGameObject? exitObj = null;
        if (_dungeonExitObjectId != 0)
        {
            var byId = _objectTable.SearchById(_dungeonExitObjectId);
            if (byId != null && byId.IsValid() && byId.IsTargetable)
            {
                exitObj = byId;
            }
        }

        exitObj ??= _interaction.FindDungeonExitObject(GameInteractionService.DungeonScanRadius);

        if (exitObj != null)
        {
            _dungeonExitObjectId = exitObj.GameObjectId;
            var exitPlayerPos = GetPlayerPosition();
            var exitDist = Vector3.Distance(exitPlayerPos, exitObj.Position);
            if (exitDist > 3.2f)
            {
                IssueSafeApproachToTarget(
                    exitObj,
                    exitPlayerPos,
                    exitDist,
                    interactRange: 3.2f,
                    initialLogMessage: null);
                return;
            }

            ResetApproachTracking();
            _nav.Stop();
            if (_condition[ConditionFlag.OccupiedInEvent] || _condition[ConditionFlag.Occupied33])
            {
                return;
            }

            if (CanAttemptAction(1.0))
            {
                if (!_dungeonFullClearRecorded)
                {
                    _dungeonFullClearRecorded = true;
                    _stats.RecordFullClear();
                }

                _stats.AddLog($"已到达宝物库出口 [{exitObj.Name.TextValue}]，交互确认离开副本...");
                _interaction.InteractWithObject(exitObj);
                ScheduleActionDelay();
            }

            return;
        }

        if (_condition[ConditionFlag.OccupiedInEvent] || _condition[ConditionFlag.Occupied33])
        {
            return;
        }

        // Only use duty-leave API fallback if an exit object was already confirmed earlier in this run and stalled > 10s.
        if (_dungeonFullClearRecorded &&
            (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds >= 10.0 &&
            CanAttemptAction(1.5) &&
            _interaction.CanLeaveDuty())
        {
            _interaction.LeaveDuty();
            ScheduleActionDelay();
            return;
        }

        if (!_dungeonFullClearRecorded)
        {
            TransitionTo(HuntState.DungeonScanRoom);
        }
    }

    // =========================================================================
    // 5. Global Field Combat Interrupt Handler
    // =========================================================================

    private void TickGlobalCombatInterrupt()
    {
        if (_nav.IsMovingOrPathfinding())
        {
            _nav.Stop();
        }

        if (IsMounted())
        {
            if (CanAttemptAction(0.8))
            {
                _interaction.Dismount();
            }

            return;
        }

        if (_condition[ConditionFlag.InCombat])
        {
            var enemy = _interaction.FindNearbyHostileEnemy(40f, aggroOnly: true);
            if (enemy != null && (_targetManager.Target == null || _targetManager.Target.IsDead || !_targetManager.Target.IsTargetable))
            {
                _targetManager.Target = enemy;
            }

            if (CanAttemptAction(3.0))
            {
                _combat.EngageCombat(_config.EnableBossModAi);
            }

            return;
        }

        _combat.DisengageCombat();
        _interaction.ClearTarget();
        var resumeTarget = _interruptedState ?? HuntState.PreCheckBagAndDurability;
        _interruptedState = null;
        _stats.AddLog($"野外遇敌已解决，恢复执行 [{resumeTarget.GetDisplayName()}]。");
        TransitionTo(resumeTarget);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private Vector3 GetPlayerPosition() => _objectTable.LocalPlayer?.Position ?? Vector3.Zero;

    private bool IsMounted() =>
        _condition[ConditionFlag.Mounted] || _condition[ConditionFlag.RidingPillion];

    private bool IsCasting() =>
        _condition[ConditionFlag.Casting] || _condition[ConditionFlag.Casting87];

    private bool IsBetweenAreas() =>
        _condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51];

    private bool IsInCutscene() =>
        _condition[ConditionFlag.OccupiedInCutSceneEvent] ||
        _condition[ConditionFlag.WatchingCutscene] ||
        _condition[ConditionFlag.WatchingCutscene78] ||
        _condition[ConditionFlag.Occupied38] ||
        _condition[ConditionFlag.Occupied39];

    private bool IsTransitioningOrOccupiedInEvent() =>
        IsBetweenAreas() ||
        IsInCutscene() ||
        _condition[ConditionFlag.OccupiedInEvent] ||
        _condition[ConditionFlag.Occupied33] ||
        _condition[ConditionFlag.Occupied39];

    private bool IsDungeonDutyStarted()
    {
        try
        {
            var dutyState = _dutyState ?? Svc.DutyState;
            return dutyState != null && dutyState.IsDutyStarted;
        }
        catch
        {
            return false;
        }
    }

    private bool ShouldIssueGroundMove(double minCooldownSec = 1.5, double refreshIntervalSec = 3.5)
    {
        var elapsed = (DateTime.UtcNow - _lastMoveIssuedUtc).TotalSeconds;
        if (elapsed < minCooldownSec)
        {
            return false;
        }

        if (_nav.IsPathfinding())
        {
            return false;
        }

        return !_nav.IsRunning() || elapsed >= refreshIntervalSec;
    }

    private void ResetApproachTracking()
    {
        _approachTargetObjectId = 0;
        _approachLastCheckPlayerPos = Vector3.Zero;
        _approachLastMoveCheckUtc = DateTime.MinValue;
        _approachStallCount = 0;
    }

    private void IssueSafeApproachToTarget(
        IGameObject targetObj,
        Vector3 playerPos,
        float currentDist,
        float interactRange,
        string? initialLogMessage)
    {
        var now = DateTime.UtcNow;
        if (_approachTargetObjectId != targetObj.GameObjectId)
        {
            ResetApproachTracking();
            _approachTargetObjectId = targetObj.GameObjectId;
        }

        var stallTriggered = false;
        if (_approachLastMoveCheckUtc != DateTime.MinValue)
        {
            var moved = Vector3.Distance(playerPos, _approachLastCheckPlayerPos);
            if (moved >= 0.5f)
            {
                _approachLastCheckPlayerPos = playerPos;
                _approachLastMoveCheckUtc = now;
                _approachStallCount = 0;
            }
            else if (!_nav.IsPathfinding() &&
                     (now - _approachLastMoveCheckUtc).TotalSeconds >= 2.0)
            {
                _approachStallCount++;
                _approachLastCheckPlayerPos = playerPos;
                _approachLastMoveCheckUtc = now;
                stallTriggered = true;
            }
        }

        if (!stallTriggered && !ShouldIssueGroundMove(minCooldownSec: 1.8, refreshIntervalSec: 3.5))
        {
            return;
        }

        var targetPos = targetObj.Position;
        var directFloor = _nav.PointOnFloor(targetPos, false, 3f);
        var useOffsetPoint = !directFloor.HasValue || _approachStallCount >= 1;

        Vector3 dest;
        if (!useOffsetPoint)
        {
            dest = directFloor!.Value;
        }
        else
        {
            var toPlayerXz = new Vector3(playerPos.X - targetPos.X, 0f, playerPos.Z - targetPos.Z);
            Vector3 dirToPlayer;
            if (toPlayerXz.LengthSquared() > 0.001f)
            {
                dirToPlayer = Vector3.Normalize(toPlayerXz);
            }
            else
            {
                var rot = _objectTable.LocalPlayer?.Rotation ?? 0f;
                dirToPlayer = new Vector3(-MathF.Sin(rot), 0f, -MathF.Cos(rot));
            }

            var offsetCandidate = targetPos + (dirToPlayer * 1.6f);
            var offsetFloor = _nav.PointOnFloor(offsetCandidate, false, 5f);
            dest = offsetFloor ?? offsetCandidate;

            var maxAllowedDist = MathF.Max(1.8f, interactRange - 0.25f);
            if (Vector3.Distance(dest, targetPos) > maxAllowedDist)
            {
                dest = new Vector3(offsetCandidate.X, dest.Y, offsetCandidate.Z);
            }
        }

        if (_approachLastMoveCheckUtc == DateTime.MinValue)
        {
            _approachLastCheckPlayerPos = playerPos;
            _approachLastMoveCheckUtc = now;
            if (!string.IsNullOrWhiteSpace(initialLogMessage))
            {
                _stats.AddLog(initialLogMessage);
            }
        }

        var useDirectFallback = currentDist <= 15f && _approachStallCount >= 2;
        if (useDirectFallback)
        {
            _nav.Stop();
            if (_nav.MoveDirect(dest, fly: false))
            {
                _stats.AddLog($"靠近 [{targetObj.Name.TextValue}] 网格寻路连续无位移，已回退短距直走 (距离 {currentDist:F1}m)。");
                _lastMoveIssuedUtc = now;
                return;
            }
        }

        var started = _nav.MoveTo(dest, fly: false);
        if (!started && currentDist <= 15f)
        {
            _nav.MoveDirect(dest, fly: false);
        }

        _lastMoveIssuedUtc = now;
    }

    private bool IsActionDelayActive() => DateTime.UtcNow < _nextActionAllowedAtUtc;

    private void ScheduleActionDelay(double? overrideMs = null)
    {
        double delayMs;
        if (overrideMs.HasValue)
        {
            delayMs = Math.Max(0.0, overrideMs.Value);
        }
        else
        {
            var baseMs = Math.Clamp(_config.ActionDelayMs, 0, 5000);
            var jitterMax = Math.Clamp(_config.ActionDelayRandomJitterMs, 0, 2000);
            var jitterMs = jitterMax > 0 ? Random.Shared.Next(0, jitterMax + 1) : 0;
            delayMs = baseMs + jitterMs;
        }

        if (delayMs > 0.0)
        {
            var targetTime = DateTime.UtcNow.AddMilliseconds(delayMs);
            if (targetTime > _nextActionAllowedAtUtc)
            {
                _nextActionAllowedAtUtc = targetTime;
            }
        }
    }

    private bool CanAttemptAction(double cooldownSeconds)
    {
        if (IsActionDelayActive())
        {
            return false;
        }

        if ((DateTime.UtcNow - _lastActionAttemptUtc).TotalSeconds < cooldownSeconds)
        {
            return false;
        }

        _lastActionAttemptUtc = DateTime.UtcNow;
        return true;
    }
}
