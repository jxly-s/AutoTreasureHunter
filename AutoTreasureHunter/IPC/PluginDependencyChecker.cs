using AutoTreasureHunter.Data;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoTreasureHunter.IPC;

public enum DependencyCategory
{
    Required,
    Combat,
    BossModAi,
}

public sealed record PluginStatusEntry(
    string InternalName,
    string DisplayName,
    DependencyCategory Category,
    bool IsInstalled,
    bool IsLoaded,
    string Version,
    string StatusText);

public sealed class PluginDependencyChecker
{
    private sealed record MonitoredPluginSpec(
        string PrimaryInternalName,
        string DisplayName,
        DependencyCategory Category,
        string[] AcceptedInternalNames);

    private static readonly MonitoredPluginSpec[] MonitoredPlugins =
    [
        new("vnavmesh", "vnavmesh (寻路导航)", DependencyCategory.Required, ["vnavmesh"]),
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

    public IReadOnlyList<string> GetMissingDependencies(Configuration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var statuses = GetAllStatuses().ToDictionary(static s => s.InternalName, StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();

        if (!IsEntryLoaded(statuses, "vnavmesh"))
        {
            missing.Add("vnavmesh (未加载)");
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
            missing.Add($"{requiredCombatPlugin} (当前所选战斗插件未加载)");
        }

        if (config.EnableBossModAi &&
            !IsEntryLoaded(statuses, "BossModReborn") &&
            !IsEntryLoaded(statuses, "BossMod"))
        {
            missing.Add("BossModReborn / BossMod (已开启 AI 走位但两者均未加载)");
        }

        return missing;
    }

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
