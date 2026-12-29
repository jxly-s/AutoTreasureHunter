using System.Numerics;
using AutoTreasureHunter.Data;
using AutoTreasureHunter.Engine;
using AutoTreasureHunter.IPC;
using AutoTreasureHunter.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter.UI;

public sealed class MainWindow : Window
{
    private sealed record AetheryteOption(uint Id, string DisplayLabel);

    private static readonly string[] TabLabels = ["主控台", "插件配置", "跨服账本"];
    private static readonly string[] NavBackendLabels = ["自动选择（优先 vnavmesh）", "vnavmesh", "Navex"];
    private static readonly string VersionTag = BuildVersionTag();
    private static readonly MapTier[] AllMapTiers = Enum.GetValues<MapTier>();

    private static readonly EmptyMapRestockMode[] AllEmptyMapRestockModes =
    [
        EmptyMapRestockMode.MailThenMarket,
        EmptyMapRestockMode.MarketDirect,
        EmptyMapRestockMode.MailOnly,
        EmptyMapRestockMode.StopWhenEmpty,
    ];

    private static readonly TreasureRestockDestination[] AllRestockDestinations =
    [
        TreasureRestockDestination.PersonalHouse,
        TreasureRestockDestination.FreeCompanyHouse,
        TreasureRestockDestination.LimsaLominsa,
        TreasureRestockDestination.Gridania,
        TreasureRestockDestination.Uldah,
    ];

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly Configuration _config;
    private readonly IDataManager _dataManager;
    private readonly HuntStateMachine _stateMachine;
    private readonly PluginDependencyChecker _dependencyChecker;
    private readonly GearsetService _gearsetService;
    private readonly NotificationService _notificationService;
    private readonly StatsService _stats;
    private readonly CrossWorldMarketService _crossWorldMarket;
    private readonly NavigationRouter? _nav;

    private IReadOnlyList<PluginStatusEntry> _cachedStatuses = [];
    private IReadOnlyList<DependencyCheckRow> _cachedDepRows = [];
    private DateTime _lastDependencyRefreshUtc = DateTime.MinValue;
    private int _lastRenderedLogCount;
    private bool _autoScrollLogs = true;
    private int _activeTab;

    private bool _isCollapsed;
    private float _expandedWindowHeight = 720f;
    private float _lastWindowWidth = 640f;
    private float _collapsedWindowHeight = 116f;
    private bool _pendingCollapseResize;

    private IReadOnlyList<GearsetInfo> _cachedGearsets = [];
    private bool _gearsetsInitialized;
    private IReadOnlyList<AetheryteOption>? _aetheryteOptions;

    private string _telegramTestStatus = string.Empty;
    private bool _telegramTesting;
    private string _discordTestStatus = string.Empty;
    private bool _discordTesting;

    public MainWindow(
        IDalamudPluginInterface pluginInterface,
        Configuration config,
        IDataManager dataManager,
        HuntStateMachine stateMachine,
        PluginDependencyChecker dependencyChecker,
        GearsetService gearsetService,
        NotificationService notificationService,
        StatsService stats,
        CrossWorldMarketService? crossWorldMarket = null,
        NavigationRouter? nav = null)
        : base("AutoTreasureHunter###ATH_MainWindow")
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(stateMachine);
        ArgumentNullException.ThrowIfNull(dependencyChecker);
        ArgumentNullException.ThrowIfNull(gearsetService);
        ArgumentNullException.ThrowIfNull(notificationService);
        ArgumentNullException.ThrowIfNull(stats);

