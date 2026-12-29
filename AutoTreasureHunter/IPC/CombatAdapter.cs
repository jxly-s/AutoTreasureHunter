using AutoTreasureHunter.Data;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoTreasureHunter.IPC;

public interface ICombatAdapter
{
    string Name { get; }

    string InternalPluginName { get; }

    bool IsLoaded();

    bool EnableCombat();

    bool DisableCombat();
}

public sealed class RsrCombatAdapter : ICombatAdapter
{
    private static readonly string[] AcceptedInternalNames = ["RotationSolver", "RotationSolverReborn"];

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IPluginLog _log;

    public RsrCombatAdapter()
        : this(Svc.PluginInterface, Svc.Commands, Svc.Log)
    {
    }

    public RsrCombatAdapter(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _log = log;
    }

    public string Name => "Rotation Solver Reborn";

    public string InternalPluginName => "RotationSolver";

    public bool IsLoaded() => CombatPluginUtil.IsAnyLoaded(_pluginInterface, AcceptedInternalNames);

    public bool EnableCombat()
    {
        if (!IsLoaded())
        {
            _log.Warning("RSR is not loaded; cannot enable combat.");
            return false;
        }

        return CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/rotation auto", "/rsr auto");
    }

    public bool DisableCombat()
    {
        if (!IsLoaded())
        {
            return false;
        }

        return CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/rotation off", "/rsr off");
    }
}

public sealed class AeAssistCombatAdapter : ICombatAdapter
{
    private static readonly string[] AcceptedInternalNames = ["AEAssist", "AEAssistV3", "AEAssistLoader", "AEAssistCNVersion"];

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<bool, object> _aeSetStop;
    private readonly ICallGateSubscriber<bool, object> _aeSetEnable;
    private bool _enabledByUs;

    public AeAssistCombatAdapter()
        : this(Svc.PluginInterface, Svc.Commands, Svc.Log)
    {
    }

    public AeAssistCombatAdapter(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _log = log;

        _aeSetStop = _pluginInterface.GetIpcSubscriber<bool, object>("AEAssist.SetStop");
        _aeSetEnable = _pluginInterface.GetIpcSubscriber<bool, object>("AEAssist.SetAuto");
    }

    public string Name => "AEAssist";

    public string InternalPluginName => "AEAssist";

    public bool IsLoaded() =>
        CombatPluginUtil.IsAnyLoaded(_pluginInterface, AcceptedInternalNames) ||
        _commandManager.Commands.ContainsKey("/aepull") ||
        _commandManager.Commands.ContainsKey("/aestop");

