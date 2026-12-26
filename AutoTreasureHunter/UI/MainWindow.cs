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

    private static readonly Vector4 ColorGreen = new(0.28f, 0.88f, 0.44f, 1.0f);
    private static readonly Vector4 ColorYellow = new(0.96f, 0.78f, 0.24f, 1.0f);
    private static readonly Vector4 ColorRed = new(0.94f, 0.34f, 0.34f, 1.0f);
    private static readonly Vector4 ColorGray = new(0.66f, 0.68f, 0.72f, 1.0f);
    private static readonly Vector4 ColorCyan = new(0.36f, 0.82f, 0.96f, 1.0f);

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

    private IReadOnlyList<PluginStatusEntry> _cachedStatuses = [];
    private DateTime _lastDependencyRefreshUtc = DateTime.MinValue;
    private int _lastRenderedLogCount;
    private bool _autoScrollLogs = true;
    private bool _selectConfigTabNextFrame;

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
        CrossWorldMarketService? crossWorldMarket = null)
        : base("AutoTreasureHunter - 单人自动挖宝与下底控制台###ATH_MainWindow")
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

        Size = new Vector2(600, 690);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(510, 520),
            MaximumSize = new Vector2(1600, 1400),
        };
    }

    public void SelectConfigTab()
    {
        _selectConfigTabNextFrame = true;
        RefreshGearsets();
    }

    public override void OnOpen()
    {
        RefreshGearsets();
    }

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("ATH_MainTabs"))
        {
            return;
        }

        if (ImGui.BeginTabItem("主控台"))
        {
            DrawDashboardTab();
            ImGui.EndTabItem();
        }

        var configTabFlags = _selectConfigTabNextFrame
            ? ImGuiTabItemFlags.SetSelected
            : ImGuiTabItemFlags.None;
        _selectConfigTabNextFrame = false;

        if (ImGui.BeginTabItem("插件配置", configTabFlags))
        {
            DrawConfigTab();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawDashboardTab()
    {
        ImGui.Spacing();
        DrawControlToolbar();
        ImGui.Separator();
        DrawStatusSection();
        ImGui.Spacing();
        DrawDependencySection();
        ImGui.Spacing();
        DrawStatsSection();
        ImGui.Spacing();
        DrawCrossWorldLedgerSection();
        ImGui.Spacing();
        DrawLogsSection();
    }

    private void DrawConfigTab()
    {
        if (!_gearsetsInitialized)
        {
            RefreshGearsets();
        }

        if (ImGui.BeginChild("##ATH_ConfigScrollChild", Vector2.Zero))
        {
            ImGui.Spacing();
            DrawMapTierSection();
            ImGui.Spacing();
            DrawGearsetSection();
            ImGui.Spacing();
            DrawRestockSection();
            ImGui.Spacing();
            DrawCombatSection();
            ImGui.Spacing();
            DrawDungeonStrategySection();
            ImGui.Spacing();
            DrawSafetyAndFallbackSection();
            ImGui.Spacing();
            DrawNotificationSection();
            ImGui.Spacing();
        }

        ImGui.EndChild();
    }

    private void DrawControlToolbar()
    {
        var isRunning = _stateMachine.IsRunning;
        var isPaused = _stateMachine.IsPaused;
        var canStart = !isRunning && !isPaused;

        ImGui.BeginDisabled(!canStart);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.52f, 0.26f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.22f, 0.64f, 0.34f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.13f, 0.44f, 0.22f, 1.0f));
        if (ImGui.Button("启动挖宝", new Vector2(115, 32)))
        {
            _stateMachine.Start();
        }

        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();

        ImGui.SameLine();

        ImGui.BeginDisabled(!isRunning && !isPaused);
        var pauseLabel = isPaused ? "继续运行" : "暂停流程";
        if (ImGui.Button(pauseLabel, new Vector2(115, 32)))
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

        ImGui.EndDisabled();

        ImGui.SameLine();

        ImGui.BeginDisabled(!isRunning && !isPaused);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.58f, 0.18f, 0.18f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.72f, 0.24f, 0.24f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.48f, 0.14f, 0.14f, 1.0f));
        if (ImGui.Button("停止运行", new Vector2(115, 32)))
        {
            _stateMachine.Stop("用户手动点击停止");
        }

        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();

        ImGui.SameLine();

        var availWidth = ImGui.GetContentRegionAvail().X;
        var tabBtnWidth = MathF.Max(110f, availWidth);
        if (ImGui.Button("切至插件配置", new Vector2(tabBtnWidth, 32)))
        {
            SelectConfigTab();
        }
    }

    private void DrawStatusSection()
    {
        var state = _stateMachine.CurrentState;
        var tierInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);

        var badgeColor = state switch
        {
            HuntState.Idle or HuntState.Stopped => ColorGray,
            HuntState.Paused => ColorYellow,
            HuntState.DeathRecoveryWaitZone or HuntState.DeathRecoveryReturnHome => ColorRed,
            HuntState.GlobalCombatInterrupt or HuntState.FieldCombat or HuntState.DungeonCombat => ColorCyan,
            _ => ColorGreen,
        };

        ImGui.TextUnformatted("当前状态：");
        ImGui.SameLine();
        DrawColoredText(badgeColor, $"● [{state.GetDisplayName()}]");

        ImGui.SameLine();
        DrawColoredText(ColorGray, $"  |  档位：{tierInfo.DisplayName}");

        var target = _stateMachine.ActiveTarget;
        if (target != null)
        {
            ImGui.TextUnformatted("当前藏宝点：");
            ImGui.SameLine();
            DrawColoredText(
                ColorCyan,
                $"{target.ZoneName}  (X: {target.WorldPosition.X:F1}, Y: {target.WorldPosition.Y:F1}, Z: {target.WorldPosition.Z:F1})  [{target.Source}]");
        }
        else
        {
            DrawColoredText(ColorGray, "当前藏宝点：暂无已解析坐标");
        }

        if (!string.IsNullOrWhiteSpace(_stateMachine.LastPauseReason))
        {
            DrawColoredText(ColorYellow, $"提示/原因：{_stateMachine.LastPauseReason}");
        }

        var (curWorldId, curWorldName, homeWorldId, homeWorldName, dcName) = _crossWorldMarket.GetPlayerWorldInfo();
        if (!string.IsNullOrEmpty(curWorldName))
        {
            var isHome = homeWorldId == 0 || curWorldId == homeWorldId;
            var worldText = isHome
                ? $"当前服务器：{curWorldName} (本服{(string.IsNullOrEmpty(dcName) ? string.Empty : $" · {dcName}")})"
                : $"当前服务器：{curWorldName} (跨服中，本服：{homeWorldName})";
            DrawColoredText(isHome ? ColorGray : ColorYellow, worldText);
        }
    }

    private void DrawCrossWorldLedgerSection()
    {
        if (!ImGui.CollapsingHeader("跨服比价服务器账本"))
        {
            return;
        }

        if (ImGui.SmallButton("清空比价记录"))
        {
            _crossWorldMarket.ClearLedger();
        }

        if (!string.IsNullOrWhiteSpace(_crossWorldMarket.LastQuerySummary))
        {
            ImGui.SameLine(0, 12);
            DrawColoredText(ColorGray, _crossWorldMarket.LastQuerySummary);
        }

        var ledger = _crossWorldMarket.GetLedgerSnapshot();
        if (ledger.Count == 0)
        {
            DrawColoredText(ColorGray, "暂未读取到同大区服务器列表（登录角色后自动加载）。");
            return;
        }

        if (ImGui.BeginTable("##ATH_CW_Ledger", 5, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("服务器", ImGuiTableColumnFlags.WidthFixed, 95f);
            ImGui.TableSetupColumn("Uni参考价", ImGuiTableColumnFlags.WidthFixed, 80f);
            ImGui.TableSetupColumn("实测最低价", ImGuiTableColumnFlags.WidthFixed, 85f);
            ImGui.TableSetupColumn("剩余低价数", ImGuiTableColumnFlags.WidthFixed, 75f);
            ImGui.TableSetupColumn("状态");
            ImGui.TableHeadersRow();

            foreach (var rec in ledger)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var excluded = _config.ExcludedCrossWorldIds.Contains(rec.WorldId);
                ImGui.TextUnformatted(excluded ? $"{rec.WorldName}(排)" : rec.WorldName);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(rec.UniversalisMinPrice.HasValue ? $"{rec.UniversalisMinPrice.Value:N0}" : "-");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(rec.ObservedLowestPrice.HasValue ? $"{rec.ObservedLowestPrice.Value:N0}" : "-");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(rec.ObservedLowestPrice.HasValue ? $"{rec.ObservedAffordableCount}" : "-");

                ImGui.TableNextColumn();
                var (label, color) = excluded
                    ? ("已手动排除", ColorGray)
                    : rec.Status switch
                    {
                        WorldPriceStatus.Affordable => ("仍有低价", ColorGreen),
                        WorldPriceStatus.Overpriced => ("已超上限(跳过)", ColorRed),
                        WorldPriceStatus.TravelFailed => ("跨服失败(跳过)", ColorRed),
                        WorldPriceStatus.VisitedFullLoad => ("已买满(跳过)", ColorYellow),
                        _ => ("未查价", ColorGray),
                    };
                DrawColoredText(color, label);
            }

            ImGui.EndTable();
        }
    }

    private void DrawDependencySection()
    {
        if ((DateTime.UtcNow - _lastDependencyRefreshUtc).TotalSeconds >= 1.0 || _cachedStatuses.Count == 0)
        {
            _cachedStatuses = _dependencyChecker.GetAllStatuses();
            _lastDependencyRefreshUtc = DateTime.UtcNow;
        }

        if (!ImGui.CollapsingHeader("联动插件依赖状态检测", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        if (ImGui.BeginTable("##ATH_DepTable", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            foreach (var entry in _cachedStatuses)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();

                var isSelectedCombat = (entry.InternalName == "RotationSolver" && _config.CombatPlugin == CombatPluginType.RSR) ||
                                       (entry.InternalName == "AEAssist" && _config.CombatPlugin == CombatPluginType.AEAssist) ||
                                       (entry.InternalName == "WrathCombo" && _config.CombatPlugin == CombatPluginType.WrathCombo);

                var isRequiredNow = entry.Category == DependencyCategory.Required ||
                                    isSelectedCombat ||
                                    (entry.Category == DependencyCategory.BossModAi && _config.EnableBossModAi);

                var lightColor = entry.IsLoaded
                    ? ColorGreen
                    : isRequiredNow
                        ? ColorRed
                        : ColorGray;

                DrawColoredText(lightColor, "●");
                ImGui.SameLine();
                ImGui.TextUnformatted(entry.DisplayName);

                ImGui.TableNextColumn();
                DrawColoredText(lightColor, entry.StatusText);
            }

            ImGui.EndTable();
        }
    }

    private void DrawStatsSection()
    {
        if (!ImGui.CollapsingHeader("本次会话运行统计", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        if (ImGui.BeginTable("##ATH_StatsTable", 3, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"已挖宝图：{_stats.MapsDug} 张");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"触发魔纹：{_stats.PortalsSpawned} 次 ({_stats.PortalOpenRatePercent:F1}%)");

            ImGui.TableNextColumn();
            DrawColoredText(ColorGreen, $"下底通关：{_stats.FullClears} 次");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawColoredText(_stats.Wipes > 0 ? ColorRed : ColorGray, $"阵亡翻车：{_stats.Wipes} 次");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"累计耗时：{FormatTimeSpan(_stats.TotalElapsed)}");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"平均单图：{FormatTimeSpan(_stats.AverageTimePerMap)}");

            ImGui.EndTable();
        }

        if (ImGui.SmallButton("重置统计数据"))
        {
            _stats.ResetStats();
        }
    }

    private void DrawLogsSection()
    {
        var logs = _stats.GetLogsSnapshot();

        ImGui.TextUnformatted($"实时运行日志 ({logs.Count}/{StatsService.MaxLogCapacity})");
        ImGui.SameLine();
        ImGui.Checkbox("自动滚底", ref _autoScrollLogs);
        ImGui.SameLine();
        if (ImGui.SmallButton("清空日志"))
        {
            _stats.ClearLogs();
            _lastRenderedLogCount = 0;
        }

        var availHeight = MathF.Max(130f, ImGui.GetContentRegionAvail().Y);
        if (ImGui.BeginChild("##ATH_LogScrollChild", new Vector2(0, availHeight)))
        {
            foreach (var line in logs)
            {
                ImGui.TextUnformatted(line);
            }

            if (_autoScrollLogs && logs.Count != _lastRenderedLogCount)
            {
                ImGui.SetScrollHereY(1.0f);
            }

            _lastRenderedLogCount = logs.Count;
        }

        ImGui.EndChild();
    }

    // =========================================================================
    // 插件配置 Tab — 7 大配置分区
    // =========================================================================

    private void DrawMapTierSection()
    {
        if (!ImGui.CollapsingHeader("1. 宝图档位选择", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var currentInfo = TreasureMapData.GetInfo(_config.SelectedMapTier);
        var currentLabel = FormatMapTierOptionLabel(currentInfo);

        ImGui.SetNextItemWidth(380f);
        if (ImGui.BeginCombo("目标宝图档位", currentLabel))
        {
            foreach (var tier in AllMapTiers)
            {
                var info = TreasureMapData.GetInfo(tier);
                var label = FormatMapTierOptionLabel(info);
                var selected = _config.SelectedMapTier == tier;

                if (ImGui.Selectable(label, selected))
                {
                    _config.SelectedMapTier = tier;
                    SaveConfig();
                }
            }

            ImGui.EndCombo();
        }
    }

    private void DrawGearsetSection()
    {
        if (!ImGui.CollapsingHeader("2. 启动自动切换职业套装", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var autoSwitch = _config.AutoSwitchGearset;
        if (ImGui.Checkbox("启动挖宝时自动切换至指定套装", ref autoSwitch))
        {
            _config.AutoSwitchGearset = autoSwitch;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.AutoSwitchGearset);

        var selectedGearset = _cachedGearsets.FirstOrDefault(g => g.Id == _config.TargetGearsetId);
        var previewText = selectedGearset != null
            ? $"#{selectedGearset.Id + 1} {selectedGearset.Name} (iLv {selectedGearset.ItemLevel})"
            : $"套装 #{_config.TargetGearsetId + 1} (点击右侧刷新)";

        ImGui.SetNextItemWidth(280f);
        if (ImGui.BeginCombo("目标装备套装", previewText))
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
        if (ImGui.Button("刷新套装"))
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

        ImGui.EndDisabled();
    }

    private void DrawRestockSection()
    {
        if (!ImGui.CollapsingHeader("3. 三级自动补货设置", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var saddlebag = _config.EnableSaddlebagRestock;
        if (ImGui.Checkbox("启用陆行鸟鞍囊自动补货", ref saddlebag))
        {
            _config.EnableSaddlebagRestock = saddlebag;
            SaveConfig();
        }

        ImGui.Spacing();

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
            ImGui.Spacing();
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
            ImGui.Spacing();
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
            ImGui.SetNextItemWidth(240f);
            if (ImGui.InputInt("市场板单张最高限价 (金币)", ref maxUnitPrice, 5000, 20000))
            {
                _config.MaxMarketUnitPrice = Math.Clamp(maxUnitPrice, 0, 99_999_999);
                SaveConfig();
            }

            DrawColoredText(ColorGray, "提示：0=不限价；推荐选利姆萨·罗敏萨大水晶或带市场布告板的住宅区");

            ImGui.Spacing();
            var enableCw = _config.EnableCrossWorldMarket;
            if (ImGui.Checkbox("超上限时自动前往海都大水晶跨服比价购买", ref enableCw))
            {
                _config.EnableCrossWorldMarket = enableCw;
                SaveConfig();
            }

            if (_config.EnableCrossWorldMarket)
            {
                ImGui.Indent(16f);
                var enableUni = _config.EnableUniversalisPreCheck;
                if (ImGui.Checkbox("启用 Universalis 预查价直飞最便宜服务器（失败自动降级顺序轮询）", ref enableUni))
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
                if (ImGui.BeginCombo("停止 / 暂停时已查价记录处理", _config.CrossWorldStopPolicy.GetDisplayName()))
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
                if (ImGui.InputInt("记录自动过期时间 (分钟，0=永不过期)", ref expireMin, 5, 15))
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

                if (ImGui.TreeNode("选择参与跨服的大区服务器（取消勾选则跳过）"))
                {
                    var dcWorlds = _crossWorldMarket.GetSameDataCenterWorlds();
                    foreach (var w in dcWorlds)
                    {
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

                    ImGui.TreePop();
                }

                ImGui.Unindent(16f);
            }
        }
    }

    private void DrawCombatSection()
    {
        if (!ImGui.CollapsingHeader("4. 战斗循环与 AI 走位设置", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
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
                }
            }

            ImGui.EndCombo();
        }

        var enableBmAi = _config.EnableBossModAi;
        if (ImGui.Checkbox("独立启用 BossModReborn / BossMod AI 自动走位躲避机制", ref enableBmAi))
        {
            _config.EnableBossModAi = enableBmAi;
            SaveConfig();
        }
    }

    private void DrawDungeonStrategySection()
    {
        if (!ImGui.CollapsingHeader("5. 宝物库副本选门策略", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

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

    private void DrawSafetyAndFallbackSection()
    {
        if (!ImGui.CollapsingHeader("6. 防呆保护与阵亡回城设置", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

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

        ImGui.BeginDisabled(!_config.EnableSelfRepair);
        var minDurability = _config.MinDurabilityPercent;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderInt("触发自我修理耐久阈值 (%)", ref minDurability, 5, 90))
        {
            _config.MinDurabilityPercent = Math.Clamp(minDurability, 1, 99);
            SaveConfig();
        }

        ImGui.EndDisabled();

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

        ImGui.BeginDisabled(_config.FallbackDestination != FallbackDestination.Aetheryte);
        if (DrawAetheryteCombo("安全回城目标大水晶", _config.FallbackAetheryteId, out var newFallbackAetheryte))
        {
            _config.FallbackAetheryteId = newFallbackAetheryte;
            SaveConfig();
        }

        ImGui.EndDisabled();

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

        DrawColoredText(ColorGray, "防止各步骤瞬间秒触发，推荐 800ms + 300ms 随机浮动");
    }

    private void DrawNotificationSection()
    {
        if (!ImGui.CollapsingHeader("7. 系统提示音与远程告警推送", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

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

        ImGui.BeginDisabled(!_config.EnableTelegramPush);

        var tgToken = _config.TelegramBotToken;
        ImGui.SetNextItemWidth(340f);
        if (ImGui.InputText("Telegram Bot Token", ref tgToken, 512, ImGuiInputTextFlags.Password))
        {
            _config.TelegramBotToken = tgToken.Trim();
            SaveConfig();
        }

        var tgChatId = _config.TelegramChatId;
        ImGui.SetNextItemWidth(240f);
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
            ImGui.TextUnformatted(_telegramTestStatus);
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        var enableDiscord = _config.EnableDiscordPush;
        if (ImGui.Checkbox("启用 Discord Webhook 远程推送", ref enableDiscord))
        {
            _config.EnableDiscordPush = enableDiscord;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.EnableDiscordPush);

        var webhookUrl = _config.DiscordWebhookUrl;
        ImGui.SetNextItemWidth(360f);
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
            ImGui.TextUnformatted(_discordTestStatus);
        }

        ImGui.EndDisabled();
    }

    private bool DrawAetheryteCombo(string label, uint selectedId, out uint updatedId)
    {
        updatedId = selectedId;
        var options = GetOrBuildAetheryteOptions();

        var current = options.FirstOrDefault(o => o.Id == selectedId);
        var preview = current?.DisplayLabel ?? $"以太之光 #{selectedId}";

        var changed = false;
        ImGui.SetNextItemWidth(320f);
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

    private static void DrawColoredText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    private static string FormatTimeSpan(TimeSpan span) =>
        span.TotalHours >= 1.0
            ? $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes:D2}:{span.Seconds:D2}";
}
