using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using QuickGoto.Data;
using QuickGoto.IPC;
using QuickGoto.Services;

namespace QuickGoto.Engine;

public enum NavState
{
    Idle,
    PreCheck,
    Teleporting,
    WaitingZoneAndNavmesh,
    ResolvingFloor,
    Mounting,
    Navigating,
    Dismounting,
    Interacting,
    ManualPaused,
}

public sealed class NavigationEngine
{
    private enum TeleportSubPhase
    {
        None,
        WaitingMasterTeleport,
        WaitingAethernet,
        WaitingLifestreamCommand,
    }

    private enum LotteryProbePhase
    {
        Idle,
        OpeningContentsInfo,
        SwitchingHousingTab,
        ClickingLotteryRow,
        WaitingDetailPopup,
    }

    private const double TickIntervalMs = 200.0;
    private const int MaxLogEntries = 100;
    private const int MaxInteractAttempts = 3;
    private const float SameZoneTeleportMinDistance = 120f;
    private const float SameZoneTeleportRatio = 0.5f;

    private readonly Configuration _config;
    private readonly IClientState _clientState;
    private readonly IPluginLog _log;
    private readonly ZoneResolver _resolver;
    private readonly NavigationRouter _nav;
    private readonly LifestreamIpc _lifestream;
    private readonly InteractionService _interaction;

    private readonly List<string> _logs = [];
    private readonly Lock _logLock = new();

    private DateTime _lastTickUtc = DateTime.MinValue;
    private DateTime _stateEnteredUtc = DateTime.UtcNow;
    private DateTime _lastActionUtc = DateTime.MinValue;
    private DateTime _lastMoveIssuedUtc = DateTime.MinValue;
    private DateTime _lastProgressCheckUtc = DateTime.MinValue;
    private Vector3 _lastProgressPos;
    private Vector3 _lastIssuedTargetPos;
    private Vector3 _lastIssuedDesiredPos;

    private WaypointEntry? _activeEntry;
    private Vector3 _targetWorldPos;
    private bool _floorResolved;
    private bool _teleportIssued;
    private bool _teleportAttemptedThisRun;
    private bool _usedDirectMoveFallback;
    private bool _navMoveLogged;
    private int _mountAttempts;
    private int _stuckCount;
    private int _interactAttempts;
    private bool _interactSentPendingConfirm;
    private uint _originTerritoryId;
    private TeleportRoute? _activeRoute;
    private TeleportSubPhase _routeSubPhase;
    private bool _masterTeleportSameZone;
    private DateTime _subPhaseEnteredUtc;
    private DateTime _zoneSettledSinceUtc;
    private DateTime _navigationStartedUtc = DateTime.MinValue;
    private bool _sawTeleportCast;
    private DateTime _teleportCastStartedUtc = DateTime.MinValue;
    private double _lastTeleportCastDurationSec;
    private DateTime _castCancelledSinceUtc = DateTime.MinValue;
    private NavState _pausedState = NavState.Idle;
    private DateTime _lastManualInputUtc = DateTime.MinValue;
    private bool _forceGroundThisRun;

    private LotteryProbePhase _lotteryProbePhase = LotteryProbePhase.Idle;
    private DateTime _probeStartedUtc = DateTime.MinValue;
    private DateTime _probeStepUtc = DateTime.MinValue;
    private DateTime _probeDetailOpenedUtc = DateTime.MinValue;
    private DateTime _lastProbeTickUtc = DateTime.MinValue;
    private bool _probeOpenedContentsInfo;
    private bool _probeAutoNavigate;
    private int _probeTabAttempts;
    private int _probeClickAttempts;
    private bool _probeRowSaysNone;
    private Action<string, bool>? _probeOnComplete;

    public NavigationEngine(
        Configuration config,
        IClientState clientState,
        IPluginLog log,
        ZoneResolver resolver,
        NavigationRouter nav,
        LifestreamIpc lifestream,
        InteractionService interaction)
    {
        _config = config;
        _clientState = clientState;
        _log = log;
        _resolver = resolver;
        _nav = nav;
        _lifestream = lifestream;
        _interaction = interaction;
    }

    public NavState State { get; private set; } = NavState.Idle;

    public WaypointEntry? ActiveEntry => _activeEntry;

    public bool IsBusy => State != NavState.Idle;

    public bool IsLotteryProbeActive => _lotteryProbePhase != LotteryProbePhase.Idle;

    public string StatusText { get; private set; } = "空闲";

    public float RemainingDistance { get; private set; }

    public IReadOnlyList<string> GetLogsSnapshot()
    {
        lock (_logLock)
        {
            return [.. _logs];
        }
    }

    public void ClearLogs()
    {
        lock (_logLock)
        {
            _logs.Clear();
        }
    }

    public void StartNavigation(WaypointEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        AbortLotteryProbe();
        var wasExternalBusy = !IsBusy && (_nav.IsAnyMovingOrPathfinding() || _lifestream.IsBusy());
        StopInternal(silent: true);

        if (wasExternalBusy)
        {
            AddLog("检测到其他插件正在导航/传送，已中止并接管前往当前目标。");
        }

        _activeEntry = entry.Clone();
        _targetWorldPos = new Vector3(_activeEntry.WorldX, _activeEntry.WorldY, _activeEntry.WorldZ);
        _floorResolved = _activeEntry.HasExactWorldY;
        _teleportIssued = false;
        _teleportAttemptedThisRun = false;
        _usedDirectMoveFallback = false;
        _navMoveLogged = false;
        _mountAttempts = 0;
        _stuckCount = 0;
        _interactAttempts = 0;
        _interactSentPendingConfirm = false;
        _originTerritoryId = _clientState.TerritoryType;
        _activeRoute = null;
        _routeSubPhase = TeleportSubPhase.None;
        _masterTeleportSameZone = false;
        _subPhaseEnteredUtc = DateTime.MinValue;
        _zoneSettledSinceUtc = DateTime.MinValue;
        _lastActionUtc = DateTime.MinValue;
        _lastMoveIssuedUtc = DateTime.MinValue;
        _lastProgressCheckUtc = DateTime.MinValue;
        _lastProgressPos = _interaction.GetPlayerPosition();
        _lastIssuedTargetPos = Vector3.Zero;
        _lastIssuedDesiredPos = Vector3.Zero;
        _navigationStartedUtc = DateTime.UtcNow;
        _sawTeleportCast = false;
        _teleportCastStartedUtc = DateTime.MinValue;
        _lastTeleportCastDurationSec = 0;
        _castCancelledSinceUtc = DateTime.MinValue;
        _pausedState = NavState.Idle;
        _lastManualInputUtc = DateTime.MinValue;
        _forceGroundThisRun = false;

        var zoneLabel = ZoneResolver.FormatZoneWithWard(
            _activeEntry.ZoneName,
            _activeEntry.TerritoryTypeId,
            _activeEntry.HousingWard,
            _activeEntry.HousingSubdivision);
        AddLog($"开始前往：[{_activeEntry.Name}] ({zoneLabel} {_activeEntry.MapX:F1}, {_activeEntry.MapY:F1})");
        TransitionTo(NavState.PreCheck, $"准备前往：{_activeEntry.Name}");
    }

    public void Stop(string reason = "已手动停止")
    {
        if (State == NavState.Idle && _activeEntry == null)
        {
            return;
        }

        StopInternal(silent: false, reason);
    }

