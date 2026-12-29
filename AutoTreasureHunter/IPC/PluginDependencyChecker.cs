using AutoTreasureHunter.Data;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoTreasureHunter.IPC;

public enum DependencyCategory
{
    Required,
    Navigation,
    Combat,
    BossModAi,
}

public enum DependencyCheckState
{
    Ready,
    Warning,
    Missing,
    OptionalMissing,
}

public sealed record PluginStatusEntry(
    string InternalName,
    string DisplayName,
    DependencyCategory Category,
    bool IsInstalled,
    bool IsLoaded,
    string Version,
    string StatusText);

public sealed record DependencyCheckRow(
    string FeatureName,
    string PluginSummary,
    bool IsRequired,
    DependencyCheckState State,
    string StateLabel,
    string VersionText,
    string Note);

public sealed class PluginDependencyChecker
{
    private sealed record MonitoredPluginSpec(
        string PrimaryInternalName,
        string DisplayName,
        DependencyCategory Category,
        string[] AcceptedInternalNames);

    private static readonly MonitoredPluginSpec[] MonitoredPlugins =
    [
        new("vnavmesh", "vnavmesh (寻路导航)", DependencyCategory.Navigation, ["vnavmesh"]),
        new("Navex", "Navex (寻路导航)", DependencyCategory.Navigation, ["Navex"]),
        new("Lifestream", "Lifestream (传送/住宅)", DependencyCategory.Required, ["Lifestream"]),
        new("RotationSolver", "RotationSolver (RSR 循环)", DependencyCategory.Combat, ["RotationSolver", "RotationSolverReborn"]),
        new("AEAssist", "AEAssist (AE 循环)", DependencyCategory.Combat, ["AEAssist", "AEAssistV3", "AEAssistLoader", "AEAssistCNVersion"]),
        new("WrathCombo", "WrathCombo (Wrath 循环)", DependencyCategory.Combat, ["WrathCombo"]),
        new("BossModReborn", "BossModReborn (BMR AI)", DependencyCategory.BossModAi, ["BossModReborn"]),
        new("BossMod", "BossMod (VBM AI)", DependencyCategory.BossModAi, ["BossMod"]),
    ];

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IPluginLog _log;

    public PluginDependencyChecker()
        : this(Svc.PluginInterface, Svc.Log)
    {
    }

    public PluginDependencyChecker(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(log);
        _pluginInterface = pluginInterface;
        _log = log;
    }

    public IReadOnlyList<PluginStatusEntry> GetAllStatuses()
    {
        var snapshot = SnapshotInstalledPlugins();
        var results = new List<PluginStatusEntry>(MonitoredPlugins.Length);

        foreach (var spec in MonitoredPlugins)
        {
            results.Add(EvaluateSpec(spec, snapshot));
        }

        return results;
    }

    public PluginStatusEntry GetStatus(string internalName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(internalName);

        var snapshot = SnapshotInstalledPlugins();
        var spec = MonitoredPlugins.FirstOrDefault(
            s => string.Equals(s.PrimaryInternalName, internalName, StringComparison.OrdinalIgnoreCase))
            ?? new MonitoredPluginSpec(internalName, internalName, DependencyCategory.Required, [internalName]);

        return EvaluateSpec(spec, snapshot);
    }

    public bool IsPluginLoaded(string internalName) =>
        !string.IsNullOrWhiteSpace(internalName) && GetStatus(internalName).IsLoaded;

    public bool AreRequiredDependenciesReady(Configuration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return GetMissingDependencies(config).Count == 0;
    }