    public bool EnableCombat()
    {
        if (!IsLoaded())
        {
            _log.Warning("AEAssist is not loaded; cannot enable combat.");
            return false;
        }

        if (TryInvokeIpc(enable: true))
        {
            _enabledByUs = true;
            return true;
        }

        if (CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/aepull on", "/ae on", "/ae start", "/aea on", "/aea start"))
        {
            _enabledByUs = true;
            return true;
        }

        if (!_enabledByUs && CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/ae", "/aea"))
        {
            _enabledByUs = true;
            return true;
        }

        return _enabledByUs;
    }

    public bool DisableCombat()
    {
        if (!IsLoaded())
        {
            _enabledByUs = false;
            return false;
        }

        if (TryInvokeIpc(enable: false))
        {
            _enabledByUs = false;
            return true;
        }

        if (CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/aepull off", "/aestop", "/ae off", "/ae stop", "/aea off", "/aea stop"))
        {
            _enabledByUs = false;
            return true;
        }

        if (_enabledByUs && CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/ae", "/aea"))
        {
            _enabledByUs = false;
            return true;
        }

        _enabledByUs = false;
        return false;
    }

    private bool TryInvokeIpc(bool enable)
    {
        try
        {
            _aeSetEnable.InvokeAction(enable);
            return true;
        }
        catch
        {
            // Fall through to SetStop subscriber.
        }

        try
        {
            _aeSetStop.InvokeAction(!enable);
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"AEAssist IPC toggle ({enable}) unavailable; falling back to chat commands.");
            return false;
        }
    }
}

public sealed class WrathComboAdapter : ICombatAdapter, IDisposable
{
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<string, string, Guid?> _registerForLease;
    private readonly ICallGateSubscriber<Guid, bool, int> _setAutoRotationStateInt;
    private readonly ICallGateSubscriber<Guid, bool, object> _setAutoRotationStateAction;
    private readonly ICallGateSubscriber<Guid, object> _releaseControl;

    private Guid? _leaseId;

    public WrathComboAdapter()
        : this(Svc.PluginInterface, Svc.Commands, Svc.Log)
    {
    }

    public WrathComboAdapter(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _log = log;

        _registerForLease = _pluginInterface.GetIpcSubscriber<string, string, Guid?>("WrathCombo.RegisterForLease");
        _setAutoRotationStateInt = _pluginInterface.GetIpcSubscriber<Guid, bool, int>("WrathCombo.SetAutoRotationState");
        _setAutoRotationStateAction = _pluginInterface.GetIpcSubscriber<Guid, bool, object>("WrathCombo.SetAutoRotationState");
        _releaseControl = _pluginInterface.GetIpcSubscriber<Guid, object>("WrathCombo.ReleaseControl");
    }

    public string Name => "Wrath Combo";

    public string InternalPluginName => "WrathCombo";

    public bool IsLoaded() => CombatPluginUtil.IsAnyLoaded(_pluginInterface, [InternalPluginName]);

    public bool EnableCombat()
    {
        if (!IsLoaded())
        {
            _log.Warning("WrathCombo is not loaded; cannot enable combat.");
            return false;
        }

        if (TrySetAutoRotationViaIpc(state: true))
        {
            return true;
        }

        return CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/wrath auto on");
    }

    public bool DisableCombat()
    {
        if (!IsLoaded())
        {
            _leaseId = null;
            return false;
        }

        var ipcSucceeded = TrySetAutoRotationViaIpc(state: false);
        var cmdSucceeded = CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/wrath auto off");
        return ipcSucceeded || cmdSucceeded;
    }

    public void Dispose()
    {
        if (_leaseId is not { } lease)
        {
            return;
        }

        try
        {
            if (IsLoaded())
            {
                _releaseControl.InvokeAction(lease);
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "WrathCombo.ReleaseControl failed during Dispose.");
        }
        finally
        {
            _leaseId = null;
        }
    }

    private bool TrySetAutoRotationViaIpc(bool state)
    {
        try
        {
            _leaseId ??= _registerForLease.InvokeFunc(Plugin.PluginName, Plugin.PluginName);
            if (_leaseId is not { } lease)
            {
                return false;
            }

            try
            {
                _ = _setAutoRotationStateInt.InvokeFunc(lease, state);
                return true;
            }
            catch
            {
                _setAutoRotationStateAction.InvokeAction(lease, state);
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"WrathCombo IPC SetAutoRotationState({state}) failed; falling back to '/wrath auto'.");
            _leaseId = null;
            return false;
        }
    }
}

public sealed class BossModAiController
{
    public const string BmrInternalName = "BossModReborn";
    public const string VbmInternalName = "BossMod";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<bool, object> _bmrAiSetEnabled;
    private readonly ICallGateSubscriber<string, object> _bmrAiSetPreset;

    public BossModAiController()
        : this(Svc.PluginInterface, Svc.Commands, Svc.Log)
    {
    }

    public BossModAiController(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _log = log;

        _bmrAiSetEnabled = _pluginInterface.GetIpcSubscriber<bool, object>("BossMod.AI.SetEnabled");
        _bmrAiSetPreset = _pluginInterface.GetIpcSubscriber<string, object>("BossMod.AI.SetPreset");
    }

    public bool IsBossModRebornLoaded() => CombatPluginUtil.IsAnyLoaded(_pluginInterface, [BmrInternalName]);

    public bool IsVanillaBossModLoaded() => CombatPluginUtil.IsAnyLoaded(_pluginInterface, [VbmInternalName]);

    public bool IsLoaded() => CombatPluginUtil.IsAnyLoaded(_pluginInterface, [BmrInternalName, VbmInternalName]);

    public bool EnableAi()
    {
        if (!IsLoaded())
        {
            return false;
        }

        var ipcApplied = TrySetAiViaIpc(enable: true);

        var cmdApplied = false;
        if (IsBossModRebornLoaded() || CombatPluginUtil.HasCommand(_commandManager, "/bmrai"))
        {
            cmdApplied |= CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/bmrai on");
        }

        if (!cmdApplied && (IsVanillaBossModLoaded() || CombatPluginUtil.HasCommand(_commandManager, "/vbm")))
        {
            cmdApplied |= CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/vbm ai on");
        }

        if (!cmdApplied && !ipcApplied)
        {
            cmdApplied = CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/bmrai on", "/vbm ai on");
        }

        return ipcApplied || cmdApplied;
    }

    public bool DisableAi()
    {
        if (!IsLoaded())
        {
            return false;
        }

        var ipcApplied = TrySetAiViaIpc(enable: false);
        var cmdApplied = false;

        if (CombatPluginUtil.HasCommand(_commandManager, "/bmrai") || IsBossModRebornLoaded())
        {
            cmdApplied |= CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/bmrai off");
        }

        if (CombatPluginUtil.HasCommand(_commandManager, "/vbm") || IsVanillaBossModLoaded())
        {
            cmdApplied |= CombatPluginUtil.TryProcessCommands(_commandManager, _log, "/vbm ai off");
        }

        return ipcApplied || cmdApplied;
    }

    private bool TrySetAiViaIpc(bool enable)
    {
        try
        {
            _bmrAiSetEnabled.InvokeAction(enable);
            return true;
        }
        catch
        {
            // BossMod.AI.SetEnabled gate not registered; fall back to commands.
        }

        if (!enable)
        {
            try
            {
                _bmrAiSetPreset.InvokeAction(string.Empty);
                return true;
            }
            catch
            {
                // Ignore if SetPreset gate is not exposed.
            }
        }

        return false;
    }
}

public sealed class CombatOrchestrator : IDisposable
{
    private readonly Configuration _configuration;
    private readonly IPluginLog _log;
    private readonly Dictionary<CombatPluginType, ICombatAdapter> _adapters;
    private readonly WrathComboAdapter _wrathAdapter;
    private ICombatAdapter? _engagedAdapter;
    private bool _bossModEngaged;

    public CombatOrchestrator(Configuration configuration)
        : this(configuration, Svc.PluginInterface, Svc.Commands, Svc.Log)
    {
    }

    public CombatOrchestrator(
        Configuration configuration,
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(log);

        _configuration = configuration;
        _log = log;

        _wrathAdapter = new WrathComboAdapter(pluginInterface, commandManager, log);
        _adapters = new Dictionary<CombatPluginType, ICombatAdapter>
        {
            [CombatPluginType.RSR] = new RsrCombatAdapter(pluginInterface, commandManager, log),
            [CombatPluginType.AEAssist] = new AeAssistCombatAdapter(pluginInterface, commandManager, log),
            [CombatPluginType.WrathCombo] = _wrathAdapter,
        };

        BossModAi = new BossModAiController(pluginInterface, commandManager, log);
    }

    public BossModAiController BossModAi { get; }

    public ICombatAdapter GetAdapter(CombatPluginType type) =>
        _adapters.TryGetValue(type, out var adapter) ? adapter : _adapters[CombatPluginType.RSR];

    public bool IsAnyCombatPluginLoaded(CombatPluginType type) => GetAdapter(type).IsLoaded();

    public bool IsAnyCombatPluginLoaded() => _adapters.Values.Any(static a => a.IsLoaded());

    public bool EngageCombat() => EngageCombat(_configuration.EnableBossModAi);

    public bool EngageCombat(bool enableBossModAi)
    {
        var adapter = GetAdapter(_configuration.CombatPlugin);
        if (!adapter.IsLoaded())
        {
            var fallback = _adapters.Values.FirstOrDefault(static a => a.IsLoaded());
            if (fallback == null)
            {
                _log.Error($"Configured combat plugin '{adapter.Name}' is not loaded and no fallback combat plugin is active.");
                return false;
            }

            _log.Warning($"Configured combat plugin '{adapter.Name}' is not loaded; falling back to '{fallback.Name}'.");
            adapter = fallback;
        }

        var combatEnabled = adapter.EnableCombat();
        if (combatEnabled)
        {
            _engagedAdapter = adapter;
        }

        if (enableBossModAi && BossModAi.IsLoaded())
        {
            _bossModEngaged = BossModAi.EnableAi();
        }

        return combatEnabled;
    }

    public bool SetBossModAiEnabled(bool enabled)
    {
        try
        {
            if (!BossModAi.IsLoaded())
            {
                if (!enabled)
                {
                    _bossModEngaged = false;
                }

                return false;
            }

            if (enabled)
            {
                _bossModEngaged = BossModAi.EnableAi();
                return _bossModEngaged;
            }

            var ok = BossModAi.DisableAi();
            _bossModEngaged = false;
            return ok;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"Error while toggling BossMod AI ({enabled}).");
            if (!enabled)
            {
                _bossModEngaged = false;
            }

            return false;
        }
    }

    public void DisengageCombat()
    {
        try
        {
            if (_engagedAdapter != null)
            {
                _engagedAdapter.DisableCombat();
                _engagedAdapter = null;
            }
            else
            {
                var configured = GetAdapter(_configuration.CombatPlugin);
                if (configured.IsLoaded())
                {
                    configured.DisableCombat();
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Error while disabling combat adapter.");
        }

        try
        {
            if (_bossModEngaged || BossModAi.IsLoaded())
            {
                BossModAi.DisableAi();
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Error while disabling BossMod AI.");
        }
        finally
        {
            _bossModEngaged = false;
        }
    }

    public void Dispose()
    {
        DisengageCombat();
        _wrathAdapter.Dispose();
    }
}

internal static class CombatPluginUtil
{
    public static bool IsAnyLoaded(IDalamudPluginInterface pluginInterface, ReadOnlySpan<string> internalNames)
    {
        try
        {
            foreach (var plugin in pluginInterface.InstalledPlugins)
            {
                if (!plugin.IsLoaded)
                {
                    continue;
                }

                foreach (var candidate in internalNames)
                {
                    if (string.Equals(plugin.InternalName, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore transient enumeration failure during plugin reload.
        }

        return false;
    }

    public static bool HasCommand(ICommandManager commandManager, string commandPrefix)
    {
        try
        {
            return commandManager.Commands.ContainsKey(commandPrefix);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryProcessCommands(ICommandManager commandManager, IPluginLog log, params ReadOnlySpan<string> commands)
    {
        foreach (var cmd in commands)
        {
            if (string.IsNullOrWhiteSpace(cmd))
            {
                continue;
            }

            var spaceIdx = cmd.IndexOf(' ');
            var rootCmd = spaceIdx > 0 ? cmd[..spaceIdx] : cmd;

            try
            {
                if (commandManager.Commands.ContainsKey(rootCmd) && commandManager.ProcessCommand(cmd))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Command execution threw an exception for '{cmd}'.");
            }
        }

        return false;
    }
}