    public void Update()
    {
        var now = DateTime.UtcNow;

        if (_lotteryProbePhase != LotteryProbePhase.Idle &&
            (now - _lastProbeTickUtc).TotalMilliseconds >= 150.0)
        {
            _lastProbeTickUtc = now;
            TickLotteryProbe(now);
        }

        if (_interaction.IsBetweenAreas())
        {
            _sawTeleportCast = false;
            _teleportCastStartedUtc = DateTime.MinValue;
            _lastTeleportCastDurationSec = 0;
            _castCancelledSinceUtc = DateTime.MinValue;
        }
        else if (State != NavState.Idle && _activeEntry != null)
        {
            if (State == NavState.ManualPaused)
            {
                if (_interaction.IsManualMovementInputActive())
                {
                    _lastManualInputUtc = now;
                }
                else if (!_interaction.IsCasting() &&
                         !_interaction.IsOccupied() &&
                         (now - _lastManualInputUtc).TotalSeconds >= 1.2)
                {
                    ResumeFromManualPause();
                }

                return;
            }

            if ((now - _navigationStartedUtc).TotalSeconds >= 0.45 && State != NavState.PreCheck)
            {
                var manualMove = _interaction.IsManualMovementInputActive();

                if (State == NavState.Teleporting && _teleportIssued)
                {
                    if (_interaction.IsCasting())
                    {
                        if (!_sawTeleportCast)
                        {
                            _sawTeleportCast = true;
                            _teleportCastStartedUtc = now;
                            _lastTeleportCastDurationSec = 0;
                        }
                        else if (_teleportCastStartedUtc != DateTime.MinValue)
                        {
                            _lastTeleportCastDurationSec = (now - _teleportCastStartedUtc).TotalSeconds;
                        }

                        _castCancelledSinceUtc = DateTime.MinValue;
                    }
                    else if (_sawTeleportCast)
                    {
                        if (_lifestream.IsBusy() ||
                            _interaction.IsOccupied() ||
                            _interaction.HasActiveTeleportRequest() ||
                            IsAtDestinationTerritoryAndWard(_activeEntry))
                        {
                            _castCancelledSinceUtc = DateTime.MinValue;
                        }
                        else
                        {
                            if (_castCancelledSinceUtc == DateTime.MinValue)
                            {
                                _castCancelledSinceUtc = now;
                            }

                            // Distinguish mid-cast cancel (< 2.8s) from normal post-cast blue warp animation (>= 2.8s).
                            var graceSec = _lastTeleportCastDurationSec < 2.8 ? 0.6 : 4.5;
                            if ((now - _castCancelledSinceUtc).TotalSeconds >= graceSec)
                            {
                                TriggerManualInterrupt("检测到传送读条被取消", now);
                                return;
                            }
                        }
                    }
                }

                if (manualMove)
                {
                    TriggerManualInterrupt("检测到手动操控角色", now);
                    return;
                }
            }
        }

        if ((now - _lastTickUtc).TotalMilliseconds < TickIntervalMs)
        {
            return;
        }

        _lastTickUtc = now;

        if (State == NavState.Idle || _activeEntry == null)
        {
            return;
        }

        try
        {
            UpdateRemainingDistance();

            switch (State)
            {
                case NavState.PreCheck:
                    TickPreCheck();
                    break;
                case NavState.Teleporting:
                    TickTeleporting();
                    break;
                case NavState.WaitingZoneAndNavmesh:
                    TickWaitingZoneAndNavmesh();
                    break;
                case NavState.ResolvingFloor:
                    TickResolvingFloor();
                    break;
                case NavState.Mounting:
                    TickMounting();
                    break;
                case NavState.Navigating:
                    TickNavigating();
                    break;
                case NavState.Dismounting:
                    TickDismounting();
                    break;
                case NavState.Interacting:
                    TickInteracting();
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"NavigationEngine tick error in state {State}.");
            StopInternal(silent: false, $"导航异常：{ex.Message}");
        }
    }

    private void StopInternal(bool silent, string reason = "已停止")
    {
        _nav.Stop();
        if (_lifestream.IsBusy())
        {
            _lifestream.Abort();
        }

        var prevName = _activeEntry?.Name;
        State = NavState.Idle;
        _activeEntry = null;
        _activeRoute = null;
        _routeSubPhase = TeleportSubPhase.None;
        _masterTeleportSameZone = false;
        _subPhaseEnteredUtc = DateTime.MinValue;
        _zoneSettledSinceUtc = DateTime.MinValue;
        _navigationStartedUtc = DateTime.MinValue;
        _sawTeleportCast = false;
        _teleportCastStartedUtc = DateTime.MinValue;
        _lastTeleportCastDurationSec = 0;
        _castCancelledSinceUtc = DateTime.MinValue;
        _pausedState = NavState.Idle;
        _lastManualInputUtc = DateTime.MinValue;
        _forceGroundThisRun = false;
        RemainingDistance = 0f;
        StatusText = "空闲";

        if (!silent)
        {
            AddLog(string.IsNullOrEmpty(prevName) ? reason : $"[{prevName}] {reason}");
        }
    }

    private void TransitionTo(NavState next, string statusText)
    {
        State = next;
        _stateEnteredUtc = DateTime.UtcNow;
        StatusText = statusText;
    }

    private void TickPreCheck()
    {
        var entry = _activeEntry!;
        if (!_interaction.IsPlayerAvailable())
        {
            return;
        }

        if (_interaction.IsBetweenAreas() || _interaction.IsOccupied())
        {
            return;
        }

        if (!_nav.IsAvailable())
        {
            StopInternal(silent: false, $"未检测到 {_nav.ActiveBackendName} 寻路插件，无法自动寻路。");
            return;
        }

        if (ZoneResolver.IsResidentialTerritory(entry.TerritoryTypeId) &&
            _config.EnableEstateShortcut &&
            _config.SavedEstates.Count == 0)
        {
            var synced = _resolver.SyncOwnedEstatesFromGame(_config, _lifestream);
            if (synced > 0)
            {
                AddLog($"已自动识别并缓存 {synced} 处自有房屋传送锚点。");
            }
        }

        var currentTerritory = _clientState.TerritoryType;
        var playerPos = _interaction.GetPlayerPosition();
        var needTeleport = false;

        if (!_teleportAttemptedThisRun)
        {
            if (!IsAtDestinationTerritoryAndWard(entry))
            {
                needTeleport = true;
            }
            else if (ZoneResolver.IsResidentialTerritory(entry.TerritoryTypeId))
            {
                var directDist = Vector2.Distance(
                    new Vector2(playerPos.X, playerPos.Z),
                    new Vector2(_targetWorldPos.X, _targetWorldPos.Z));

                if (directDist > SameZoneTeleportMinDistance)
                {
                    var estate = _resolver.FindBestNearbyEstate(
                        _config,
                        entry.TerritoryTypeId,
                        _targetWorldPos,
                        entry.HousingWard,
                        entry.HousingSubdivision,
                        out var estateDist);
                    if (estate != null && estateDist < directDist * SameZoneTeleportRatio)
                    {
                        var estateDistFromPlayer = Vector2.Distance(
                            new Vector2(playerPos.X, playerPos.Z),
                            new Vector2(estate.WorldX, estate.WorldZ));
                        if (estateDistFromPlayer > 45f)
                        {
                            needTeleport = true;
                        }
                    }
                }
            }
            else
            {
                var directDist = Vector2.Distance(
                    new Vector2(playerPos.X, playerPos.Z),
                    new Vector2(_targetWorldPos.X, _targetWorldPos.Z));

                if (directDist > SameZoneTeleportMinDistance)
                {
                    var nearestAe = _resolver.FindNearestAetheryte(entry.TerritoryTypeId, _targetWorldPos);
                    if (nearestAe != null && nearestAe.Distance < directDist * SameZoneTeleportRatio)
                    {
                        var aeDistFromPlayer = Vector2.Distance(
                            new Vector2(playerPos.X, playerPos.Z),
                            new Vector2(nearestAe.Position.X, nearestAe.Position.Z));
                        if (aeDistFromPlayer > 45f)
                        {
                            needTeleport = true;
                        }
                    }
                }
            }
        }

        if (needTeleport)
        {
            _originTerritoryId = currentTerritory;
            _teleportIssued = false;
            _activeRoute = null;
            _routeSubPhase = TeleportSubPhase.None;
            _masterTeleportSameZone = false;
            _subPhaseEnteredUtc = DateTime.MinValue;
            _zoneSettledSinceUtc = DateTime.MinValue;
            _sawTeleportCast = false;
            _teleportCastStartedUtc = DateTime.MinValue;
            _lastTeleportCastDurationSec = 0;
            _castCancelledSinceUtc = DateTime.MinValue;
            var destLabel = ZoneResolver.FormatZoneWithWard(entry.ZoneName, entry.TerritoryTypeId, entry.HousingWard, entry.HousingSubdivision);
            TransitionTo(NavState.Teleporting, $"正在传送前往：{destLabel}");
            return;
        }

        TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
    }