    public IReadOnlyList<DependencyCheckRow> EvaluateDependencyRows(Configuration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var statuses = GetAllStatuses().ToDictionary(static s => s.InternalName, StringComparer.OrdinalIgnoreCase);
        var rows = new List<DependencyCheckRow>(4);

        // 1. 寻路导航 (必选: vnavmesh / Navex 二选一)
        var vnav = GetOrFallback(statuses, "vnavmesh");
        var navex = GetOrFallback(statuses, "Navex");
        switch (config.NavBackend)
        {
            case NavBackendKind.Auto:
                if (vnav.IsLoaded || navex.IsLoaded)
                {
                    var active = vnav.IsLoaded ? vnav : navex;
                    rows.Add(new DependencyCheckRow(
                        FeatureName: "寻路导航",
                        PluginSummary: $"寻路导航 ({active.InternalName})",
                        IsRequired: true,
                        State: DependencyCheckState.Ready,
                        StateLabel: "已就绪",
                        VersionText: FormatVersion(active.Version),
                        Note: "已满足（vnavmesh / Navex 二选一）"));
                }
                else
                {
                    rows.Add(new DependencyCheckRow(
                        FeatureName: "寻路导航",
                        PluginSummary: "寻路导航 (vnavmesh / Navex)",
                        IsRequired: true,
                        State: DependencyCheckState.Missing,
                        StateLabel: "未加载",
                        VersionText: "-",
                        Note: "必选其一：请安装并启用 vnavmesh 或 Navex"));
                }

                break;

            case NavBackendKind.Vnavmesh:
            case NavBackendKind.Navex:
            default:
                var selectedNav = config.NavBackend == NavBackendKind.Navex ? navex : vnav;
                var altNav = config.NavBackend == NavBackendKind.Navex ? vnav : navex;
                if (selectedNav.IsLoaded)
                {
                    rows.Add(new DependencyCheckRow(
                        FeatureName: "寻路导航",
                        PluginSummary: $"寻路导航 ({selectedNav.InternalName})",
                        IsRequired: true,
                        State: DependencyCheckState.Ready,
                        StateLabel: "已就绪",
                        VersionText: FormatVersion(selectedNav.Version),
                        Note: $"当前指定 {selectedNav.InternalName} 已就绪"));
                }
                else if (altNav.IsLoaded)
                {
                    rows.Add(new DependencyCheckRow(
                        FeatureName: "寻路导航",
                        PluginSummary: $"寻路导航 ({selectedNav.InternalName})",
                        IsRequired: true,
                        State: DependencyCheckState.Warning,
                        StateLabel: "需切换",
                        VersionText: FormatVersion(altNav.Version),
                        Note: $"所选 {selectedNav.InternalName} 未加载，请切换至已加载的 {altNav.InternalName} 或自动选择"));
                }
                else
                {
                    rows.Add(new DependencyCheckRow(
                        FeatureName: "寻路导航",
                        PluginSummary: $"寻路导航 ({selectedNav.InternalName})",
                        IsRequired: true,
                        State: DependencyCheckState.Missing,
                        StateLabel: "未加载",
                        VersionText: selectedNav.IsInstalled ? FormatVersion(selectedNav.Version) : "-",
                        Note: "必选其一：请启用 vnavmesh 或 Navex"));
                }

                break;
        }

        // 2. 跨图传送 (必选: Lifestream)
        var life = GetOrFallback(statuses, "Lifestream");
        if (life.IsLoaded)
        {
            rows.Add(new DependencyCheckRow(
                FeatureName: "跨图传送",
                PluginSummary: "跨图传送 (Lifestream)",
                IsRequired: true,
                State: DependencyCheckState.Ready,
                StateLabel: "已就绪",
                VersionText: FormatVersion(life.Version),
                Note: "以太之光传送、跨服与住宅直传已就绪"));
        }
        else
        {
            rows.Add(new DependencyCheckRow(
                FeatureName: "跨图传送",
                PluginSummary: "跨图传送 (Lifestream)",
                IsRequired: true,
                State: DependencyCheckState.Missing,
                StateLabel: "未加载",
                VersionText: life.IsInstalled ? FormatVersion(life.Version) : "-",
                Note: life.IsInstalled ? "已安装 Lifestream 但尚未启用" : "必选插件：请安装并启用 Lifestream"));
        }

        // 3. 战斗输出 (必选: RSR / AEAssist / WrathCombo 三选一)
        var (requiredCombatKey, requiredCombatShort) = config.CombatPlugin switch
        {
            CombatPluginType.RSR => ("RotationSolver", "RSR"),
            CombatPluginType.AEAssist => ("AEAssist", "AEAssist"),
            CombatPluginType.WrathCombo => ("WrathCombo", "WrathCombo"),
            _ => ("RotationSolver", "RSR"),
        };
        var selectedCombat = GetOrFallback(statuses, requiredCombatKey);
        if (selectedCombat.IsLoaded)
        {
            rows.Add(new DependencyCheckRow(
                FeatureName: "战斗输出",
                PluginSummary: $"战斗输出 ({requiredCombatShort})",
                IsRequired: true,
                State: DependencyCheckState.Ready,
                StateLabel: "已就绪",
                VersionText: FormatVersion(selectedCombat.Version),
                Note: "已满足（RSR / AEAssist / WrathCombo 三选一）"));
        }
        else
        {
            var loadedCombatAlts = new List<(string ShortName, PluginStatusEntry Entry)>();
            foreach (var (key, shortLabel) in new[] { ("RotationSolver", "RSR"), ("AEAssist", "AEAssist"), ("WrathCombo", "WrathCombo") })
            {
                if (!string.Equals(key, requiredCombatKey, StringComparison.OrdinalIgnoreCase) &&
                    statuses.TryGetValue(key, out var altEntry) &&
                    altEntry.IsLoaded)
                {
                    loadedCombatAlts.Add((shortLabel, altEntry));
                }
            }

            if (loadedCombatAlts.Count > 0)
            {
                var altLabel = string.Join(" / ", loadedCombatAlts.Select(static a => a.ShortName));
                rows.Add(new DependencyCheckRow(
                    FeatureName: "战斗输出",
                    PluginSummary: $"战斗输出 ({requiredCombatShort})",
                    IsRequired: true,
                    State: DependencyCheckState.Warning,
                    StateLabel: "需切换",
                    VersionText: FormatVersion(loadedCombatAlts[0].Entry.Version),
                    Note: $"所选 {requiredCombatShort} 未加载，请在配置切换至已加载的 {altLabel}"));
            }
            else
            {
                rows.Add(new DependencyCheckRow(
                    FeatureName: "战斗输出",
                    PluginSummary: "战斗输出 (RSR / AE / Wrath)",
                    IsRequired: true,
                    State: DependencyCheckState.Missing,
                    StateLabel: "未加载",
                    VersionText: "-",
                    Note: "必选其一：请启用 RSR、AEAssist 或 WrathCombo"));
            }
        }

        // 4. AI 走位 (可选: BossModReborn / BossMod 二选一)
        var bmr = GetOrFallback(statuses, "BossModReborn");
        var vbm = GetOrFallback(statuses, "BossMod");
        var loadedBm = bmr.IsLoaded ? bmr : (vbm.IsLoaded ? vbm : null);
        if (loadedBm != null)
        {
            rows.Add(new DependencyCheckRow(
                FeatureName: "AI 走位",
                PluginSummary: $"AI 走位 ({loadedBm.InternalName})",
                IsRequired: false,
                State: DependencyCheckState.Ready,
                StateLabel: "已就绪",
                VersionText: FormatVersion(loadedBm.Version),
                Note: config.EnableBossModAi
                    ? "已满足（BossModReborn / BossMod 二选一）"
                    : "已加载（当前配置未开启自动走位）"));
        }
        else if (config.EnableBossModAi)
        {
            rows.Add(new DependencyCheckRow(
                FeatureName: "AI 走位",
                PluginSummary: "AI 走位 (BMR / BossMod)",
                IsRequired: false,
                State: DependencyCheckState.Warning,
                StateLabel: "未加载",
                VersionText: "-",
                Note: "已开启 AI 走位，请启用 BMR / BossMod 或关闭该开关"));
        }
        else
        {
            rows.Add(new DependencyCheckRow(
                FeatureName: "AI 走位",
                PluginSummary: "AI 走位 (BMR / BossMod)",
                IsRequired: false,
                State: DependencyCheckState.OptionalMissing,
                StateLabel: "未加载",
                VersionText: "-",
                Note: "可选功能，当前未开启"));
        }

        return rows;
    }

