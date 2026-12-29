using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace QuickGoto.IPC;

public sealed class VnavmeshIpc
{
    public const string PluginInternalName = "vnavmesh";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<bool> _navIsReady;
    private readonly ICallGateSubscriber<float> _navBuildProgress;
    private readonly ICallGateSubscriber<Vector3, bool, bool> _pathfindAndMoveTo;
    private readonly ICallGateSubscriber<bool> _pathfindInProgress;
    private readonly ICallGateSubscriber<List<Vector3>, bool, object> _pathMoveTo;
    private readonly ICallGateSubscriber<bool> _pathIsRunning;
    private readonly ICallGateSubscriber<object> _pathStop;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> _pointOnFloor;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> _nearestPoint;

    public VnavmeshIpc()
        : this(Svc.PluginInterface, Svc.Log)
    {
    }

    public VnavmeshIpc(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _log = log;

        _navIsReady = _pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        _navBuildProgress = _pluginInterface.GetIpcSubscriber<float>("vnavmesh.Nav.BuildProgress");
        _pathfindAndMoveTo = _pluginInterface.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        _pathfindInProgress = _pluginInterface.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        _pathMoveTo = _pluginInterface.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo");
        _pathIsRunning = _pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        _pathStop = _pluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        _pointOnFloor = _pluginInterface.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor");
        _nearestPoint = _pluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
    }

    public bool IsAvailable()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            _ = _navIsReady.InvokeFunc();
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "vnavmesh IPC availability probe failed.");
            return false;
        }
    }

    public bool IsReady()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _navIsReady.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "vnavmesh.Nav.IsReady IPC call failed.");
            return false;
        }
    }

    public float BuildProgress()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return 0f;
            }

            return _navBuildProgress.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "vnavmesh.Nav.BuildProgress IPC call failed.");
            return 0f;
        }
    }

    public bool MoveTo(Vector3 dest, bool fly)
    {
        try
        {
            if (!IsPluginLoaded())
            {
                _log.Warning("Cannot call MoveTo: vnavmesh is not loaded.");
                return false;
            }

            return _pathfindAndMoveTo.InvokeFunc(dest, fly);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"vnavmesh.SimpleMove.PathfindAndMoveTo failed for dest={dest}, fly={fly}.");
            return false;
        }
    }

    public bool MoveDirect(Vector3 dest, bool fly)
    {
        try
        {
            if (!IsPluginLoaded())
            {
                _log.Warning("Cannot call MoveDirect: vnavmesh is not loaded.");
                return false;
            }

            _pathMoveTo.InvokeAction(new List<Vector3> { dest }, fly);
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"vnavmesh.Path.MoveTo direct move failed for dest={dest}, fly={fly}.");
            return false;
        }
    }

    public bool IsPathfinding()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _pathfindInProgress.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "vnavmesh.SimpleMove.PathfindInProgress IPC call failed.");
            return false;
        }
    }

    public bool IsRunning()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _pathIsRunning.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "vnavmesh.Path.IsRunning IPC call failed.");
            return false;
        }
    }

    public bool IsMovingOrPathfinding() => IsRunning() || IsPathfinding();

    public void Stop()
    {
        try
        {
            if (!IsPluginLoaded() || (!IsRunning() && !IsPathfinding()))
            {
                return;
            }

            _pathStop.InvokeAction();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "vnavmesh.Path.Stop IPC call failed.");
        }
    }

    public Vector3? PointOnFloor(Vector3 pos, bool allowUnlandable = false, float halfExtentXZ = 5f)
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return null;
            }

            return _pointOnFloor.InvokeFunc(pos, allowUnlandable, halfExtentXZ);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"vnavmesh.Query.Mesh.PointOnFloor failed for pos={pos}.");
            return null;
        }
    }

    public Vector3? NearestPoint(Vector3 pos, float halfExtentXZ = 2f, float halfExtentY = 1.5f)
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return null;
            }

            return _nearestPoint.InvokeFunc(pos, halfExtentXZ, halfExtentY);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"vnavmesh.Query.Mesh.NearestPoint failed for pos={pos}.");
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