    private void TickTeleporting()
    {
        var entry = _activeEntry!;

        if (_activeRoute == null || (!_teleportIssued && _routeSubPhase == TeleportSubPhase.None))
        {
            if (_interaction.IsInCombat())
            {
                StopInternal(silent: false, "处于战斗中，无法传送。");
                return;
            }

            if (_interaction.IsCasting() || _interaction.IsBetweenAreas() || _interaction.IsOccupied())
            {
                return;
            }

            if (_activeRoute == null)
            {
                TeleportRoute? resolvedRoute;
                if (IsAtDestinationTerritoryAndWard(entry) && !ZoneResolver.IsResidentialTerritory(entry.TerritoryTypeId))
                {
                    var nearestAe = _resolver.FindNearestAetheryte(entry.TerritoryTypeId, _targetWorldPos);
                    resolvedRoute = nearestAe != null
                        ? new TeleportRoute(
                            Kind: TeleportRouteKind.DirectAetheryte,
                            AetheryteId: nearestAe.AetheryteId,
                            AetheryteName: nearestAe.Name,
                            MasterAetheryteId: 0,
                            MasterTerritoryId: 0,
                            MasterName: string.Empty,
                            MasterPosition: Vector3.Zero,
                            ShardAetheryteId: 0,
                            ShardName: string.Empty,
                            LifestreamCommand: string.Empty,
                            Description: $"以太之光：{nearestAe.Name}")
                        : null;
                }
                else
                {
                    if (ZoneResolver.IsResidentialTerritory(entry.TerritoryTypeId) &&
                        _config.EnableEstateShortcut &&
                        _config.SavedEstates.Count == 0)
                    {
                        _ = _resolver.SyncOwnedEstatesFromGame(_config, _lifestream);
                    }

                    resolvedRoute = _resolver.ResolveTeleportRoute(
                        entry.TerritoryTypeId,
                        _targetWorldPos,
                        entry.HousingWard,
                        entry.HousingSubdivision,
                        _config,
                        entry.HousingPlot);
                }

                if (resolvedRoute == null)
                {
                    if (IsAtDestinationTerritoryAndWard(entry))
                    {
                        AddLog($"未找到 [{entry.ZoneName}] 可用以太之光，改为当前地图直接寻路。");
                        _teleportAttemptedThisRun = true;
                        TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
                        return;
                    }

                    StopInternal(silent: false, $"未找到目标地图 [{entry.ZoneName}] 的可用传送路线，无法跨图传送。");
                    return;
                }

                _activeRoute = resolvedRoute;
            }

            var route = _activeRoute;
            switch (route.Kind)
            {
                case TeleportRouteKind.DirectAetheryte:
                {
                    if (!CanAct(1.5))
                    {
                        return;
                    }

                    if (route.Description.StartsWith("自家房屋直传", StringComparison.Ordinal))
                    {
                        StatusText = route.Description;
                        AddLog($"{route.Description} (ID:{route.AetheryteId}, Sub:{route.AetheryteSubIndex})");
                    }
                    else
                    {
                        AddLog($"通过 Lifestream 传送至最近以太之光：[{route.AetheryteName}] (ID:{route.AetheryteId})");
                    }

                    if (_lifestream.TeleportToAetheryte(route.AetheryteId, route.AetheryteSubIndex))
                    {
                        _teleportIssued = true;
                        _teleportAttemptedThisRun = true;
                        _subPhaseEnteredUtc = DateTime.UtcNow;
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        _lastActionUtc = DateTime.UtcNow;
                    }
                    else
                    {
                        StopInternal(silent: false, $"传送至 [{route.AetheryteName}] 失败（请确认已共鸣该水晶）。");
                    }

                    return;
                }

                case TeleportRouteKind.MasterThenAethernet:
                {
                    if (!_lifestream.IsAvailable())
                    {
                        StopInternal(silent: false, $"前往 [{entry.ZoneName}] 需要经由主城都市传送网，请先安装并启用 Lifestream 插件。");
                        return;
                    }

                    if (!CanAct(1.5))
                    {
                        return;
                    }

                    if (_clientState.TerritoryType == route.MasterTerritoryId && IsNearMasterAetheryte(route))
                    {
                        StatusText = $"正在经都市传送网前往：{route.ShardName}";
                        if (!IssueAethernetTeleport(route))
                        {
                            StopInternal(silent: false, $"触发都市传送网 [{route.ShardName}] 失败，请确认已共鸣该都市传送点。");
                            return;
                        }

                        _teleportIssued = true;
                        _teleportAttemptedThisRun = true;
                        _routeSubPhase = TeleportSubPhase.WaitingAethernet;
                        _subPhaseEnteredUtc = DateTime.UtcNow;
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        _lastActionUtc = DateTime.UtcNow;
                        return;
                    }

                    _masterTeleportSameZone = _clientState.TerritoryType == route.MasterTerritoryId;
                    StatusText = $"正在传送至主城水晶：{route.MasterName}";
                    AddLog($"目标地图需经都市传送网中转：先传送至 [{route.MasterName}] (ID:{route.MasterAetheryteId}) -> [{route.ShardName}]");
                    if (_lifestream.TeleportToAetheryte(route.MasterAetheryteId))
                    {
                        _teleportIssued = true;
                        _teleportAttemptedThisRun = true;
                        _routeSubPhase = TeleportSubPhase.WaitingMasterTeleport;
                        _subPhaseEnteredUtc = DateTime.UtcNow;
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        _lastActionUtc = DateTime.UtcNow;
                    }
                    else
                    {
                        StopInternal(silent: false, $"传送至主城 [{route.MasterName}] 失败（请确认已共鸣该主城大水晶）。");
                    }

                    return;
                }

                case TeleportRouteKind.LifestreamCommand:
                {
                    if (!_lifestream.IsAvailable())
                    {
                        StopInternal(silent: false, $"前往 [{entry.ZoneName}] 需要调用 Lifestream 指令 (/li {route.LifestreamCommand})，请先安装并启用 Lifestream 插件。");
                        return;
                    }

                    if (!CanAct(1.5))
                    {
                        return;
                    }

                    StatusText = $"正在执行 Lifestream 传送：/li {route.LifestreamCommand}";
                    AddLog($"通过 Lifestream 指令前往 [{entry.ZoneName}]：/li {route.LifestreamCommand}");
                    if (_lifestream.ExecuteCommand(route.LifestreamCommand))
                    {
                        _teleportIssued = true;
                        _teleportAttemptedThisRun = true;
                        _routeSubPhase = TeleportSubPhase.WaitingLifestreamCommand;
                        _subPhaseEnteredUtc = DateTime.UtcNow;
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        _lastActionUtc = DateTime.UtcNow;
                    }
                    else
                    {
                        StopInternal(silent: false, $"执行 Lifestream 指令 (/li {route.LifestreamCommand}) 失败。");
                    }

                    return;
                }
            }
        }

        var activeRoute = _activeRoute!;
        switch (activeRoute.Kind)
        {
            case TeleportRouteKind.DirectAetheryte:
            {
                var destLabel = ZoneResolver.FormatZoneWithWard(entry.ZoneName, entry.TerritoryTypeId, entry.HousingWard, entry.HousingSubdivision);
                if (_interaction.IsBetweenAreas() || _interaction.IsCasting() || _lifestream.IsBusy())
                {
                    _zoneSettledSinceUtc = DateTime.MinValue;
                    return;
                }

                if (IsAtDestinationTerritoryAndWard(entry))
                {
                    if ((DateTime.UtcNow - _subPhaseEnteredUtc).TotalSeconds < 1.5)
                    {
                        return;
                    }

                    if (_zoneSettledSinceUtc == DateTime.MinValue)
                    {
                        _zoneSettledSinceUtc = DateTime.UtcNow;
                    }

                    if ((DateTime.UtcNow - _zoneSettledSinceUtc).TotalSeconds < 1.0)
                    {
                        return;
                    }

                    AddLog($"已抵达目标地图 [{destLabel}]。");
                    TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
                    return;
                }

                _zoneSettledSinceUtc = DateTime.MinValue;
                if (_clientState.TerritoryType != _originTerritoryId && _clientState.TerritoryType != entry.TerritoryTypeId)
                {
                    StopInternal(silent: false, $"传送后地图未匹配预期（当前 TerritoryId={_clientState.TerritoryType}）。");
                    return;
                }

                if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 20.0)
                {
                    StopInternal(silent: false, "传送超时，请检查水晶共鸣或传送状态。");
                }

                return;
            }

            case TeleportRouteKind.MasterThenAethernet:
            {
                if (_routeSubPhase == TeleportSubPhase.WaitingMasterTeleport)
                {
                    var subElapsed = (DateTime.UtcNow - _subPhaseEnteredUtc).TotalSeconds;
                    if (subElapsed > 25.0)
                    {
                        StopInternal(silent: false, $"传送至主城 [{activeRoute.MasterName}] 超时，请检查水晶共鸣或传送状态。");
                        return;
                    }

                    if (_interaction.IsBetweenAreas() || _interaction.IsCasting() || _lifestream.IsBusy())
                    {
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        return;
                    }

                    var currTerr = _clientState.TerritoryType;
                    if (currTerr == entry.TerritoryTypeId)
                    {
                        if (_zoneSettledSinceUtc == DateTime.MinValue)
                        {
                            _zoneSettledSinceUtc = DateTime.UtcNow;
                        }

                        if ((DateTime.UtcNow - _zoneSettledSinceUtc).TotalSeconds >= 1.2)
                        {
                            AddLog($"已抵达目标地图 [{entry.ZoneName}]。");
                            TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
                        }

                        return;
                    }

                    if (currTerr == activeRoute.MasterTerritoryId)
                    {
                        if (_masterTeleportSameZone)
                        {
                            if (!IsNearMasterAetheryte(activeRoute) && subElapsed < 5.0)
                            {
                                _zoneSettledSinceUtc = DateTime.MinValue;
                                return;
                            }
                        }
                        else if (subElapsed < 1.2)
                        {
                            return;
                        }

                        if (_zoneSettledSinceUtc == DateTime.MinValue)
                        {
                            _zoneSettledSinceUtc = DateTime.UtcNow;
                        }

                        var settleSec = _masterTeleportSameZone ? 1.0 : 1.2;
                        if ((DateTime.UtcNow - _zoneSettledSinceUtc).TotalSeconds < settleSec)
                        {
                            return;
                        }

                        StatusText = $"正在经都市传送网前往：{activeRoute.ShardName}";
                        if (!IssueAethernetTeleport(activeRoute))
                        {
                            StopInternal(silent: false, $"触发都市传送网 [{activeRoute.ShardName}] 失败，请确认前置任务与都市传送网共鸣状态。");
                            return;
                        }

                        _routeSubPhase = TeleportSubPhase.WaitingAethernet;
                        _subPhaseEnteredUtc = DateTime.UtcNow;
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        _lastActionUtc = DateTime.UtcNow;
                        return;
                    }

                    _zoneSettledSinceUtc = DateTime.MinValue;
                    if (currTerr != _originTerritoryId)
                    {
                        StopInternal(silent: false, $"传送至主城后地图未匹配预期（当前 TerritoryId={currTerr}）。");
                    }

                    return;
                }

                if (_routeSubPhase == TeleportSubPhase.WaitingAethernet)
                {
                    var subElapsed = (DateTime.UtcNow - _subPhaseEnteredUtc).TotalSeconds;
                    if (subElapsed > 45.0)
                    {
                        StopInternal(silent: false, $"经由都市传送网前往 [{entry.ZoneName}] 超时，请确认前置任务与都市传送网共鸣状态。");
                        return;
                    }

                    if (_interaction.IsBetweenAreas() || _interaction.IsCasting() || _lifestream.IsBusy())
                    {
                        _zoneSettledSinceUtc = DateTime.MinValue;
                        return;
                    }

                    var currTerr = _clientState.TerritoryType;
                    if (currTerr == entry.TerritoryTypeId)
                    {
                        if (_zoneSettledSinceUtc == DateTime.MinValue)
                        {
                            _zoneSettledSinceUtc = DateTime.UtcNow;
                        }

                        if ((DateTime.UtcNow - _zoneSettledSinceUtc).TotalSeconds < 1.2)
                        {
                            return;
                        }

                        AddLog($"已抵达目标地图 [{entry.ZoneName}]。");
                        TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
                        return;
                    }

                    _zoneSettledSinceUtc = DateTime.MinValue;
                    if (currTerr != _originTerritoryId && currTerr != activeRoute.MasterTerritoryId)
                    {
                        StopInternal(silent: false, $"都市传送后地图未匹配预期（当前 TerritoryId={currTerr}）。");
                        return;
                    }

                    if (subElapsed > 4.0)
                    {
                        StopInternal(silent: false, $"未能经都市传送网抵达 [{entry.ZoneName}]（[{activeRoute.ShardName}]），请确认已完成相关前置任务并共鸣该都市传送点。");
                    }
                }

                return;
            }

            case TeleportRouteKind.LifestreamCommand:
            {
                var destLabel = ZoneResolver.FormatZoneWithWard(entry.ZoneName, entry.TerritoryTypeId, entry.HousingWard, entry.HousingSubdivision);
                var subElapsed = (DateTime.UtcNow - _subPhaseEnteredUtc).TotalSeconds;
                if (subElapsed > 90.0)
                {
                    StopInternal(silent: false, $"执行 Lifestream 指令 (/li {activeRoute.LifestreamCommand}) 前往 [{destLabel}] 超时，请确认前置任务或水晶共鸣状态。");
                    return;
                }

                if (_interaction.IsBetweenAreas() || _interaction.IsCasting() || _lifestream.IsBusy())
                {
                    _zoneSettledSinceUtc = DateTime.MinValue;
                    return;
                }

                if (IsAtDestinationTerritoryAndWard(entry))
                {
                    if (_zoneSettledSinceUtc == DateTime.MinValue)
                    {
                        _zoneSettledSinceUtc = DateTime.UtcNow;
                    }

                    if ((DateTime.UtcNow - _zoneSettledSinceUtc).TotalSeconds < 1.2)
                    {
                        return;
                    }

                    AddLog($"已抵达目标地图 [{destLabel}]。");
                    TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
                    return;
                }

                _zoneSettledSinceUtc = DateTime.MinValue;
                if (subElapsed > 4.0)
                {
                    StopInternal(silent: false, $"执行 Lifestream 指令 (/li {activeRoute.LifestreamCommand}) 未能抵达 [{destLabel}]，请确认前置任务或水晶共鸣状态。");
                }

                return;
            }
        }
    }

    private bool IsAtDestinationTerritoryAndWard(WaypointEntry entry)
    {
        if (_clientState.TerritoryType != entry.TerritoryTypeId)
        {
            return false;
        }

        if (entry.HousingWard > 0 && ZoneResolver.IsResidentialTerritory(entry.TerritoryTypeId))
        {
            if (_interaction.GetCurrentHousingWard() != entry.HousingWard)
            {
                return false;
            }

            if (_interaction.IsInHousingSubdivision() != entry.HousingSubdivision)
            {
                return false;
            }
        }

        return true;
    }

    private void TriggerManualInterrupt(string reason, DateTime now)
    {
        _nav.Stop();
        if (_lifestream.IsBusy())
        {
            _lifestream.Abort();
        }

        if (_config.ManualControlMode == ManualControlBehavior.StopNavigation)
        {
            StopInternal(silent: false, $"{reason}，已立即停止导航。");
        }
        else
        {
            _pausedState = State == NavState.ManualPaused ? _pausedState : State;
            _lastManualInputUtc = now;
            _sawTeleportCast = false;
            _teleportCastStartedUtc = DateTime.MinValue;
            _lastTeleportCastDurationSec = 0;
            _castCancelledSinceUtc = DateTime.MinValue;
            TransitionTo(NavState.ManualPaused, "手动控制中（松手后自动继续）");
            AddLog($"{reason}，已暂停并记住进度，停止操控 1.2 秒后自动继续...");
        }
    }

    private void ResumeFromManualPause()
    {
        var entry = _activeEntry!;
        var targetState = _pausedState;
        _pausedState = NavState.Idle;
        _sawTeleportCast = false;
        _teleportCastStartedUtc = DateTime.MinValue;
        _lastTeleportCastDurationSec = 0;
        _castCancelledSinceUtc = DateTime.MinValue;
        _lastTickUtc = DateTime.MinValue;

        if (targetState == NavState.Teleporting)
        {
            if (IsAtDestinationTerritoryAndWard(entry))
            {
                TransitionTo(NavState.WaitingZoneAndNavmesh, "等待导航网格就绪...");
            }
            else
            {
                _teleportIssued = false;
                _routeSubPhase = TeleportSubPhase.None;
                _activeRoute = null;
                var destLabel = ZoneResolver.FormatZoneWithWard(entry.ZoneName, entry.TerritoryTypeId, entry.HousingWard, entry.HousingSubdivision);
                TransitionTo(NavState.Teleporting, $"正在传送前往：{destLabel}");
            }
        }
        else if (targetState is NavState.Navigating
                 or NavState.Mounting
                 or NavState.Dismounting
                 or NavState.Interacting
                 or NavState.ResolvingFloor
                 or NavState.WaitingZoneAndNavmesh)
        {
            if (!IsAtDestinationTerritoryAndWard(entry))
            {
                _teleportAttemptedThisRun = false;
                _teleportIssued = false;
                _routeSubPhase = TeleportSubPhase.None;
                _activeRoute = null;
                TransitionTo(NavState.PreCheck, $"准备前往：{entry.Name}");
            }
            else if (targetState == NavState.Navigating)
            {
                BeginNavigating();
            }
            else
            {
                var status = targetState switch
                {
                    NavState.WaitingZoneAndNavmesh => "等待导航网格就绪...",
                    NavState.ResolvingFloor => "正在计算目标地面高度...",
                    NavState.Mounting => "正在召唤坐骑...",
                    NavState.Dismounting => "正在下坐骑...",
                    NavState.Interacting => $"正在交互：{entry.Name}",
                    _ => $"继续前往：{entry.Name}",
                };
                TransitionTo(targetState, status);
            }
        }
        else
        {
            TransitionTo(NavState.PreCheck, $"准备前往：{entry.Name}");
        }

        AddLog($"手动操控结束，自动继续：[{entry.Name}] ({StatusText})");
    }

    private bool IsNearMasterAetheryte(TeleportRoute route)
    {
        if (_lifestream.GetActiveAetheryte() != 0)
        {
            return true;
        }

        if (route.MasterPosition == Vector3.Zero)
        {
            return false;
        }

        var playerPos = _interaction.GetPlayerPosition();
        var xzDist = Vector2.Distance(
            new Vector2(playerPos.X, playerPos.Z),
            new Vector2(route.MasterPosition.X, route.MasterPosition.Z));
        return xzDist <= 22f;
    }

    private bool IssueAethernetTeleport(TeleportRoute route)
    {
        if (_lifestream.AethernetTeleportById(route.ShardAetheryteId))
        {
            AddLog($"通过都市传送网前往：[{route.ShardName}] (ID:{route.ShardAetheryteId})");
            return true;
        }

        if (!string.IsNullOrWhiteSpace(route.ShardName))
        {
            if (_lifestream.AethernetTeleport(route.ShardName))
            {
                AddLog($"通过都市传送网名称前往：[{route.ShardName}]");
                return true;
            }

            if (_lifestream.ExecuteCommand(route.ShardName))
            {
                AddLog($"通过 Lifestream 指令回退前往都市传送点：[{route.ShardName}]");
                return true;
            }
        }

        return false;
    }

    private void TickWaitingZoneAndNavmesh()
    {
        if (!_interaction.IsPlayerAvailable() || _interaction.IsBetweenAreas() || _interaction.IsOccupied())
        {
            return;
        }

        var entry = _activeEntry!;
        if (IsWardOnlyResidentialEntry(entry) && IsAtDestinationTerritoryAndWard(entry))
        {
            var divLabel = entry.HousingSubdivision ? "扩建区" : "主区";
            StopInternal(silent: false, $"已抵达 {entry.ZoneName} {entry.HousingWard}区 {divLabel}。");
            return;
        }

        if (!_nav.IsReady())
        {
            var progress = _nav.BuildProgress();
            StatusText = progress > 0f && progress < 1f
                ? $"等待导航网格构建 ({progress * 100f:F0}%)..."
                : "等待导航网格就绪...";

            if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 90.0)
            {
                StopInternal(silent: false, $"等待 {_nav.ActiveBackendName} 网格就绪超时。");
            }

            return;
        }

        if (!_floorResolved)
        {
            TransitionTo(NavState.ResolvingFloor, "正在计算目标地面高度...");
            return;
        }

        CheckMountOrNavigate();
    }

    private static bool IsWardOnlyResidentialEntry(WaypointEntry entry) =>
        ZoneResolver.IsResidentialTerritory(entry.TerritoryTypeId) &&
        entry.HousingWard > 0 &&
        entry.HousingPlot == 0 &&
        !entry.HasExactWorldY &&
        MathF.Abs(entry.WorldX) < 0.001f &&
        MathF.Abs(entry.WorldZ) < 0.001f;

    private void TickResolvingFloor()
    {
        var playerY = _interaction.GetPlayerPosition().Y;

        Vector3? resolved = null;
        float[] probeHeights = [playerY + 20f, 120f, 60f, 20f, 0f, -20f, 200f];
        ReadOnlySpan<float> probeExtents = [2.0f, 5.0f];
        foreach (var extent in probeExtents)
        {
            foreach (var h in probeHeights)
            {
                var probe = new Vector3(_targetWorldPos.X, h, _targetWorldPos.Z);
                var floor = _nav.PointOnFloor(probe, allowUnlandable: false, halfExtentXZ: extent);
                if (floor.HasValue)
                {
                    resolved = floor.Value;
                    break;
                }
            }

            if (resolved.HasValue)
            {
                break;
            }
        }

        if (resolved.HasValue)
        {
            _targetWorldPos = resolved.Value;
            _floorResolved = true;
            AddLog($"已解析目标地面坐标：({resolved.Value.X:F1}, {resolved.Value.Y:F1}, {resolved.Value.Z:F1})");
        }
        else
        {
            _targetWorldPos = new Vector3(_targetWorldPos.X, playerY, _targetWorldPos.Z);
            _floorResolved = false;
            AddLog($"未探测到精确地面高度，使用当前高度 Y={playerY:F1} 前往。");
        }

        CheckMountOrNavigate();
    }

    private void CheckMountOrNavigate()
    {
        var entry = _activeEntry!;
        var dist = GetHorizontalOrFullDistance();
        if (entry.PreferFly &&
            !_interaction.IsMounted() &&
            !_interaction.IsInCombat() &&
            dist > _config.MountDistanceThreshold)
        {
            _mountAttempts = 0;
            TransitionTo(NavState.Mounting, "正在召唤坐骑...");
            return;
        }

        BeginNavigating();
    }

    private void TickMounting()
    {
        if (_interaction.IsMounted())
        {
            BeginNavigating();
            return;
        }

        if (_interaction.IsCasting())
        {
            return;
        }

        var attemptWindowPassed = (DateTime.UtcNow - _lastActionUtc).TotalSeconds >= 2.0;
        if (_interaction.IsInCombat() ||
            (_mountAttempts >= 2 && attemptWindowPassed) ||
            (DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 8.5)
        {
            AddLog("跳过上坐骑，改为步行前往目标。");
            BeginNavigating();
            return;
        }

        if (_mountAttempts < 2 && CanAct(1.5))
        {
            _mountAttempts++;
            _interaction.Mount();
            _lastActionUtc = DateTime.UtcNow;
        }
    }

    private void BeginNavigating()
    {
        _lastMoveIssuedUtc = DateTime.MinValue;
        _lastProgressCheckUtc = DateTime.UtcNow;
        _lastProgressPos = _interaction.GetPlayerPosition();
        _lastIssuedTargetPos = Vector3.Zero;
        _lastIssuedDesiredPos = Vector3.Zero;
        _usedDirectMoveFallback = false;
        _navMoveLogged = false;
        _forceGroundThisRun = false;
        _stuckCount = 0;
        TransitionTo(NavState.Navigating, $"寻路前往：{_activeEntry!.Name}");
    }

    private void TickNavigating()
    {
        var entry = _activeEntry!;
        if (_interaction.IsBetweenAreas() || _interaction.IsOccupied())
        {
            return;
        }

        var playerPos = _interaction.GetPlayerPosition();

        // If looking for an NPC/Object, snap target position once it enters ObjectTable range.
        IGameObject? foundObj = null;
        if (entry.TargetType == WaypointTargetType.NpcOrObject)
        {
            foundObj = _interaction.FindTargetNearDestination(entry, 24f);
            if (foundObj != null)
            {
                _targetWorldPos = foundObj.Position;
                _floorResolved = true;
            }
        }

        var effectiveInteractDist = GetEffectiveInteractDistance(foundObj);
        var arrivalDist = entry.AutoInteract ? MathF.Max(2.8f, effectiveInteractDist - 0.15f) : 1.8f;
        var navTolerance = entry.AutoInteract
            ? MathF.Max(1.0f, MathF.Min(2.4f, arrivalDist - 1.2f))
            : MathF.Max(0.8f, arrivalDist - 0.4f);

        var dist = GetHorizontalOrFullDistance();
        if (dist <= arrivalDist)
        {
            _nav.Stop();
            OnArrived();
            return;
        }

        var verticalDiff = MathF.Abs(playerPos.Y - _targetWorldPos.Y);
        var fly = !_forceGroundThisRun &&
                  entry.PreferFly &&
                  _interaction.IsMounted() &&
                  dist > 15f &&
                  _interaction.CanFlyInCurrentTerritory();

        // Immediate settled arrival or short-range direct-move check once navigation finishes.
        if (_lastMoveIssuedUtc != DateTime.MinValue)
        {
            var sinceLastMoveSec = (DateTime.UtcNow - _lastMoveIssuedUtc).TotalSeconds;
            if (sinceLastMoveSec >= 0.35 && !_nav.IsRunning() && !_nav.IsPathfinding())
            {
                if (entry.AutoInteract && dist <= effectiveInteractDist + 0.6f)
                {
                    _nav.Stop();
                    OnArrived();
                    return;
                }

                if (!entry.AutoInteract && dist <= 2.6f)
                {
                    _nav.Stop();
                    OnArrived();
                    return;
                }

                if (verticalDiff <= 1.5f && dist <= 10f && !_usedDirectMoveFallback && sinceLastMoveSec >= 0.8)
                {
                    _usedDirectMoveFallback = true;
                    var diag = _nav.GetLastDiagnostic();
                    var diagSuffix = string.IsNullOrEmpty(diag) ? string.Empty : $" [{diag}]";
                    AddLog($"寻路已停于目标近处，立即直线靠拢 ({dist:F1}m)...{diagSuffix}");
                    _nav.MoveDirect(_targetWorldPos, fly: false, tolerance: MathF.Max(2.5f, arrivalDist));
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                    return;
                }
            }
        }

        // Stuck detection with height-aware reroute or short-range flat direct-move fallback.
        if ((DateTime.UtcNow - _lastProgressCheckUtc).TotalSeconds >= 2.5)
        {
            var moved = Vector3.Distance(playerPos, _lastProgressPos);
            _lastProgressPos = playerPos;
            _lastProgressCheckUtc = DateTime.UtcNow;

            if (moved < 0.8f && !_nav.IsPathfinding())
            {
                _stuckCount++;
                if (fly && !_forceGroundThisRun)
                {
                    _forceGroundThisRun = true;
                    _nav.Stop();
                    var groundTarget = ResolveWalkableDestination(_targetWorldPos, strictHeight: _floorResolved, tryRadialOffsets: true);
                    AddLog($"飞行寻路无位移，已自动切换地面绕路寻路 ({_stuckCount}/4)...");
                    _nav.MoveTo(groundTarget, fly: false, tolerance: navTolerance);
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                    _lastIssuedTargetPos = groundTarget;
                    _lastIssuedDesiredPos = _targetWorldPos;
                    return;
                }

                if (verticalDiff <= 1.5f && dist <= 10f && !_usedDirectMoveFallback)
                {
                    _usedDirectMoveFallback = true;
                    var diag = _nav.GetLastDiagnostic();
                    var diagSuffix = string.IsNullOrEmpty(diag) ? string.Empty : $" [{diag}]";
                    AddLog($"短距寻路无位移，尝试直线移动至目标 ({dist:F1}m)...{diagSuffix}");
                    _nav.MoveDirect(_targetWorldPos, fly: false, tolerance: MathF.Max(2.5f, arrivalDist));
                    _lastMoveIssuedUtc = DateTime.UtcNow;
                    return;
                }

                if (_stuckCount >= 4)
                {
                    StopInternal(silent: false, $"连续 {_stuckCount} 次卡住未移动，已停止导航。");
                    return;
                }

                if (verticalDiff > 1.5f)
                {
                    var vDiag = _nav.GetLastDiagnostic();
                    var vDiagSuffix = string.IsNullOrEmpty(vDiag) ? string.Empty : $" [{vDiag}]";
                    _nav.Stop();
                    var adjustedTarget = ResolveWalkableDestination(_targetWorldPos, strictHeight: true, tryRadialOffsets: true);
                    var retryTolerance = MathF.Max(navTolerance, 2.2f + (_stuckCount * 0.9f));

                    if (_stuckCount >= 2 &&
                        _nav.UseNavex &&
                        _config.NavBackend == NavBackendKind.Auto &&
                        _nav.Vnavmesh.IsAvailable())
                    {
                        AddLog($"存在高低差 (ΔY={verticalDiff:F1}m)，Navex 多次受阻，自动跨引擎回退 vnavmesh 地面寻路 ({_stuckCount}/4)...{vDiagSuffix}");
                        _lastMoveIssuedUtc = DateTime.MinValue;
                        _nav.Vnavmesh.MoveTo(adjustedTarget, fly: false);
                    }
                    else
                    {
                        AddLog($"存在高低差 (ΔY={verticalDiff:F1}m)，尝试内移目标点并重新由 {_nav.ActiveBackendName} 绕路寻路 (容差 {retryTolerance:F1}m, {_stuckCount}/4)...{vDiagSuffix}");
                        _lastMoveIssuedUtc = DateTime.MinValue;
                        _nav.MoveTo(adjustedTarget, fly: fly, tolerance: retryTolerance);
                    }

                    _lastMoveIssuedUtc = DateTime.UtcNow;
                    _lastIssuedTargetPos = adjustedTarget;
                    _lastIssuedDesiredPos = _targetWorldPos;
                    return;
                }

                var stuckDiag = _nav.GetLastDiagnostic();
                var stuckDiagSuffix = string.IsNullOrEmpty(stuckDiag) ? string.Empty : $" [{stuckDiag}]";
                AddLog($"检测到导航卡住 ({_stuckCount}/4)，重新算路...{stuckDiagSuffix}");
                _nav.Stop();
                _lastMoveIssuedUtc = DateTime.MinValue;
            }
            else if (moved >= 1.5f)
            {
                _stuckCount = 0;
            }
        }

        var targetChanged = _lastMoveIssuedUtc != DateTime.MinValue &&
            Vector3.Distance(_targetWorldPos, _lastIssuedDesiredPos) > 1.5f &&
            Vector3.Distance(_targetWorldPos, _lastIssuedTargetPos) > 1.5f;

        if (ShouldIssueGroundMove(minCooldownSec: 1.5, refreshIntervalSec: 15.0, targetChanged: targetChanged))
        {
            var target = ResolveWalkableDestination(
                _targetWorldPos,
                strictHeight: _floorResolved,
                tryRadialOffsets: _stuckCount > 0);

            var moveStarted = _nav.MoveTo(target, fly: fly, tolerance: navTolerance);
            if (!moveStarted && _floorResolved && _stuckCount == 0)
            {
                var radialTarget = ResolveWalkableDestination(_targetWorldPos, strictHeight: true, tryRadialOffsets: true);
                if (Vector3.DistanceSquared(radialTarget, target) > 0.01f)
                {
                    target = radialTarget;
                    moveStarted = _nav.MoveTo(target, fly: fly, tolerance: navTolerance);
                }
            }

            _lastMoveIssuedUtc = DateTime.UtcNow;
            _lastIssuedTargetPos = target;
            _lastIssuedDesiredPos = _targetWorldPos;

            if (!_navMoveLogged)
            {
                _navMoveLogged = true;
                AddLog($"已调用 {_nav.ActiveBackendName} 寻路前往 ({target.X:F1}, {target.Y:F1}, {target.Z:F1})，距离 {dist:F1}m{(fly ? " [飞行]" : "")} (结果: {(moveStarted ? "已启动" : "失败")})");
            }

            if (!moveStarted && verticalDiff <= 1.5f && dist <= 10f && !_usedDirectMoveFallback)
            {
                _usedDirectMoveFallback = true;
                AddLog($"{_nav.ActiveBackendName} 网格寻路未启动，尝试直线移动至目标 ({dist:F1}m)...");
                _nav.MoveDirect(_targetWorldPos, fly: false, tolerance: MathF.Max(2.5f, arrivalDist));
            }
        }
    }

    private void OnArrived()
    {
        var entry = _activeEntry!;
        if ((_config.AutoDismountOnArrival || entry.AutoInteract) && _interaction.IsMounted())
        {
            TransitionTo(NavState.Dismounting, "正在下坐骑...");
            return;
        }

        if (entry.AutoInteract)
        {
            _interactAttempts = 0;
            _interactSentPendingConfirm = false;
            TransitionTo(NavState.Interacting, $"正在交互：{entry.Name}");
            return;
        }

        StopInternal(silent: false, "已到达目标地点。");
    }

    private void TickDismounting()
    {
        var entry = _activeEntry!;
        if (!_interaction.IsMounted())
        {
            if (entry.AutoInteract)
            {
                _interactAttempts = 0;
                _interactSentPendingConfirm = false;
                TransitionTo(NavState.Interacting, $"正在交互：{entry.Name}");
            }
            else
            {
                StopInternal(silent: false, "已到达目标地点。");
            }

            return;
        }

        if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 6.0)
        {
            AddLog("下坐骑超时，结束当前导航。");
            StopInternal(silent: false, "已到达目标地点（未能自动下坐骑）。");
            return;
        }

        if (CanAct(0.8))
        {
            _interaction.Dismount();
            _lastActionUtc = DateTime.UtcNow;
        }
    }

    private void TickInteracting()
    {
        var entry = _activeEntry!;
        if (_interaction.IsOccupied() || _interaction.IsBetweenAreas())
        {
            StopInternal(silent: false, "已触发目标交互。");
            return;
        }

        var target = _interaction.FindTargetNearDestination(entry, 20f);
        if (target == null)
        {
            if ((DateTime.UtcNow - _stateEnteredUtc).TotalSeconds > 3.5)
            {
                StopInternal(silent: false, $"已到达坐标，但附近未找到目标 NPC/物体 [{(string.IsNullOrEmpty(entry.TargetObjectName) ? entry.Name : entry.TargetObjectName)}]。");
            }

            return;
        }

        var effectiveInteractDist = GetEffectiveInteractDistance(target);
        var dist = Vector3.Distance(_interaction.GetPlayerPosition(), target.Position);
        if (dist > effectiveInteractDist)
        {
            if (ShouldIssueGroundMove(minCooldownSec: 1.2, refreshIntervalSec: 2.5))
            {
                var floor = ResolveWalkableDestination(target.Position, strictHeight: true, tryRadialOffsets: false);
                _nav.MoveTo(floor, fly: false, tolerance: MathF.Max(0.8f, MathF.Min(2.2f, effectiveInteractDist - 1.2f)));
                _lastMoveIssuedUtc = DateTime.UtcNow;
                _lastIssuedTargetPos = floor;
                _lastIssuedDesiredPos = target.Position;
            }

            return;
        }

        _nav.Stop();
        if (_interactAttempts >= MaxInteractAttempts)
        {
            if (_interactSentPendingConfirm && (DateTime.UtcNow - _lastActionUtc).TotalSeconds < 1.0)
            {
                return;
            }

            StopInternal(
                silent: false,
                _interactSentPendingConfirm
                    ? "已到达并与目标完成交互。"
                    : $"已到达 [{target.Name.TextValue}] 旁，尝试交互 {MaxInteractAttempts} 次结束。");
            return;
        }

        var retryCooldown = _interactSentPendingConfirm ? 1.2 : 0.8;
        if (CanAct(retryCooldown))
        {
            _interactAttempts++;
            var ok = _interaction.InteractWithObject(target);
            _lastActionUtc = DateTime.UtcNow;
            if (ok)
            {
                _interactSentPendingConfirm = true;
                AddLog($"已尝试交互目标：[{target.Name.TextValue}] (第 {_interactAttempts}/{MaxInteractAttempts} 次)");
            }
        }
    }

    private Vector3 ResolveWalkableDestination(Vector3 desired, bool strictHeight, bool tryRadialOffsets = false)
    {
        if (!strictHeight)
        {
            return _nav.PointOnFloor(desired, allowUnlandable: false, halfExtentXZ: 2.0f)
                ?? _nav.PointOnFloor(desired, allowUnlandable: false, halfExtentXZ: 5.0f)
                ?? desired;
        }

        var playerPos = _interaction.GetPlayerPosition();
        Vector3? directCandidate = null;

        var nearTight = _nav.NearestPoint(desired, 2.0f, 1.5f);
        if (nearTight.HasValue && MathF.Abs(nearTight.Value.Y - desired.Y) <= 1.8f)
        {
            directCandidate = nearTight.Value;
        }

        if (!directCandidate.HasValue)
        {
            var nearWide = _nav.NearestPoint(desired, 4.0f, 1.8f);
            if (nearWide.HasValue && MathF.Abs(nearWide.Value.Y - desired.Y) <= 1.8f)
            {
                directCandidate = nearWide.Value;
            }
        }

        if (!directCandidate.HasValue)
        {
            var snapped = _nav.PointOnFloor(desired + new Vector3(0f, 0.5f, 0f), allowUnlandable: false, halfExtentXZ: 1.5f);
            if (snapped.HasValue && MathF.Abs(snapped.Value.Y - desired.Y) <= 1.8f)
            {
                directCandidate = snapped.Value;
            }
        }

        var directConnected = directCandidate.HasValue
            ? _nav.IsGroundConnected(playerPos, directCandidate.Value)
            : null;

        if (directCandidate.HasValue && !tryRadialOffsets && directConnected != false)
        {
            return directCandidate.Value;
        }

        var probeLowerGround = tryRadialOffsets || directConnected == false;
        var maxAllowedYDiff = probeLowerGround ? 3.5f : 1.8f;
        ReadOnlySpan<float> radii = [1.5f, 2.8f, 4.5f, 6.0f];
        ReadOnlySpan<float> yOffsets = probeLowerGround ? [0f, -1.5f] : [0f];

        Vector3? bestConnectedInward = null;
        var bestConnectedInwardDistSq = float.MaxValue;
        Vector3? bestConnectedRadial = null;
        var bestConnectedRadialDistSq = float.MaxValue;
        Vector3? bestAnyRadial = null;
        var bestAnyRadialDistSq = float.MaxValue;

        foreach (var r in radii)
        {
            for (var i = 0; i < 12; i++)
            {
                var angle = i * (MathF.PI * 2f / 12f);
                var cos = MathF.Cos(angle) * r;
                var sin = MathF.Sin(angle) * r;

                foreach (var yOff in yOffsets)
                {
                    var probe = new Vector3(
                        desired.X + cos,
                        desired.Y + yOff,
                        desired.Z + sin);

                    var p = _nav.NearestPoint(probe, 1.5f, 1.5f);
                    if (!p.HasValue || MathF.Abs(p.Value.Y - desired.Y) > maxAllowedYDiff)
                    {
                        continue;
                    }

                    var distSq = Vector3.DistanceSquared(p.Value, desired);
                    if (distSq < bestAnyRadialDistSq)
                    {
                        bestAnyRadialDistSq = distSq;
                        bestAnyRadial = p.Value;
                    }

                    var conn = _nav.IsGroundConnected(playerPos, p.Value);
                    if (conn == false)
                    {
                        continue;
                    }

                    if (distSq < bestConnectedRadialDistSq)
                    {
                        bestConnectedRadialDistSq = distSq;
                        bestConnectedRadial = p.Value;
                    }

                    var probeOffsetXZ = Vector2.Distance(
                        new Vector2(probe.X, probe.Z),
                        new Vector2(p.Value.X, p.Value.Z));
                    var movedOffLastIssued = _lastMoveIssuedUtc == DateTime.MinValue ||
                        Vector3.Distance(p.Value, _lastIssuedTargetPos) > 0.5f;

                    if (probeOffsetXZ <= 0.8f && movedOffLastIssued && distSq < bestConnectedInwardDistSq)
                    {
                        bestConnectedInwardDistSq = distSq;
                        bestConnectedInward = p.Value;
                    }
                }
            }
        }

        var connectedDirect = directConnected != false ? directCandidate : null;
        if (tryRadialOffsets || directConnected == false)
        {
            return bestConnectedInward
                ?? bestConnectedRadial
                ?? connectedDirect
                ?? bestAnyRadial
                ?? directCandidate
                ?? desired;
        }

        return bestConnectedRadial
            ?? connectedDirect
            ?? bestAnyRadial
            ?? directCandidate
            ?? desired;
    }

    private bool ShouldIssueGroundMove(double minCooldownSec, double refreshIntervalSec, bool targetChanged = false)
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

        return targetChanged || !_nav.IsRunning() || elapsed >= refreshIntervalSec;
    }

    public unsafe bool TryNativeTeleportToEstate(EstateKind kind, out string message)
    {
        if (!_interaction.IsPlayerAvailable())
        {
            message = "当前角色不可用，无法执行传送。";
            return false;
        }

        if (_interaction.IsInCombat())
        {
            message = "处于战斗中，无法执行房屋传送。";
            return false;
        }

        if (_interaction.IsCasting())
        {
            message = "正在读条中，请稍后再试。";
            return false;
        }

        if (_interaction.IsBetweenAreas())
        {
            message = "正在过图切换区域中，请稍后再试。";
            return false;
        }

        if (_interaction.IsOccupied())
        {
            message = "当前处于交互或过场状态，无法执行传送。";
            return false;
        }

        if (!_resolver.TryGetNativeEstateTeleport(kind, out var aetheryteId, out var subIndex, out var desc))
        {
            message = $"未在游戏传送列表中找到[{ZoneResolver.GetEstateKindLabel(kind)}]（请确认已拥有该房屋且已解锁住宅区传送）。";
            return false;
        }

        StopInternal(silent: true);

        try
        {
            var telepo = Telepo.Instance();
            var ok = telepo != null && telepo->Teleport(aetheryteId, subIndex);
            if (!ok)
            {
                message = $"调用游戏传送前往[{desc}]失败，请确认当前状态允许传送且金币充足。";
                return false;
            }

            AddLog($"已调用游戏自带传送前往：{desc} (ID:{aetheryteId}, Sub:{subIndex})");
            message = $"正在传送：{desc}";
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"TryNativeTeleportToEstate failed for Kind={kind}.");
            message = $"调用游戏传送异常：{ex.Message}";
            return false;
        }
    }

    public bool TryRefreshLotteryFromUi(out string message)
    {
        if (_interaction.TryRefreshLotteryPlotFromUi(_config, _resolver, _lifestream, out var feedback))
        {
            var lot = _config.ActiveLotteryPlot;
            message = !string.IsNullOrEmpty(feedback)
                ? feedback
                : lot != null
                    ? $"已确认抽选房屋：{_resolver.FormatLotteryPlotLabel(lot)}"
                    : "已读取抽选房屋。";
            return true;
        }

        message = "未检测到打开的「土地抽选状况确认」窗口，请先在游戏中打开该窗口。";
        return false;
    }

    public bool StartAutoLotteryProbe(bool autoNavigateOnFound, Action<string, bool>? onComplete = null)
    {
        if (!_interaction.IsPlayerAvailable())
        {
            onComplete?.Invoke("当前角色尚未加载完成。", true);
            return false;
        }

        if (_interaction.IsInCombat() || _interaction.IsBetweenAreas() || _interaction.IsOccupied() || _interaction.IsCasting())
        {
            onComplete?.Invoke("当前处于战斗、过图或读条中，暂时无法自动读取抽选房屋。", true);
            return false;
        }

        // If the detail popup is already open, parse immediately without flashing any window.
        if (_interaction.TryRefreshLotteryPlotFromUi(_config, _resolver, _lifestream, out var immediateMsg) &&
            _config.ActiveLotteryPlot is { IsConfigured: true } immediateLot)
        {
            var label = _resolver.FormatLotteryPlotLabel(immediateLot);
            var msg = !string.IsNullOrEmpty(immediateMsg) ? immediateMsg : $"已自动读取抽选房屋：{label}";
            onComplete?.Invoke(msg, false);
            if (autoNavigateOnFound)
            {
                _ = TryNavigateToLotteryPlot(out _);
            }

            return true;
        }

        if (_lotteryProbePhase != LotteryProbePhase.Idle)
        {
            _probeAutoNavigate |= autoNavigateOnFound;
            if (onComplete != null)
            {
                _probeOnComplete = onComplete;
            }

            return true;
        }

        _probeOpenedContentsInfo = !_interaction.IsContentsInfoVisible();
        if (_probeOpenedContentsInfo && !_interaction.TryOpenContentsInfo())
        {
            onComplete?.Invoke("未能打开游戏内「任务情报」窗口，请手动打开或右键设置。", true);
            return false;
        }

        var now = DateTime.UtcNow;
        _lotteryProbePhase = LotteryProbePhase.OpeningContentsInfo;
        _probeStartedUtc = now;
        _probeStepUtc = now;
        _probeDetailOpenedUtc = DateTime.MinValue;
        _probeAutoNavigate = autoNavigateOnFound;
        _probeTabAttempts = 0;
        _probeClickAttempts = 0;
        _probeRowSaysNone = false;
        _probeOnComplete = onComplete;
        return true;
    }

    private void AbortLotteryProbe()
    {
        if (_lotteryProbePhase == LotteryProbePhase.Idle)
        {
            return;
        }

        var closeParent = _probeOpenedContentsInfo;
        _lotteryProbePhase = LotteryProbePhase.Idle;
        _probeOnComplete = null;
        _probeOpenedContentsInfo = false;
        _interaction.CloseLotteryProbeAddons(closeParent);
    }

    private void FinishLotteryProbe(string message, bool isError, bool autoNavigate)
    {
        var closeParent = _probeOpenedContentsInfo;
        var callback = _probeOnComplete;
        _lotteryProbePhase = LotteryProbePhase.Idle;
        _probeOnComplete = null;
        _probeOpenedContentsInfo = false;
        _interaction.CloseLotteryProbeAddons(closeParent);
        callback?.Invoke(message, isError);
        if (!isError && autoNavigate)
        {
            _ = TryNavigateToLotteryPlot(out _);
        }
    }

    private void TickLotteryProbe(DateTime now)
    {
        if (!_interaction.IsPlayerAvailable() || _interaction.IsInCombat() || _interaction.IsBetweenAreas() || _interaction.IsOccupied())
        {
            AbortLotteryProbe();
            return;
        }

        if ((now - _probeStartedUtc).TotalSeconds > 5.0)
        {
            FinishLotteryProbe("自动读取抽选房屋超时，可右键手动设置或打开「土地抽选状况确认」。", true, false);
            return;
        }

        switch (_lotteryProbePhase)
        {
            case LotteryProbePhase.OpeningContentsInfo:
                if (_interaction.IsContentsInfoVisible())
                {
                    _lotteryProbePhase = LotteryProbePhase.SwitchingHousingTab;
                    _probeStepUtc = now;
                }

                break;

            case LotteryProbePhase.SwitchingHousingTab:
                if ((now - _probeStepUtc).TotalSeconds < 0.15)
                {
                    return;
                }

                if (_interaction.TrySwitchContentsInfoToHousingTab(out var alreadyOnHousing))
                {
                    if (alreadyOnHousing)
                    {
                        _lotteryProbePhase = LotteryProbePhase.ClickingLotteryRow;
                        _probeStepUtc = now;
                    }
                    else
                    {
                        _probeTabAttempts++;
                        _probeStepUtc = now.AddSeconds(0.25);
                    }
                }
                else if (++_probeTabAttempts >= 3)
                {
                    _lotteryProbePhase = LotteryProbePhase.ClickingLotteryRow;
                    _probeStepUtc = now;
                }
                else
                {
                    _probeStepUtc = now.AddSeconds(0.25);
                }

                break;

            case LotteryProbePhase.ClickingLotteryRow:
                if (_interaction.TryInspectLotteryDetailAddon(out var dOpen, out var notEntered, out var dParsed))
                {
                    if (dParsed != null)
                    {
                        _ = _interaction.TryRefreshLotteryPlotFromUi(_config, _resolver, _lifestream, out var msg);
                        var lot = _config.ActiveLotteryPlot;
                        FinishLotteryProbe(!string.IsNullOrEmpty(msg) ? msg : (lot != null ? $"已自动读取抽选房屋：{_resolver.FormatLotteryPlotLabel(lot)}" : "已读取抽选房屋。"), false, _probeAutoNavigate);
                    }
                    else if (notEntered)
                    {
                        FinishLotteryProbe("当前未参加任何房屋土地抽选。", true, false);
                    }

                    return;
                }

                if (dOpen)
                {
                    _probeDetailOpenedUtc = now;
                    _lotteryProbePhase = LotteryProbePhase.WaitingDetailPopup;
                    return;
                }

                if ((now - _probeStepUtc).TotalSeconds < 0.45)
                {
                    return;
                }

                var clicked = _interaction.TryClickLotteryEntryInContentsInfo(_probeClickAttempts, out var rowExists, out var rowSaysNone);
                _probeRowSaysNone |= rowSaysNone;
                _probeClickAttempts++;
                _probeStepUtc = now;
                if (clicked)
                {
                    if (_probeClickAttempts >= 2 && rowExists && _probeRowSaysNone)
                    {
                        FinishLotteryProbe("当前未参加任何房屋土地抽选。", true, false);
                        return;
                    }

                    _probeDetailOpenedUtc = now;
                    _lotteryProbePhase = LotteryProbePhase.WaitingDetailPopup;
                }
                else if (_probeClickAttempts >= 3)
                {
                    FinishLotteryProbe(rowExists && _probeRowSaysNone ? "当前未参加任何房屋土地抽选。" : "未在「任务情报」找到抽选条目，可右键手动设置。", true, false);
                }

                break;

            case LotteryProbePhase.WaitingDetailPopup:
                if (_interaction.TryInspectLotteryDetailAddon(out var openNow, out var confirmedNone, out var parsedNow))
                {
                    if (parsedNow != null)
                    {
                        _ = _interaction.TryRefreshLotteryPlotFromUi(_config, _resolver, _lifestream, out var msg);
                        var lot = _config.ActiveLotteryPlot;
                        FinishLotteryProbe(!string.IsNullOrEmpty(msg) ? msg : (lot != null ? $"已自动读取抽选房屋：{_resolver.FormatLotteryPlotLabel(lot)}" : "已读取抽选房屋。"), false, _probeAutoNavigate);
                    }
                    else if (confirmedNone)
                    {
                        FinishLotteryProbe("当前未参加任何房屋土地抽选。", true, false);
                    }

                    return;
                }

                if (openNow && (now - _probeDetailOpenedUtc).TotalSeconds > 1.5)
                {
                    FinishLotteryProbe("未能从抽选窗口解析土地信息，请右键手动设置。", true, false);
                }
                else if (!openNow && (now - _probeStepUtc).TotalSeconds > 0.6 && _probeClickAttempts < 3)
                {
                    _lotteryProbePhase = LotteryProbePhase.ClickingLotteryRow;
                }

                break;
        }
    }

    public bool TryNavigateToLotteryPlot(out string message)
    {
        _ = _interaction.TryRefreshLotteryPlotFromUi(_config, _resolver, _lifestream, out _);

        var lot = _config.ActiveLotteryPlot;
        if (lot is not { IsConfigured: true })
        {
            message = "尚未设置抽选房屋（打开游戏内「土地抽选状况确认」即可自动读取，或点此手动设置）。";
            return false;
        }

        if (!lot.HasWorldPosition && lot.Plot is >= 1 and <= 60)
        {
            var entrance = _lifestream.GetPlotEntrance(lot.TerritoryTypeId, lot.Plot - 1);
            if (entrance.HasValue)
            {
                var pos = entrance.Value;
                var (mapX, mapY) = _resolver.WorldToMapCoords(lot.TerritoryTypeId, pos.X, pos.Z);
                lot.WorldX = pos.X;
                lot.WorldY = pos.Y;
                lot.WorldZ = pos.Z;
                lot.MapX = mapX;
                lot.MapY = mapY;
                lot.HasWorldPosition = true;
                _config.Save();
            }
        }

        var label = _resolver.FormatLotteryPlotLabel(lot);
        var subdivision = lot.Plot > 0 ? lot.Plot > 30 : lot.Subdivision;
        var entry = new WaypointEntry
        {
            Name = $"抽选房屋 · {label}",
            Group = _config.Groups.FirstOrDefault() ?? Configuration.DefaultGroupName,
            TargetType = lot.Plot > 0 ? WaypointTargetType.NpcOrObject : WaypointTargetType.Coordinate,
            TerritoryTypeId = lot.TerritoryTypeId,
            MapId = _resolver.GetZoneByTerritory(lot.TerritoryTypeId)?.MapId ?? 0,
            ZoneName = _resolver.GetZoneName(lot.TerritoryTypeId),
            HousingWard = lot.Ward,
            HousingPlot = lot.Plot,
            HousingSubdivision = subdivision,
            WorldX = lot.WorldX,
            WorldY = lot.WorldY,
            WorldZ = lot.WorldZ,
            MapX = lot.MapX,
            MapY = lot.MapY,
            HasExactWorldY = lot.HasWorldPosition,
            PreferFly = false,
            TargetObjectName = lot.Plot > 0 ? "门牌" : string.Empty,
            AutoInteract = lot.AutoInteractPlacard && lot.Plot > 0,
        };

        StartNavigation(entry);
        message = $"正在前往抽选房屋：{label}";
        return true;
    }

    private float GetEffectiveInteractDistance(IGameObject? target)
    {
        var hitboxBonus = target != null ? Math.Clamp(target.HitboxRadius, 0f, 2.5f) : 0f;
        return MathF.Max(_config.InteractDistance, 3.8f) + hitboxBonus;
    }

    private float GetHorizontalOrFullDistance()
    {
        var playerPos = _interaction.GetPlayerPosition();
        if (_floorResolved)
        {
            return Vector3.Distance(playerPos, _targetWorldPos);
        }

        return Vector2.Distance(
            new Vector2(playerPos.X, playerPos.Z),
            new Vector2(_targetWorldPos.X, _targetWorldPos.Z));
    }

    private void UpdateRemainingDistance()
    {
        if (_activeEntry == null || !IsAtDestinationTerritoryAndWard(_activeEntry))
        {
            RemainingDistance = 0f;
            return;
        }

        RemainingDistance = GetHorizontalOrFullDistance();
    }

    private bool CanAct(double cooldownSec) =>
        (DateTime.UtcNow - _lastActionUtc).TotalSeconds >= cooldownSec;

    private void AddLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_logLock)
        {
            _logs.Add(line);
            while (_logs.Count > MaxLogEntries)
            {
                _logs.RemoveAt(0);
            }
        }

        _log.Info($"[QuickGoto] {message}");
    }
}