    public IReadOnlyList<string> GetMissingDependencies(Configuration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var statuses = GetAllStatuses().ToDictionary(static s => s.InternalName, StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();

        var vnavLoaded = IsEntryLoaded(statuses, "vnavmesh");
        var navexLoaded = IsEntryLoaded(statuses, "Navex");
        switch (config.NavBackend)
        {
            case NavBackendKind.Auto:
                if (!vnavLoaded && !navexLoaded)
                {
                    missing.Add("vnavmesh / Navex (寻路插件均未加载)");
                }

                break;

            case NavBackendKind.Navex:
                if (!navexLoaded)
                {
                    missing.Add(vnavLoaded
                        ? "Navex (未加载，可在配置中切换为 vnavmesh 或自动选择)"
                        : "Navex (未加载)");
                }

                break;

            case NavBackendKind.Vnavmesh:
            default:
                if (!vnavLoaded)
                {
                    missing.Add(navexLoaded
                        ? "vnavmesh (未加载，可在配置中切换为 Navex 或自动选择)"
                        : "vnavmesh (未加载)");
                }

                break;
        }

        if (!IsEntryLoaded(statuses, "Lifestream"))
        {
            missing.Add("Lifestream (未加载)");
        }

        var requiredCombatPlugin = config.CombatPlugin switch
        {
            CombatPluginType.RSR => "RotationSolver",
            CombatPluginType.AEAssist => "AEAssist",
            CombatPluginType.WrathCombo => "WrathCombo",
            _ => "RotationSolver",
        };

        if (!IsEntryLoaded(statuses, requiredCombatPlugin))
        {
            var altCombat = new[] { "RotationSolver", "AEAssist", "WrathCombo" }
                .FirstOrDefault(k => !string.Equals(k, requiredCombatPlugin, StringComparison.OrdinalIgnoreCase) && IsEntryLoaded(statuses, k));
            missing.Add(altCombat != null
                ? $"{requiredCombatPlugin} (当前所选未加载，可切换至已加载的 {altCombat})"
                : $"{requiredCombatPlugin} (未加载)");
        }

        if (config.EnableBossModAi &&
            !IsEntryLoaded(statuses, "BossModReborn") &&
            !IsEntryLoaded(statuses, "BossMod"))
        {
            missing.Add("BossModReborn / BossMod (已开启 AI 走位但两者均未加载)");
        }

        return missing;
    }

    private static PluginStatusEntry GetOrFallback(IReadOnlyDictionary<string, PluginStatusEntry> map, string key) =>
        map.TryGetValue(key, out var entry)
            ? entry
            : new PluginStatusEntry(key, key, DependencyCategory.Required, false, false, "-", "未安装");

    private static string FormatVersion(string version) =>
        string.IsNullOrWhiteSpace(version) || version == "-" ? "-" : version;

    private static bool IsEntryLoaded(IReadOnlyDictionary<string, PluginStatusEntry> map, string key) =>
        map.TryGetValue(key, out var entry) && entry.IsLoaded;

    private static PluginStatusEntry EvaluateSpec(MonitoredPluginSpec spec, IExposedPlugin[] snapshot)
    {
        IExposedPlugin? loadedMatch = null;
        IExposedPlugin? installedMatch = null;

        foreach (var plugin in snapshot)
        {
            if (!spec.AcceptedInternalNames.Any(name => string.Equals(plugin.InternalName, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            installedMatch ??= plugin;
            if (plugin.IsLoaded)
            {
                loadedMatch = plugin;
                break;
            }
        }

        var target = loadedMatch ?? installedMatch;
        if (target == null && string.Equals(spec.PrimaryInternalName, "AEAssist", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var plugin in snapshot)
            {
                var matchesPrefix =
                    (!string.IsNullOrEmpty(plugin.InternalName) && plugin.InternalName.StartsWith("AEAssist", StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(plugin.Name) && plugin.Name.StartsWith("AEAssist", StringComparison.OrdinalIgnoreCase));
                if (!matchesPrefix) continue;
                installedMatch ??= plugin;
                if (plugin.IsLoaded)
                {
                    loadedMatch = plugin;
                    break;
                }
            }

            target = loadedMatch ?? installedMatch;
            if (target == null && (Svc.Commands.Commands.ContainsKey("/aepull") || Svc.Commands.Commands.ContainsKey("/aestop")))
            {
                return new PluginStatusEntry(
                    InternalName: spec.PrimaryInternalName,
                    DisplayName: spec.DisplayName,
                    Category: spec.Category,
                    IsInstalled: true,
                    IsLoaded: true,
                    Version: "-",
                    StatusText: "已加载 (本地/命令检测)");
            }
        }

        if (target == null)
        {
            return new PluginStatusEntry(
                InternalName: spec.PrimaryInternalName,
                DisplayName: spec.DisplayName,
                Category: spec.Category,
                IsInstalled: false,
                IsLoaded: false,
                Version: "-",
                StatusText: "未安装");
        }

        var version = target.Version?.ToString() ?? "-";
        var isLoaded = target.IsLoaded;
        var statusText = isLoaded ? $"已启用 (v{version})" : $"已安装但未启用 (v{version})";

        return new PluginStatusEntry(
            InternalName: spec.PrimaryInternalName,
            DisplayName: spec.DisplayName,
            Category: spec.Category,
            IsInstalled: true,
            IsLoaded: isLoaded,
            Version: version,
            StatusText: statusText);
    }

    private IExposedPlugin[] SnapshotInstalledPlugins()
    {
        try
        {
            return _pluginInterface.InstalledPlugins.ToArray();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Failed to snapshot IDalamudPluginInterface.InstalledPlugins.");
            return [];
        }
    }
}