        _pluginInterface = pluginInterface;
        _config = config;
        _dataManager = dataManager;
        _stateMachine = stateMachine;
        _dependencyChecker = dependencyChecker;
        _gearsetService = gearsetService;
        _notificationService = notificationService;
        _stats = stats;
        _crossWorldMarket = crossWorldMarket ?? new CrossWorldMarketService(config);
        _nav = nav;

        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        Size = new Vector2(640, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(540, 520),
            MaximumSize = new Vector2(1600, 1400),
        };
    }

    public void SelectConfigTab()
    {
        _activeTab = 1;
        RefreshGearsets();
    }

    public override void OnOpen()
    {
        RefreshGearsets();
    }

    public override void PreDraw()
    {
        AthTheme.Push();
        if (_isCollapsed)
        {
            var targetCollapsedH = MathF.Max(88f, _collapsedWindowHeight);
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(540f, 88f),
                MaximumSize = new Vector2(1600f, targetCollapsedH),
            };
            Flags |= ImGuiWindowFlags.NoResize;
        }
        else
        {
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(540f, 520f),
                MaximumSize = new Vector2(1600f, 1400f),
            };
            Flags &= ~ImGuiWindowFlags.NoResize;
        }
    }

    public override void PostDraw()
    {
        AthTheme.Pop();
    }

    public override void Draw()
    {
        var currentSize = ImGui.GetWindowSize();
        if (currentSize.X >= 540f)
        {
            _lastWindowWidth = currentSize.X;
        }

        if (!_isCollapsed && currentSize.Y >= 520f)
        {
            _expandedWindowHeight = currentSize.Y;
        }

        if (_pendingCollapseResize)
        {
            var targetH = _isCollapsed
                ? MathF.Max(88f, _collapsedWindowHeight)
                : MathF.Max(520f, _expandedWindowHeight);
            ImGui.SetWindowSize(new Vector2(MathF.Max(540f, _lastWindowWidth), targetH), ImGuiCond.Always);
            _pendingCollapseResize = false;
        }
        else if (_isCollapsed)
        {
            var targetH = MathF.Max(88f, _collapsedWindowHeight);
            if (MathF.Abs(currentSize.Y - targetH) > 1.5f)
            {
                ImGui.SetWindowSize(new Vector2(MathF.Max(540f, _lastWindowWidth), targetH), ImGuiCond.Always);
            }
        }

        AthTheme.DrawTopAccentStrip();
        AthTheme.DrawCustomHeader(
            "AutoTreasureHunter",
            VersionTag,
            "单人自动挖宝 · 跨服比价 · 宝物库下底调度器",
            () => IsOpen = false,
            isCollapsed: _isCollapsed,
            onToggleCollapse: ToggleCollapsedMode);

        if (_isCollapsed)
        {
            ImGui.Spacing();
            DrawCollapsedFlowBar();
            var measuredCollapsedH = MathF.Ceiling(ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y + 2f);
            var clampedCollapsedH = Math.Clamp(measuredCollapsedH, 88f, 180f);
            if (MathF.Abs(clampedCollapsedH - _collapsedWindowHeight) > 1f)
            {
                _collapsedWindowHeight = clampedCollapsedH;
                ImGui.SetWindowSize(new Vector2(MathF.Max(540f, _lastWindowWidth), _collapsedWindowHeight), ImGuiCond.Always);
            }

            return;
        }

        ImGui.Spacing();
        _activeTab = AthTheme.DrawSegmentedTabs("##ATH_SegTabs", TabLabels, _activeTab);
        ImGui.Spacing();

        switch (_activeTab)
        {
            case 0:
                DrawDashboardTab();
                break;
            case 1:
                DrawConfigTab();
                break;
            case 2:
                DrawCrossWorldTab();
                break;
        }
    }

    private void ToggleCollapsedMode()
    {
        var currentSize = ImGui.GetWindowSize();
        if (currentSize.X >= 540f)
        {
            _lastWindowWidth = currentSize.X;
        }

        if (!_isCollapsed && currentSize.Y >= 520f)
        {
            _expandedWindowHeight = currentSize.Y;
        }

        _isCollapsed = !_isCollapsed;
        _pendingCollapseResize = true;
    }

    private void DrawCollapsedFlowBar()
    {
        if (AthTheme.BeginCard("##ATH_CollapsedFlowCard", height: 48f))
        {
            var state = _stateMachine.CurrentState;
            var (stateColor, stateBg) = state switch
            {
                HuntState.Idle or HuntState.Stopped => (AthTheme.TextMuted, new Vector4(0.58f, 0.64f, 0.73f, 0.14f)),
                HuntState.Paused => (AthTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.16f)),
                HuntState.DeathRecoveryWaitZone or HuntState.DeathRecoveryReturnHome => (AthTheme.Rose, new Vector4(0.98f, 0.44f, 0.52f, 0.16f)),
                HuntState.GlobalCombatInterrupt or HuntState.FieldCombat or HuntState.DungeonCombat => (AthTheme.Sky, new Vector4(0.38f, 0.78f, 0.98f, 0.16f)),
                _ => (AthTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.16f)),
            };

            const float rowH = 26f;
            AthTheme.DrawPillBadge(state.GetDisplayName(), stateColor, stateBg, withDot: true, alignHeight: rowH);

            var isRunning = _stateMachine.IsRunning;
            var isPaused = _stateMachine.IsPaused;
            var canStart = !isRunning && !isPaused;
            var rightButtonsWidth = canStart ? 62f : 128f;

            var summaryColor = AthTheme.TextMuted;
            string summaryText;
            if (!string.IsNullOrWhiteSpace(_stateMachine.LastPauseReason))
            {
                summaryText = $"! {_stateMachine.LastPauseReason.Trim()}";
                summaryColor = AthTheme.Amber;
            }
            else if (_stateMachine.ActiveTarget is { } target)
            {
                summaryText = $"{target.ZoneName} ({target.WorldPosition.X:F1}, {target.WorldPosition.Z:F1})";
                summaryColor = AthTheme.Sky;
            }
            else
            {
                var logs = _stats.GetLogsSnapshot();
                if (logs.Count > 0)
                {
                    summaryText = StripLogTimestamp(logs[^1]);
                    summaryColor = AthTheme.TextPrimary;
                }
                else
                {
                    summaryText = "就绪，点击右侧启动自动挖宝";
                }
            }

            ImGui.SameLine(0, 8f);
            var textStartPos = ImGui.GetCursorScreenPos();
            var rightAnchorLocalX = MathF.Max(ImGui.GetCursorPosX() + 40f, ImGui.GetWindowContentRegionMax().X - rightButtonsWidth);
            var clipMaxX = ImGui.GetWindowPos().X + rightAnchorLocalX - 8f;
            if (clipMaxX > textStartPos.X + 20f)
            {
                var draw = ImGui.GetWindowDrawList();
                var textY = textStartPos.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f;
                draw.PushClipRect(textStartPos, new Vector2(clipMaxX, textStartPos.Y + rowH), true);
                draw.AddText(new Vector2(textStartPos.X, textY), ImGui.ColorConvertFloat4ToU32(summaryColor), summaryText);
                draw.PopClipRect();
            }

            ImGui.SameLine(rightAnchorLocalX);
            if (canStart)
            {
                if (AthTheme.DrawSemanticButton(
                        "启动##ATH_ColStart",
                        AthTheme.EmeraldBg,
                        AthTheme.EmeraldHover,
                        new Vector4(0.20f, 0.83f, 0.60f, 0.55f),
                        new Vector2(58f, rowH)))
                {
                    _stateMachine.Start();
                }
            }
            else
            {
                var pauseLabel = isPaused ? "继续##ATH_ColPause" : "暂停##ATH_ColPause";
                if (AthTheme.DrawSemanticButton(
                        pauseLabel,
                        isPaused ? AthTheme.AmberBg : AthTheme.BgCardAlt,
                        isPaused ? new Vector4(0.68f, 0.47f, 0.10f, 1.0f) : new Vector4(0.15f, 0.20f, 0.29f, 1.0f),
                        isPaused ? new Vector4(0.98f, 0.75f, 0.14f, 0.55f) : AthTheme.BorderCard,
                        new Vector2(58f, rowH)))
                {
                    if (isPaused)
                    {
                        _stateMachine.Resume();
                    }
                    else
                    {
                        _stateMachine.Pause("用户手动点击暂停");
                    }
                }

                ImGui.SameLine(0, 6f);
                if (AthTheme.DrawSemanticButton(
                        "停止##ATH_ColStop",
                        AthTheme.RoseBg,
                        AthTheme.RoseHover,
                        new Vector4(0.98f, 0.44f, 0.52f, 0.55f),
                        new Vector2(58f, rowH)))
                {
                    _stateMachine.Stop("用户手动点击停止");
                }
            }
        }

        AthTheme.EndCard();
    }

    private static string StripLogTimestamp(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        var trimmed = line.Trim();
        if (trimmed.StartsWith('['))
        {
            var closeIdx = trimmed.IndexOf(']');
            if (closeIdx > 0 && closeIdx + 1 < trimmed.Length)
            {
                return trimmed[(closeIdx + 1)..].TrimStart();
            }
        }

        return trimmed;
    }

    // =========================================================================
    // 主控台 Tab
    // =========================================================================

    private void DrawDashboardTab()
    {
        DrawHeroControlCard();
        ImGui.Spacing();
        DrawKpiCardsRow();
        ImGui.Spacing();
        DrawDependencyStripCard();
        ImGui.Spacing();
        DrawLogsCard();
    }

    private void DrawHeroControlCard()
    {
        var hasPause = !string.IsNullOrWhiteSpace(_stateMachine.LastPauseReason);
        if (AthTheme.BeginAutoCard("##ATH_HeroCard", initialHeight: hasPause ? 148f : 120f))
        {
            var state = _stateMachine.CurrentState;
            var tierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);

            var (stateColor, stateBg) = state switch
            {
                HuntState.Idle or HuntState.Stopped => (AthTheme.TextMuted, new Vector4(0.58f, 0.64f, 0.73f, 0.14f)),
                HuntState.Paused => (AthTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.16f)),
                HuntState.DeathRecoveryWaitZone or HuntState.DeathRecoveryReturnHome => (AthTheme.Rose, new Vector4(0.98f, 0.44f, 0.52f, 0.16f)),
                HuntState.GlobalCombatInterrupt or HuntState.FieldCombat or HuntState.DungeonCombat => (AthTheme.Sky, new Vector4(0.38f, 0.78f, 0.98f, 0.16f)),
                _ => (AthTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.16f)),
            };

            var availMaxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
            var stateLabel = state.GetDisplayName();
            AthTheme.DrawPillBadge(stateLabel, stateColor, stateBg, withDot: true);

            var tierEstW = ImGui.CalcTextSize(tierInfo.DisplayName).X + 20f;
            if (ImGui.GetItemRectMax().X + 8f + tierEstW < availMaxX)
            {
                ImGui.SameLine(0, 8f);
            }

            AthTheme.DrawPillBadge(tierInfo.DisplayName, AthTheme.GoldBright, AthTheme.GoldSoft);

            var (curWorldId, curWorldName, homeWorldId, homeWorldName, _) = _crossWorldMarket.GetPlayerWorldInfo();
            if (!string.IsNullOrEmpty(curWorldName))
            {
                var isHome = homeWorldId == 0 || curWorldId == homeWorldId;
                var worldLabel = isHome ? $"{curWorldName} · 本服" : $"{curWorldName} · 跨服(本:{homeWorldName})";
                var worldEstW = ImGui.CalcTextSize(worldLabel).X + 20f;
                if (ImGui.GetItemRectMax().X + 8f + worldEstW < availMaxX)
                {
                    ImGui.SameLine(0, 8f);
                }

                AthTheme.DrawPillBadge(
                    worldLabel,
                    isHome ? AthTheme.TextMuted : AthTheme.Amber,
                    isHome ? new Vector4(1f, 1f, 1f, 0.05f) : new Vector4(0.98f, 0.75f, 0.14f, 0.14f));
            }

            ImGui.Spacing();
            var target = _stateMachine.ActiveTarget;
            if (target != null)
            {
                var targetText = $"藏宝点：{target.ZoneName}  ({target.WorldPosition.X:F1}, {target.WorldPosition.Y:F1}, {target.WorldPosition.Z:F1})  [{target.Source}]";
                ImGui.PushStyleColor(ImGuiCol.Text, AthTheme.Sky);
                ImGui.TextWrapped(targetText);
                ImGui.PopStyleColor();
            }
            else
            {
                AthTheme.DrawColoredText(AthTheme.TextDim, "藏宝点：暂无已解析坐标");
            }

            if (hasPause)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, AthTheme.Amber);
                ImGui.TextWrapped($"! {_stateMachine.LastPauseReason}");
                ImGui.PopStyleColor();
            }

            ImGui.Spacing();
            var isRunning = _stateMachine.IsRunning;
            var isPaused = _stateMachine.IsPaused;
            var canStart = !isRunning && !isPaused;
            var avail = ImGui.GetContentRegionAvail().X;
            var btnW = MathF.Max(95f, (avail - 16f) / 3f);

            if (AthTheme.DrawSemanticButton(
                    "启动挖宝",
                    AthTheme.EmeraldBg,
                    AthTheme.EmeraldHover,
                    new Vector4(0.20f, 0.83f, 0.60f, 0.55f),
                    new Vector2(btnW, 34f),
                    disabled: !canStart))
            {
                _stateMachine.Start();
            }

            ImGui.SameLine(0, 8f);
            var pauseLabel = isPaused ? "继续运行" : "暂停流程";
            if (AthTheme.DrawSemanticButton(
                    pauseLabel,
                    isPaused ? AthTheme.AmberBg : AthTheme.BgCardAlt,
                    isPaused ? new Vector4(0.68f, 0.47f, 0.10f, 1.0f) : new Vector4(0.15f, 0.20f, 0.29f, 1.0f),
                    isPaused ? new Vector4(0.98f, 0.75f, 0.14f, 0.55f) : AthTheme.BorderCard,
                    new Vector2(btnW, 34f),
                    disabled: !isRunning && !isPaused))
            {
                if (isPaused)
                {
                    _stateMachine.Resume();
                }
                else
                {
                    _stateMachine.Pause("用户手动点击暂停");
                }
            }

            ImGui.SameLine(0, 8f);
            if (AthTheme.DrawSemanticButton(
                    "停止运行",
                    AthTheme.RoseBg,
                    AthTheme.RoseHover,
                    new Vector4(0.98f, 0.44f, 0.52f, 0.55f),
                    new Vector2(btnW, 34f),
                    disabled: !isRunning && !isPaused))
            {
                _stateMachine.Stop("用户手动点击停止");
            }
        }

        AthTheme.EndAutoCard();
    }

    private void DrawKpiCardsRow()
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var spacing = 8f;
        var cardW = MathF.Max(100f, (avail - spacing * 3f) / 4f);

        AthTheme.DrawMetricCard(
            "##kpi_dug",
            "已挖宝图",
            $"{_stats.MapsDug}",
            "张",
            AthTheme.GoldBright,
            cardW);
        ImGui.SameLine(0, spacing);

        AthTheme.DrawMetricCard(
            "##kpi_portal",
            "触发魔纹",
            $"{_stats.PortalsSpawned}",
            $"({(_stats.PortalOpenRatePercent):F0}%)",
            AthTheme.Sky,
            cardW);
        ImGui.SameLine(0, spacing);

        AthTheme.DrawMetricCard(
            "##kpi_clear",
            "下底通关",
            $"{_stats.FullClears}",
            "次",
            AthTheme.Emerald,
            cardW);
        ImGui.SameLine(0, spacing);

        AthTheme.DrawMetricCard(
            "##kpi_time",
            $"翻车 {_stats.Wipes} · 均时",
            FormatTimeSpan(_stats.AverageTimePerMap),
            $"/{FormatTimeSpan(_stats.TotalElapsed)}",
            _stats.Wipes > 0 ? AthTheme.Rose : AthTheme.TextMuted,
            cardW);
    }

    private void DrawDependencyStripCard()
    {
        if ((DateTime.UtcNow - _lastDependencyRefreshUtc).TotalSeconds >= 1.0 || _cachedDepRows.Count == 0)
        {
            _cachedStatuses = _dependencyChecker.GetAllStatuses();
            _cachedDepRows = _dependencyChecker.EvaluateDependencyRows(_config);
            _lastDependencyRefreshUtc = DateTime.UtcNow;
        }

        var hasMissing = false;
        var hasWarning = false;
        foreach (var r in _cachedDepRows)
        {
            if (r.State == DependencyCheckState.Missing)
            {
                hasMissing = true;
            }
            else if (r.State == DependencyCheckState.Warning)
            {
                hasWarning = true;
            }
        }

        if (AthTheme.BeginAutoCard("##ATH_DepStrip", initialHeight: 184f))
        {
            var frameH = ImGui.GetFrameHeight();
            AthTheme.DrawCardTitle("插件检查", AthTheme.Gold, alignToFrame: true);

            ImGui.SameLine(0, 10f);
            if (ImGui.SmallButton("立即重检"))
            {
                _cachedStatuses = _dependencyChecker.GetAllStatuses();
                _cachedDepRows = _dependencyChecker.EvaluateDependencyRows(_config);
                _lastDependencyRefreshUtc = DateTime.UtcNow;
            }

            ImGui.SameLine(0, 8f);
            var (overallText, overallCol, overallBg) = hasMissing
                ? ("请检查下方标出项", AthTheme.Rose, new Vector4(0.98f, 0.44f, 0.52f, 0.16f))
                : hasWarning
                    ? ("请检查下方标出项", AthTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.16f))
                    : ("全部必选已就绪", AthTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.14f));
            AthTheme.DrawPillBadge(overallText, overallCol, overallBg, withDot: true, alignHeight: frameH);

            var resetBtnW = ImGui.CalcTextSize("重置统计").X + ImGui.GetStyle().FramePadding.X * 2f;
            var rightX = ImGui.GetWindowContentRegionMax().X - resetBtnW;
            if (rightX > ImGui.GetCursorPosX() + 8f)
            {
                ImGui.SameLine(rightX);
            }
            else
            {
                ImGui.SameLine(0, 8f);
            }

            if (ImGui.SmallButton("重置统计"))
            {
                _stats.ResetStats();
            }

            ImGui.Spacing();
            var rowH = MathF.Max(frameH, ImGui.GetTextLineHeight() + 6f);
            var tableInnerH = 28f + (_cachedDepRows.Count * (rowH + 6f)) + 10f;

            ImGui.PushStyleColor(ImGuiCol.ChildBg, AthTheme.BgTerminal);
            ImGui.PushStyleColor(ImGuiCol.Border, AthTheme.BorderSubtle);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f));
            if (ImGui.BeginChild("##ATH_DepTableWrap", new Vector2(0, tableInnerH), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                const ImGuiTableFlags tableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX;
                if (ImGui.BeginTable("##ATH_DepCheckTable", 5, tableFlags))
                {
                    ImGui.TableSetupColumn("功能 / 插件", ImGuiTableColumnFlags.WidthFixed, 148f);
                    ImGui.TableSetupColumn("类型", ImGuiTableColumnFlags.WidthFixed, 44f);
                    ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthFixed, 76f);
                    ImGui.TableSetupColumn("版本", ImGuiTableColumnFlags.WidthFixed, 68f);
                    ImGui.TableSetupColumn("说明", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableHeadersRow();

                    foreach (var row in _cachedDepRows)
                    {
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        AthTheme.DrawColoredText(AthTheme.TextPrimary, row.PluginSummary);

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        AthTheme.DrawColoredText(row.IsRequired ? AthTheme.Gold : AthTheme.TextDim, row.IsRequired ? "必选" : "可选");

                        ImGui.TableNextColumn();
                        var (pillCol, pillBg) = row.State switch
                        {
                            DependencyCheckState.Ready => (AthTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.14f)),
                            DependencyCheckState.Warning => (AthTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.16f)),
                            DependencyCheckState.Missing => (AthTheme.Rose, new Vector4(0.98f, 0.44f, 0.52f, 0.16f)),
                            _ => (AthTheme.TextDim, new Vector4(1f, 1f, 1f, 0.05f)),
                        };
                        AthTheme.DrawPillBadge(row.StateLabel, pillCol, pillBg, withDot: true, alignHeight: frameH);

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        AthTheme.DrawColoredText(AthTheme.TextMuted, row.VersionText);

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        var noteCol = row.State switch
                        {
                            DependencyCheckState.Warning => AthTheme.Amber,
                            DependencyCheckState.Missing => AthTheme.Rose,
                            DependencyCheckState.Ready => AthTheme.TextMuted,
                            _ => AthTheme.TextDim,
                        };
                        AthTheme.DrawColoredText(noteCol, row.Note);
                    }

                    ImGui.EndTable();
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(2);
        }

        AthTheme.EndAutoCard();
    }

    private void DrawLogsCard()
    {
        var logs = _stats.GetLogsSnapshot();
        var cardHeight = MathF.Max(160f, ImGui.GetContentRegionAvail().Y);

        if (AthTheme.BeginCard("##ATH_LogsCard", height: cardHeight))
        {
            AthTheme.DrawCardTitle($"实时日志 ({logs.Count}/{StatsService.MaxLogCapacity})", AthTheme.Sky);
            ImGui.SameLine(MathF.Max(180f, ImGui.GetContentRegionMax().X - 150f));
            ImGui.Checkbox("自动滚底", ref _autoScrollLogs);
            ImGui.SameLine(0, 8f);
            if (ImGui.SmallButton("清空"))
            {
                _stats.ClearLogs();
                _lastRenderedLogCount = 0;
            }

            ImGui.PushStyleColor(ImGuiCol.ChildBg, AthTheme.BgTerminal);
            ImGui.PushStyleColor(ImGuiCol.Border, AthTheme.BorderSubtle);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f));
            var innerH = MathF.Max(90f, ImGui.GetContentRegionAvail().Y);
            if (ImGui.BeginChild("##ATH_LogScrollChild", new Vector2(0, innerH), true))
            {
                foreach (var line in logs)
                {
                    AthTheme.DrawColoredText(ClassifyLogColor(line), line);
                }

                if (_autoScrollLogs && logs.Count != _lastRenderedLogCount)
                {
                    ImGui.SetScrollHereY(1.0f);
                }

                _lastRenderedLogCount = logs.Count;
            }

            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(2);
        }

        AthTheme.EndCard();
    }

    private static Vector4 ClassifyLogColor(string line)
    {
        if (line.Contains("失败") || line.Contains("异常") || line.Contains("超时") || line.Contains("阵亡") || line.Contains("超上限") || line.Contains("超出"))
        {
            return AthTheme.Rose;
        }

        if (line.Contains("成功") || line.Contains("已确认") || line.Contains("完成") || line.Contains("通关"))
        {
            return AthTheme.Emerald;
        }

        if (line.Contains("警告") || line.Contains("暂停") || line.Contains("强欲") || line.Contains("跳过") || line.Contains("跨服"))
        {
            return AthTheme.Amber;
        }

        if (line.Contains("宝物库") || line.Contains("魔纹") || line.Contains("Universalis"))
        {
            return AthTheme.Sky;
        }

        return AthTheme.TextPrimary;
    }

    // =========================================================================
    // 跨服账本 Tab
    // =========================================================================

    private void DrawCrossWorldTab()
    {
        if (AthTheme.BeginCard("##ATH_CW_TabCard", height: ImGui.GetContentRegionAvail().Y))
        {
            var boundTierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);
            var querying = _crossWorldMarket.IsQueryInProgress;
            var queryBtnLabel = querying ? "查价中..." : "立即查价";
            var queryBtnW = ImGui.CalcTextSize(queryBtnLabel).X + 16f;
            var clearBtnW = ImGui.CalcTextSize("清空比价记录").X + 16f;

            AthTheme.DrawCardTitle("跨服比价服务器账本", AthTheme.Gold);
            ImGui.SameLine(MathF.Max(180f, ImGui.GetContentRegionMax().X - (queryBtnW + clearBtnW + 8f)));
            ImGui.BeginDisabled(querying);
            if (ImGui.SmallButton($"{queryBtnLabel}##ATH_CW_QueryNow"))
            {
                _crossWorldMarket.BeginUniversalisQuery(boundTierInfo.ItemId);
            }

            ImGui.EndDisabled();

            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("清空比价记录"))
            {
                _crossWorldMarket.ClearLedger();
            }

            if (!string.IsNullOrWhiteSpace(_crossWorldMarket.LastQuerySummary))
            {
                AthTheme.DrawColoredText(AthTheme.TextMuted, _crossWorldMarket.LastQuerySummary);
            }

            var (curId, _, homeId, homeName, dcName) = _crossWorldMarket.GetPlayerWorldInfo();
            var ledger = _crossWorldMarket.GetLedgerSnapshot();
            var limitText = _config.MaxMarketUnitPrice > 0 ? $"{_config.MaxMarketUnitPrice:N0} 金币" : "不限";
            AthTheme.DrawColoredText(AthTheme.TextDim, $"当前宝图：{boundTierInfo.DisplayName}  ·  单张限价：{limitText}（不含税标价）");
            if (!string.IsNullOrEmpty(homeName))
            {
                AthTheme.DrawColoredText(AthTheme.TextDim, $"当前大区：{dcName}  ·  本服：{homeName}  ·  可跨服服务器：{ledger.Count} 个（支持跨大区）");
            }
            else
            {
                AthTheme.DrawColoredText(AthTheme.TextDim, $"可跨服服务器：{ledger.Count} 个（支持跨大区）");
            }

            ImGui.Spacing();
            if (ledger.Count == 0)
            {
                AthTheme.DrawColoredText(AthTheme.TextDim, "暂未读取到全区跨服服务器列表（登录角色后自动加载）。");
            }
            else if (ImGui.BeginTable("##ATH_CW_Ledger", 6, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY))
            {
                ImGui.TableSetupColumn("大区", ImGuiTableColumnFlags.WidthFixed, 68f);
                ImGui.TableSetupColumn("服务器", ImGuiTableColumnFlags.WidthFixed, 126f);
                ImGui.TableSetupColumn("查价参考", ImGuiTableColumnFlags.WidthFixed, 84f);
                ImGui.TableSetupColumn("实测最低价", ImGuiTableColumnFlags.WidthFixed, 90f);
                ImGui.TableSetupColumn("剩余低价数", ImGuiTableColumnFlags.WidthFixed, 80f);
                ImGui.TableSetupColumn("状态");
                ImGui.TableHeadersRow();

                foreach (var rec in ledger)
                {
                    ImGui.TableNextRow();
                    var excluded = _config.ExcludedCrossWorldIds.Contains(rec.WorldId);
                    var isCurrent = curId != 0 && rec.WorldId == curId;
                    var isHome = homeId != 0 && rec.WorldId == homeId;
                    var isSameDc = !string.IsNullOrEmpty(dcName) && string.Equals(rec.DataCenterName, dcName, StringComparison.Ordinal);

                    ImGui.TableNextColumn();
                    var dcCol = excluded ? AthTheme.TextDim : (isSameDc ? AthTheme.Gold : AthTheme.TextMuted);
                    AthTheme.DrawColoredText(dcCol, string.IsNullOrWhiteSpace(rec.DataCenterName) ? "-" : rec.DataCenterName);

                    ImGui.TableNextColumn();
                    var worldSuffix = isCurrent && isHome ? " (当前/本服)" : isCurrent ? " (当前)" : isHome ? " (本服)" : string.Empty;
                    var worldCol = excluded ? AthTheme.TextDim : (isCurrent ? AthTheme.GoldBright : AthTheme.TextPrimary);
                    AthTheme.DrawColoredText(worldCol, $"{rec.WorldName}{worldSuffix}");

                    ImGui.TableNextColumn();
                    AthTheme.DrawColoredText(AthTheme.TextMuted, rec.UniversalisMinPrice.HasValue ? $"{rec.UniversalisMinPrice.Value:N0}" : "-");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("Universalis 全区参考最低价（不含税标价）");
                    }

                    ImGui.TableNextColumn();
                    var obsColor = rec.ObservedLowestPrice.HasValue
                        ? (_config.MaxMarketUnitPrice > 0 && rec.ObservedLowestPrice.Value > _config.MaxMarketUnitPrice ? AthTheme.Rose : AthTheme.Emerald)
                        : AthTheme.TextDim;
                    AthTheme.DrawColoredText(obsColor, rec.ObservedLowestPrice.HasValue ? $"{rec.ObservedLowestPrice.Value:N0}" : "-");

                    ImGui.TableNextColumn();
                    AthTheme.DrawColoredText(AthTheme.TextMuted, rec.ObservedLowestPrice.HasValue ? $"{rec.ObservedAffordableCount}" : "-");

                    ImGui.TableNextColumn();
                    var (label, col, bg, tip) = excluded
                        ? ("已排除", AthTheme.TextDim, new Vector4(1f, 1f, 1f, 0.04f), "已在配置中手动排除，不参与跨服买图")
                        : rec.Status switch
                        {
                            WorldPriceStatus.Affordable => ("仍有低价", AthTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.14f), "该服实测仍有不高于限价的挂单"),
                            WorldPriceStatus.Overpriced => ("超上限跳过", AthTheme.Rose, new Vector4(0.98f, 0.44f, 0.52f, 0.14f), "该服最低挂单高于设定限价，过期前跳过"),
                            WorldPriceStatus.TravelFailed => ("跨服失败", AthTheme.Rose, new Vector4(0.98f, 0.44f, 0.52f, 0.14f), "跨服排队超时或失败，过期前跳过"),
                            WorldPriceStatus.VisitedFullLoad => ("已买满跳过", AthTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.14f), "已在该服买满 3 张，按策略下次去下一服务器"),
                            _ => ("未查价", AthTheme.TextMuted, new Vector4(1f, 1f, 1f, 0.04f), "本轮尚未到该服市场板实测查价"),
                        };
                    AthTheme.DrawPillBadge(label, col, bg);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(tip);
                    }
                }

                ImGui.EndTable();
            }
        }

        AthTheme.EndCard();
    }

    // =========================================================================
    // 插件配置 Tab — 圆角卡片分区
    // =========================================================================

    private void DrawConfigTab()
    {
        if (!_gearsetsInitialized)
        {
            RefreshGearsets();
        }

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (ImGui.BeginChild("##ATH_ConfigScrollChild", Vector2.Zero, false))
        {
            DrawMapTierCard();
            ImGui.Spacing();
            DrawGearsetCard();
            ImGui.Spacing();
            DrawRestockCard();
            ImGui.Spacing();
            DrawCombatCard();
            ImGui.Spacing();
            DrawDungeonStrategyCard();
            ImGui.Spacing();
            DrawSafetyAndFallbackCard();
            ImGui.Spacing();
            DrawNotificationCard();
            ImGui.Spacing();
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    private void DrawMapTierCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgMap", initialHeight: 78f))
        {
            AthTheme.DrawCardTitle("1. 宝图档位选择");
            var currentInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);
            ImGui.SetNextItemWidth(MathF.Min(420f, ImGui.GetContentRegionAvail().X - 110f));
            if (ImGui.BeginCombo("目标宝图档位", FormatMapTierOptionLabel(currentInfo)))
            {
                foreach (var tier in AllMapTiers)
                {
                    var info = TreasureMapData.GetInfo(tier);
                    if (ImGui.Selectable(FormatMapTierOptionLabel(info), _config.SelectedMapTier == tier))
                    {
                        if (_config.SelectedMapTier != tier)
                        {
                            _config.SelectedMapTier = tier;
                            _crossWorldMarket.ClearLedger();
                            SaveConfig();
                        }
                    }
                }

                ImGui.EndCombo();
            }
        }

        AthTheme.EndAutoCard();
    }

    private void DrawGearsetCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgGearset", initialHeight: _config.AutoSwitchGearset ? 114f : 74f))
        {
            AthTheme.DrawCardTitle("2. 启动自动切换职业套装");
            var autoSwitch = _config.AutoSwitchGearset;
            if (ImGui.Checkbox("启动挖宝时自动切换至指定套装", ref autoSwitch))
            {
                _config.AutoSwitchGearset = autoSwitch;
                SaveConfig();
            }

            if (_config.AutoSwitchGearset)
            {
                var selectedGearset = _cachedGearsets.FirstOrDefault(g => g.Id == _config.TargetGearsetId);
                var previewText = selectedGearset != null
                    ? $"#{selectedGearset.Id + 1} {selectedGearset.Name} (iLv {selectedGearset.ItemLevel})"
                    : $"套装 #{_config.TargetGearsetId + 1} (点击右侧刷新)";

                ImGui.SetNextItemWidth(260f);
                if (ImGui.BeginCombo("目标套装", previewText))
                {
                    foreach (var gs in _cachedGearsets)
                    {
                        var label = $"#{gs.Id + 1} {gs.Name} (iLv {gs.ItemLevel})";
                        if (ImGui.Selectable(label, gs.Id == _config.TargetGearsetId))
                        {
                            _config.TargetGearsetId = gs.Id;
                            SaveConfig();
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.SameLine();
                if (ImGui.Button("刷新"))
                {
                    RefreshGearsets();
                }

                ImGui.SameLine();
                if (ImGui.Button("设为当前"))
                {
                    RefreshGearsets();
                    var currentId = _gearsetService.GetCurrentGearsetId();
                    if (currentId >= 0)
                    {
                        _config.TargetGearsetId = currentId;
                        SaveConfig();
                    }
                }
            }
        }

        AthTheme.EndAutoCard();
    }

    private void DrawRestockCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgRestock", initialHeight: 260f))
        {
            AthTheme.DrawCardTitle("3. 三级自动补货与跨服比价设置");
            var saddlebag = _config.EnableSaddlebagRestock;
            if (ImGui.Checkbox("启用陆行鸟鞍囊自动补货", ref saddlebag))
            {
                _config.EnableSaddlebagRestock = saddlebag;
                SaveConfig();
            }

            ImGui.SetNextItemWidth(340f);
            if (ImGui.BeginCombo("背包与鞍囊无图时策略", _config.EmptyMapRestockMode.GetDisplayName()))
            {
                foreach (var mode in AllEmptyMapRestockModes)
                {
                    if (ImGui.Selectable(mode.GetDisplayName(), _config.EmptyMapRestockMode == mode))
                    {
                        _config.EmptyMapRestockMode = mode;
                        _config.SyncRestockFlagsFromMode();
                        SaveConfig();
                    }
                }

                ImGui.EndCombo();
            }

            var showMailSettings = _config.EmptyMapRestockMode is EmptyMapRestockMode.MailThenMarket or EmptyMapRestockMode.MailOnly;
            var showMarketSettings = _config.EmptyMapRestockMode is EmptyMapRestockMode.MailThenMarket or EmptyMapRestockMode.MarketDirect;

            if (showMailSettings)
            {
                ImGui.SetNextItemWidth(280f);
                if (ImGui.BeginCombo("取宝图目标大水晶", _config.MailRestockDestination.GetDisplayName()))
                {
                    foreach (var dest in AllRestockDestinations)
                    {
                        if (ImGui.Selectable(dest.GetDisplayName(), _config.MailRestockDestination == dest))
                        {
                            _config.MailRestockDestination = dest;
                            if (dest.TryGetAetheryteId(out var syncedAetheryteId))
                            {
                                _config.MailAetheryteId = syncedAetheryteId;
                            }

                            SaveConfig();
                        }
                    }

                    ImGui.EndCombo();
                }
            }

            if (showMarketSettings)
            {
                ImGui.SetNextItemWidth(280f);
                if (ImGui.BeginCombo("市场板购买目的地", _config.MarketRestockDestination.GetDisplayName()))
                {
                    foreach (var dest in AllRestockDestinations)
                    {
                        if (ImGui.Selectable(dest.GetDisplayName(), _config.MarketRestockDestination == dest))
                        {
                            _config.MarketRestockDestination = dest;
                            SaveConfig();
                        }
                    }

                    ImGui.EndCombo();
                }

                var maxUnitPrice = _config.MaxMarketUnitPrice;
                ImGui.SetNextItemWidth(220f);
                if (ImGui.InputInt("单张最高限价 (金币，0=不限)", ref maxUnitPrice, 5000, 20000))
                {
                    _config.MaxMarketUnitPrice = Math.Clamp(maxUnitPrice, 0, 99_999_999);
                    SaveConfig();
                }

                ImGui.Separator();
                var enableCw = _config.EnableCrossWorldMarket;
                if (ImGui.Checkbox("超上限时自动前往海都大水晶跨服比价购买", ref enableCw))
                {
                    _config.EnableCrossWorldMarket = enableCw;
                    SaveConfig();
                }

                if (_config.EnableCrossWorldMarket)
                {
                    ImGui.Indent(14f);
                    var enableUni = _config.EnableUniversalisPreCheck;
                    if (ImGui.Checkbox("启用 Universalis 预查价直飞最便宜服（失败自动顺序轮询）", ref enableUni))
                    {
                        _config.EnableUniversalisPreCheck = enableUni;
                        SaveConfig();
                    }

                    ImGui.SetNextItemWidth(340f);
                    if (ImGui.BeginCombo("买满 3 张且当前服仍有低价时", _config.CrossWorldFullLoadPolicy.GetDisplayName()))
                    {
                        foreach (var p in Enum.GetValues<CrossWorldFullLoadHistoryPolicy>())
                        {
                            if (ImGui.Selectable(p.GetDisplayName(), _config.CrossWorldFullLoadPolicy == p))
                            {
                                _config.CrossWorldFullLoadPolicy = p;
                                SaveConfig();
                            }
                        }

                        ImGui.EndCombo();
                    }

                    ImGui.SetNextItemWidth(340f);
                    if (ImGui.BeginCombo("停止运行时已查价记录处理", _config.CrossWorldStopPolicy.GetDisplayName()))
                    {
                        foreach (var p in Enum.GetValues<CrossWorldStopHistoryPolicy>())
                        {
                            if (ImGui.Selectable(p.GetDisplayName(), _config.CrossWorldStopPolicy == p))
                            {
                                _config.CrossWorldStopPolicy = p;
                                SaveConfig();
                            }
                        }

                        ImGui.EndCombo();
                    }

                    var expireMin = _config.VisitedWorldCacheExpireMinutes;
                    ImGui.SetNextItemWidth(180f);
                    if (ImGui.InputInt("记录过期时间 (分钟，0=永不过期)", ref expireMin, 5, 15))
                    {
                        _config.VisitedWorldCacheExpireMinutes = Math.Clamp(expireMin, 0, 1440);
                        SaveConfig();
                    }

                    ImGui.SetNextItemWidth(340f);
                    if (ImGui.BeginCombo("跨服买完宝图后所在服策略", _config.CrossWorldPostBuyBehavior.GetDisplayName()))
                    {
                        foreach (var b in Enum.GetValues<CrossWorldPostBuyBehavior>())
                        {
                            if (ImGui.Selectable(b.GetDisplayName(), _config.CrossWorldPostBuyBehavior == b))
                            {
                                _config.CrossWorldPostBuyBehavior = b;
                                SaveConfig();
                            }
                        }

                        ImGui.EndCombo();
                    }

                    if (ImGui.TreeNode("选择参与跨服的全区服务器（取消勾选则跳过，支持跨大区）"))
                    {
                        var allWorlds = _crossWorldMarket.GetAllCrossWorlds();
                        if (allWorlds.Count == 0)
                        {
                            AthTheme.DrawColoredText(AthTheme.TextDim, "暂未读取到服务器列表（登录角色后自动加载）。");
                        }
                        else
                        {
                            var dcGroups = new List<(string DcName, List<WorldInfoEntry> Worlds)>();
                            foreach (var w in allWorlds)
                            {
                                var groupName = string.IsNullOrWhiteSpace(w.DataCenterName) ? "未知大区" : w.DataCenterName;
                                var existingIdx = dcGroups.FindIndex(g => string.Equals(g.DcName, groupName, StringComparison.Ordinal));
                                if (existingIdx < 0)
                                {
                                    dcGroups.Add((groupName, [w]));
                                }
                                else
                                {
                                    dcGroups[existingIdx].Worlds.Add(w);
                                }
                            }

                            for (var gi = 0; gi < dcGroups.Count; gi++)
                            {
                                var (grpDcName, grpWorlds) = dcGroups[gi];
                                if (gi > 0)
                                {
                                    ImGui.Spacing();
                                }

                                ImGui.PushID($"cw_dc_{gi}_{grpDcName}");
                                var selectedInDc = grpWorlds.Count(w => !_config.ExcludedCrossWorldIds.Contains(w.WorldId));
                                AthTheme.DrawColoredText(AthTheme.Gold, $"{grpDcName} ({selectedInDc}/{grpWorlds.Count})");
                                ImGui.SameLine(0, 10f);
                                if (ImGui.SmallButton("全选"))
                                {
                                    var changed = false;
                                    foreach (var w in grpWorlds)
                                    {
                                        if (_config.ExcludedCrossWorldIds.Remove(w.WorldId))
                                        {
                                            changed = true;
                                        }
                                    }

                                    if (changed)
                                    {
                                        SaveConfig();
                                    }
                                }

                                ImGui.SameLine(0, 6f);
                                if (ImGui.SmallButton("全不选"))
                                {
                                    var changed = false;
                                    foreach (var w in grpWorlds)
                                    {
                                        if (!_config.ExcludedCrossWorldIds.Contains(w.WorldId))
                                        {
                                            _config.ExcludedCrossWorldIds.Add(w.WorldId);
                                            changed = true;
                                        }
                                    }

                                    if (changed)
                                    {
                                        SaveConfig();
                                    }
                                }

                                if (ImGui.BeginTable($"##cw_grid_{gi}", 4, ImGuiTableFlags.SizingStretchSame))
                                {
                                    for (var wi = 0; wi < grpWorlds.Count; wi++)
                                    {
                                        if (wi % 4 == 0)
                                        {
                                            ImGui.TableNextRow();
                                        }

                                        ImGui.TableNextColumn();
                                        var w = grpWorlds[wi];
                                        var included = !_config.ExcludedCrossWorldIds.Contains(w.WorldId);
                                        if (ImGui.Checkbox($"{w.WorldName}##cw_inc_{w.WorldId}", ref included))
                                        {
                                            if (included)
                                            {
                                                _config.ExcludedCrossWorldIds.Remove(w.WorldId);
                                            }
                                            else if (!_config.ExcludedCrossWorldIds.Contains(w.WorldId))
                                            {
                                                _config.ExcludedCrossWorldIds.Add(w.WorldId);
                                            }

                                            SaveConfig();
                                        }
                                    }

                                    ImGui.EndTable();
                                }

                                ImGui.PopID();
                            }
                        }

                        ImGui.TreePop();
                    }

                    ImGui.Unindent(14f);
                }
            }
        }

        AthTheme.EndAutoCard();
    }

    private void DrawCombatCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgCombat", initialHeight: 178f))
        {
            AthTheme.DrawCardTitle("4. 寻路导航与战斗设置");

            var navBackendIdx = Math.Clamp((int)_config.NavBackend, 0, NavBackendLabels.Length - 1);
            ImGui.SetNextItemWidth(280f);
            if (ImGui.BeginCombo("寻路导航插件", NavBackendLabels[navBackendIdx]))
            {
                for (var i = 0; i < NavBackendLabels.Length; i++)
                {
                    if (ImGui.Selectable(NavBackendLabels[i], navBackendIdx == i))
                    {
                        var nextBackend = (NavBackendKind)i;
                        if (_config.NavBackend != nextBackend)
                        {
                            _nav?.Stop();
                            _config.NavBackend = nextBackend;
                            SaveConfig();
                            _lastDependencyRefreshUtc = DateTime.MinValue;
                        }
                    }
                }

                ImGui.EndCombo();
            }

            ImGui.SetNextItemWidth(280f);
            if (ImGui.BeginCombo("自动循环战斗插件", GetCombatPluginLabel(_config.CombatPlugin)))
            {
                foreach (var type in Enum.GetValues<CombatPluginType>())
                {
                    if (ImGui.Selectable(GetCombatPluginLabel(type), _config.CombatPlugin == type))
                    {
                        _config.CombatPlugin = type;
                        SaveConfig();
                        _lastDependencyRefreshUtc = DateTime.MinValue;
                    }
                }

                ImGui.EndCombo();
            }

            var enableBmAi = _config.EnableBossModAi;
            if (ImGui.Checkbox("独立启用 BossModReborn / BossMod AI 自动走位躲避机制", ref enableBmAi))
            {
                _config.EnableBossModAi = enableBmAi;
                SaveConfig();
                _lastDependencyRefreshUtc = DateTime.MinValue;
            }

            var maxChestDist = _config.FieldCombatMaxChestDistance;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderFloat("野外战斗离箱拉回距离 (m，0=关闭)", ref maxChestDist, 0f, 25f, maxChestDist < 6f ? "关闭" : "%.0f m"))
            {
                _config.FieldCombatMaxChestDistance = maxChestDist < 6f ? 0f : Math.Clamp(MathF.Round(maxChestDist), 6f, 25f);
                SaveConfig();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("野外开箱战斗时若 AI 躲技能导致偏离宝箱超过此距离，会暂时关闭 BossMod AI 并自动跑回宝箱 5m 内（期间保持输出），防止宝箱怪被拉脱无敌。默认 12m。");
            }
        }

        AthTheme.EndAutoCard();
    }

    private void DrawDungeonStrategyCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgDungeon", initialHeight: 78f))
        {
            AthTheme.DrawCardTitle("5. 宝物库副本选门策略");
            ImGui.SetNextItemWidth(280f);
            if (ImGui.BeginCombo("选门型宝物库偏好", GetDoorPreferenceLabel(_config.DoorPreference)))
            {
                foreach (var pref in Enum.GetValues<DoorPreference>())
                {
                    if (ImGui.Selectable(GetDoorPreferenceLabel(pref), _config.DoorPreference == pref))
                    {
                        _config.DoorPreference = pref;
                        SaveConfig();
                    }
                }

                ImGui.EndCombo();
            }
        }

        AthTheme.EndAutoCard();
    }

    private void DrawSafetyAndFallbackCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgSafety", initialHeight: 340f))
        {
            AthTheme.DrawCardTitle("6. 防呆保护与阵亡回城设置");
            var minSlots = _config.MinFreeBagSlots;
            ImGui.SetNextItemWidth(240f);
            if (ImGui.SliderInt("战前最低主背包空格数", ref minSlots, 1, 60))
            {
                _config.MinFreeBagSlots = Math.Clamp(minSlots, 1, 140);
                SaveConfig();
            }

            var selfRepair = _config.EnableSelfRepair;
            if (ImGui.Checkbox("启用低耐久原地暗物质自我修理", ref selfRepair))
            {
                _config.EnableSelfRepair = selfRepair;
                SaveConfig();
            }

            var minDurability = _config.MinDurabilityPercent;
            ImGui.SetNextItemWidth(240f);
            if (ImGui.SliderInt("装备低耐久预警 / 自修阈值 (%)", ref minDurability, 5, 90))
            {
                _config.MinDurabilityPercent = Math.Clamp(minDurability, 1, 99);
                SaveConfig();
            }

            ImGui.SetNextItemWidth(280f);
            if (ImGui.BeginCombo("阵亡/翻车安全回城目的地", GetFallbackDestinationLabel(_config.FallbackDestination)))
            {
                foreach (var dest in Enum.GetValues<FallbackDestination>())
                {
                    if (ImGui.Selectable(GetFallbackDestinationLabel(dest), _config.FallbackDestination == dest))
                    {
                        _config.FallbackDestination = dest;
                        SaveConfig();
                    }
                }

                ImGui.EndCombo();
            }

            if (_config.FallbackDestination == FallbackDestination.Aetheryte)
            {
                if (DrawAetheryteCombo("安全回城目标大水晶", _config.FallbackAetheryteId, out var newFallbackAetheryte))
                {
                    _config.FallbackAetheryteId = newFallbackAetheryte;
                    SaveConfig();
                }
            }
            ImGui.Separator();

            var actionDelayMs = _config.ActionDelayMs;
            ImGui.SetNextItemWidth(240f);
            if (ImGui.SliderInt("步骤动作延迟 (毫秒)", ref actionDelayMs, 0, 5000))
            {
                _config.ActionDelayMs = Math.Clamp(actionDelayMs, 0, 5000);
                SaveConfig();
            }

            var jitterMs = _config.ActionDelayRandomJitterMs;
            ImGui.SetNextItemWidth(240f);
            if (ImGui.SliderInt("随机浮动延迟 (毫秒)", ref jitterMs, 0, 2000))
            {
                _config.ActionDelayRandomJitterMs = Math.Clamp(jitterMs, 0, 2000);
                SaveConfig();
            }

            AthTheme.DrawColoredText(AthTheme.TextDim, "防止各步骤瞬间秒触发，推荐 800ms + 300ms 随机浮动");
        }

        AthTheme.EndAutoCard();
    }

    private void DrawNotificationCard()
    {
        if (AthTheme.BeginAutoCard("##ATH_CfgNotify", initialHeight: 180f))
        {
            AthTheme.DrawCardTitle("7. 系统提示音与远程告警推送");
            var enableBeep = _config.EnableSystemBeep;
            if (ImGui.Checkbox("启用 Windows 系统提示音（无视游戏后台静音）", ref enableBeep))
            {
                _config.EnableSystemBeep = enableBeep;
                SaveConfig();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("测试提示音"))
            {
                _notificationService.TestBeep();
            }

            ImGui.Separator();

            var enableTg = _config.EnableTelegramPush;
            if (ImGui.Checkbox("启用 Telegram Bot 远程推送", ref enableTg))
            {
                _config.EnableTelegramPush = enableTg;
                SaveConfig();
            }

            if (_config.EnableTelegramPush)
            {
                var tgToken = _config.TelegramBotToken;
                ImGui.SetNextItemWidth(320f);
                if (ImGui.InputText("Telegram Bot Token", ref tgToken, 512, ImGuiInputTextFlags.Password))
                {
                    _config.TelegramBotToken = tgToken.Trim();
                    SaveConfig();
                }

                var tgChatId = _config.TelegramChatId;
                ImGui.SetNextItemWidth(220f);
                if (ImGui.InputText("Telegram Chat ID", ref tgChatId, 128))
                {
                    _config.TelegramChatId = tgChatId.Trim();
                    SaveConfig();
                }

                ImGui.SameLine();
                ImGui.BeginDisabled(_telegramTesting);
                if (ImGui.Button("测试 Telegram"))
                {
                    _ = TriggerTelegramTestAsync();
                }

                ImGui.EndDisabled();
                if (!string.IsNullOrEmpty(_telegramTestStatus))
                {
                    AthTheme.DrawColoredText(AthTheme.Sky, _telegramTestStatus);
                }
            }

            ImGui.Separator();

            var enableDiscord = _config.EnableDiscordPush;
            if (ImGui.Checkbox("启用 Discord Webhook 远程推送", ref enableDiscord))
            {
                _config.EnableDiscordPush = enableDiscord;
                SaveConfig();
            }

            if (_config.EnableDiscordPush)
            {
                var webhookUrl = _config.DiscordWebhookUrl;
                ImGui.SetNextItemWidth(340f);
                if (ImGui.InputText("Discord Webhook URL", ref webhookUrl, 1024, ImGuiInputTextFlags.Password))
                {
                    _config.DiscordWebhookUrl = webhookUrl.Trim();
                    SaveConfig();
                }

                ImGui.SameLine();
                ImGui.BeginDisabled(_discordTesting);
                if (ImGui.Button("测试 Discord"))
                {
                    _ = TriggerDiscordTestAsync();
                }

                ImGui.EndDisabled();
                if (!string.IsNullOrEmpty(_discordTestStatus))
                {
                    AthTheme.DrawColoredText(AthTheme.Sky, _discordTestStatus);
                }
            }
        }

        AthTheme.EndAutoCard();
    }

    private bool DrawAetheryteCombo(string label, uint selectedId, out uint updatedId)
    {
        updatedId = selectedId;
        var options = GetOrBuildAetheryteOptions();
        var current = options.FirstOrDefault(o => o.Id == selectedId);
        var preview = current?.DisplayLabel ?? $"以太之光 #{selectedId}";

        var changed = false;
        ImGui.SetNextItemWidth(300f);
        if (ImGui.BeginCombo(label, preview))
        {
            foreach (var opt in options)
            {
                if (ImGui.Selectable(opt.DisplayLabel, opt.Id == selectedId))
                {
                    updatedId = opt.Id;
                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private IReadOnlyList<AetheryteOption> GetOrBuildAetheryteOptions()
    {
        if (_aetheryteOptions != null)
        {
            return _aetheryteOptions;
        }

        var list = new List<AetheryteOption>();
        try
        {
            var sheet = _dataManager.GetExcelSheet<Aetheryte>();
            if (sheet != null)
            {
                foreach (var row in sheet)
                {
                    if (row.RowId == 0 || !row.IsAetheryte || row.Invisible)
                    {
                        continue;
                    }

                    var name = string.Empty;
                    if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
                    {
                        name = row.PlaceName.Value.Name.ToString();
                    }

                    if (string.IsNullOrWhiteSpace(name) &&
                        row.Territory.RowId != 0 &&
                        row.Territory.IsValid &&
                        row.Territory.Value.PlaceName.RowId != 0 &&
                        row.Territory.Value.PlaceName.IsValid)
                    {
                        name = row.Territory.Value.PlaceName.Value.Name.ToString();
                    }

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    list.Add(new AetheryteOption(row.RowId, $"{name} (#{row.RowId})"));
                }
            }
        }
        catch
        {
            // Fallback to built-in major city hubs below if Lumina sheet access fails.
        }

        if (list.Count == 0)
        {
            list.Add(new AetheryteOption(8, "利姆萨·罗敏萨下层甲板 (#8)"));
            list.Add(new AetheryteOption(2, "格里达尼亚新街 (#2)"));
            list.Add(new AetheryteOption(9, "乌尔达哈现世回廊 (#9)"));
            list.Add(new AetheryteOption(70, "伊修加德基础层 (#70)"));
            list.Add(new AetheryteOption(111, "黄金港 (#111)"));
            list.Add(new AetheryteOption(133, "水晶都 (#133)"));
            list.Add(new AetheryteOption(182, "旧萨雷安 (#182)"));
            list.Add(new AetheryteOption(216, "图莱尤拉 (#216)"));
        }

        _aetheryteOptions = list;
        return _aetheryteOptions;
    }

    private void RefreshGearsets()
    {
        _cachedGearsets = _gearsetService.GetValidGearsets();
        _gearsetsInitialized = true;
    }

    private void SaveConfig()
    {
        try
        {
            _config.Save(_pluginInterface);
        }
        catch
        {
            // Ignore transient IO save error.
        }
    }

    private async Task TriggerTelegramTestAsync()
    {
        _telegramTesting = true;
        _telegramTestStatus = "Telegram 测试消息发送中...";
        try
        {
            var ok = await _notificationService.TestTelegramAsync().ConfigureAwait(false);
            _telegramTestStatus = ok ? "Telegram 测试推送成功！" : "Telegram 测试失败，请检查 Token/ChatId 或网络。";
        }
        catch (Exception ex)
        {
            _telegramTestStatus = $"Telegram 测试异常：{ex.Message}";
        }
        finally
        {
            _telegramTesting = false;
        }
    }

    private async Task TriggerDiscordTestAsync()
    {
        _discordTesting = true;
        _discordTestStatus = "Discord 测试消息发送中...";
        try
        {
            var ok = await _notificationService.TestDiscordAsync().ConfigureAwait(false);
            _discordTestStatus = ok ? "Discord Webhook 测试推送成功！" : "Discord 测试失败，请检查 Webhook URL 或网络。";
        }
        catch (Exception ex)
        {
            _discordTestStatus = $"Discord 测试异常：{ex.Message}";
        }
        finally
        {
            _discordTesting = false;
        }
    }

    private static string FormatMapTierOptionLabel(MapTierInfo info)
    {
        var typeDesc = info.PortalDungeonType switch
        {
            PortalDungeonType.None => "无魔纹",
            PortalDungeonType.Door => "选门型",
            PortalDungeonType.Roulette => "转盘型",
            _ => info.PortalDungeonType.ToString(),
        };

        var idDesc = info.ItemId != 0 ? $"ID:{info.ItemId}" : "ID:动态绑定";
        return $"{info.DisplayName} ({typeDesc} | {idDesc})";
    }

    private static string GetCombatPluginLabel(CombatPluginType type) => type switch
    {
        CombatPluginType.RSR => "Rotation Solver Reborn (RSR)",
        CombatPluginType.AEAssist => "AEAssist",
        CombatPluginType.WrathCombo => "Wrath Combo",
        _ => type.ToString(),
    };

    private static string GetDoorPreferenceLabel(DoorPreference pref) => pref switch
    {
        DoorPreference.Left => "固定选择左门",
        DoorPreference.Right => "固定选择右门",
        DoorPreference.Random => "每次随机选择左/右门",
        _ => pref.ToString(),
    };

    private static string GetFallbackDestinationLabel(FallbackDestination dest) => dest switch
    {
        FallbackDestination.PersonalHouse => "个人房屋 (/li home)",
        FallbackDestination.FreeCompanyHouse => "部队房屋 (/li fc)",
        FallbackDestination.Apartment => "公寓 (/li apartment)",
        FallbackDestination.Aetheryte => "指定以太之光大水晶",
        _ => dest.ToString(),
    };

    private static string BuildVersionTag()
    {
        var ver = typeof(Plugin).Assembly.GetName().Version;
        return ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v0.0.0";
    }

    private static string FormatTimeSpan(TimeSpan span) =>
        span.TotalHours >= 1.0
            ? $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes:D2}:{span.Seconds:D2}";
}
