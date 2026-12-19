using System.Numerics;
using AutoTreasureHunter.Data;
using AutoTreasureHunter.Engine;
using AutoTreasureHunter.IPC;
using AutoTreasureHunter.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace AutoTreasureHunter.UI;

public sealed class MainWindow : Window
{
    private static readonly Vector4 ColorGreen = new(0.28f, 0.88f, 0.44f, 1.0f);
    private static readonly Vector4 ColorYellow = new(0.96f, 0.78f, 0.24f, 1.0f);
    private static readonly Vector4 ColorRed = new(0.94f, 0.34f, 0.34f, 1.0f);
    private static readonly Vector4 ColorGray = new(0.66f, 0.68f, 0.72f, 1.0f);
    private static readonly Vector4 ColorCyan = new(0.36f, 0.82f, 0.96f, 1.0f);

    private readonly Configuration _config;
    private readonly HuntStateMachine _stateMachine;
    private readonly PluginDependencyChecker _dependencyChecker;
    private readonly StatsService _stats;
    private readonly Action _openConfigUi;

    private IReadOnlyList<PluginStatusEntry> _cachedStatuses = [];
    private DateTime _lastDependencyRefreshUtc = DateTime.MinValue;
    private int _lastRenderedLogCount;
    private bool _autoScrollLogs = true;

    public MainWindow(
        Configuration config,
        HuntStateMachine stateMachine,
        PluginDependencyChecker dependencyChecker,
        StatsService stats,
        Action openConfigUi)
        : base("AutoTreasureHunter - 单人自动挖宝与下底控制台###ATH_MainWindow")
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(stateMachine);
        ArgumentNullException.ThrowIfNull(dependencyChecker);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(openConfigUi);

        _config = config;
        _stateMachine = stateMachine;
        _dependencyChecker = dependencyChecker;
        _stats = stats;
        _openConfigUi = openConfigUi;

        Size = new Vector2(580, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(500, 520),
            MaximumSize = new Vector2(1600, 1400),
        };
    }

    public override void Draw()
    {
        DrawControlToolbar();
        ImGui.Separator();
        DrawStatusSection();
        ImGui.Spacing();
        DrawDependencySection();
        ImGui.Spacing();
        DrawStatsSection();
        ImGui.Spacing();
        DrawLogsSection();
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
        if (ImGui.Button("启动挖宝", new Vector2(110, 32)))
        {
            _stateMachine.Start();
        }

        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();

        ImGui.SameLine();

        ImGui.BeginDisabled(!isRunning && !isPaused);
        var pauseLabel = isPaused ? "继续运行" : "暂停流程";
        if (ImGui.Button(pauseLabel, new Vector2(110, 32)))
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
        if (ImGui.Button("停止运行", new Vector2(110, 32)))
        {
            _stateMachine.Stop("用户手动点击停止");
        }

        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();

        ImGui.SameLine();

        var availWidth = ImGui.GetContentRegionAvail().X;
        var configBtnWidth = MathF.Max(105f, availWidth);
        if (ImGui.Button("打开设置", new Vector2(configBtnWidth, 32)))
        {
            _openConfigUi();
        }
    }

    private void DrawStatusSection()
    {
        var state = _stateMachine.CurrentState;
        var tierInfo = TreasureMapData.GetTierInfo(_config.SelectedMapTier);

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
