using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace QuickGoto.IPC;

public sealed class LifestreamIpc
{
    public const string PluginInternalName = "Lifestream";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<string, object> _executeCommand;
    private readonly ICallGateSubscriber<bool> _isBusy;
    private readonly ICallGateSubscriber<uint, byte, bool> _teleport;
    private readonly ICallGateSubscriber<object> _abort;
    private readonly ICallGateSubscriber<uint, bool> _aethernetTeleportById;
    private readonly ICallGateSubscriber<string, bool> _aethernetTeleport;
    private readonly ICallGateSubscriber<uint> _getActiveAetheryte;
    private readonly ICallGateSubscriber<uint, int, Vector3?> _getPlotEntrance;

    public LifestreamIpc()
        : this(Svc.PluginInterface, Svc.Commands, Svc.Log)
    {
    }

    public LifestreamIpc(IDalamudPluginInterface pluginInterface, ICommandManager commandManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(commandManager);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _log = log;

        _executeCommand = _pluginInterface.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
        _isBusy = _pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        _teleport = _pluginInterface.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
        _abort = _pluginInterface.GetIpcSubscriber<object>("Lifestream.Abort");
        _aethernetTeleportById = _pluginInterface.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportById");
        _aethernetTeleport = _pluginInterface.GetIpcSubscriber<string, bool>("Lifestream.AethernetTeleport");
        _getActiveAetheryte = _pluginInterface.GetIpcSubscriber<uint>("Lifestream.GetActiveAetheryte");
        _getPlotEntrance = _pluginInterface.GetIpcSubscriber<uint, int, Vector3?>("Lifestream.GetPlotEntrance");
    }

    public bool IsAvailable()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            _ = _isBusy.InvokeFunc();
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Lifestream IPC availability probe failed.");
            return false;
        }
    }

    public bool ExecuteCommand(string commandArguments)
    {
        if (string.IsNullOrWhiteSpace(commandArguments))
        {
            return false;
        }

        var trimmed = commandArguments.Trim();
        var subArg = trimmed.StartsWith("/li ", StringComparison.OrdinalIgnoreCase)
            ? trimmed[4..].Trim()
            : trimmed.Equals("/li", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : trimmed;

        if (IsPluginLoaded() && !string.IsNullOrEmpty(subArg))
        {
            try
            {
                _executeCommand.InvokeAction(subArg);
                return true;
            }
            catch (Exception ex)
            {
                _log.Warning(ex, $"Lifestream.ExecuteCommand IPC failed for '{subArg}', falling back to '/li {subArg}'.");
            }
        }

        try
        {
            var slashCommand = string.IsNullOrEmpty(subArg) ? "/li" : $"/li {subArg}";
            return _commandManager.ProcessCommand(slashCommand);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Failed to execute Lifestream command '{commandArguments}'.");
            return false;
        }
    }

    public unsafe bool TeleportToAetheryte(uint aetheryteId, byte subIndex = 0)
    {
        if (aetheryteId == 0)
        {
            _log.Warning("TeleportToAetheryte ignored because aetheryteId is 0.");
            return false;
        }

        if (IsPluginLoaded())
        {
            try
            {
                if (_teleport.InvokeFunc(aetheryteId, subIndex))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                _log.Warning(ex, $"Lifestream.Teleport IPC failed for AetheryteId={aetheryteId}; falling back to Telepo.");
            }
        }

        try
        {
            var telepo = Telepo.Instance();
            if (telepo == null)
            {
                _log.Error("Telepo.Instance() returned null during fallback teleport.");
                return false;
            }

            return telepo->Teleport(aetheryteId, subIndex);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Native Telepo->Teleport failed for AetheryteId={aetheryteId}.");
            return false;
        }
    }

    public bool IsBusy()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _isBusy.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Lifestream.IsBusy IPC call failed.");
            return false;
        }
    }

    public void Abort()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return;
            }

            _abort.InvokeAction();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Lifestream.Abort IPC call failed.");
        }
    }

    public bool AethernetTeleportById(uint aethernetSheetRowId)
    {
        if (aethernetSheetRowId == 0)
        {
            return false;
        }

        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _aethernetTeleportById.InvokeFunc(aethernetSheetRowId);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"Lifestream.AethernetTeleportById IPC failed for RowId={aethernetSheetRowId}.");
            return false;
        }
    }

    public bool AethernetTeleport(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination))
        {
            return false;
        }

        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _aethernetTeleport.InvokeFunc(destination.Trim());
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"Lifestream.AethernetTeleport IPC failed for destination='{destination}'.");
            return false;
        }
    }

    public uint GetActiveAetheryte()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return 0;
            }

            return _getActiveAetheryte.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Lifestream.GetActiveAetheryte IPC call failed.");
            return 0;
        }
    }

    public Vector3? GetPlotEntrance(uint territory, int plotZeroBased)
    {
        if (territory == 0 || plotZeroBased < 0)
        {
            return null;
        }

        try
        {
            if (!IsPluginLoaded())
            {
                return null;
            }

            return _getPlotEntrance.InvokeFunc(territory, plotZeroBased);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"Lifestream.GetPlotEntrance IPC call failed for Territory={territory}, PlotZeroBased={plotZeroBased}.");
            return null;
        }
    }

    private bool IsPluginLoaded()
    {
        try
        {
            return _pluginInterface.InstalledPlugins.Any(
                static p => p.IsLoaded && string.Equals(p.InternalName, PluginInternalName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}
