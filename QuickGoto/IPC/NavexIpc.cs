using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace QuickGoto.IPC;

public sealed class NavexIpc
{
    public const string PluginInternalName = "Navex";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<bool> _navIsReady;
    private readonly ICallGateSubscriber<bool> _navIsGroundReady;
    private readonly ICallGateSubscriber<bool> _navIsFlightSupported;
    private readonly ICallGateSubscriber<bool> _navIsBuilding;
    private readonly ICallGateSubscriber<float> _navGroundProgress;
    private readonly ICallGateSubscriber<Vector3, Vector3, Vector3?> _groundNearestPoint;
    private readonly ICallGateSubscriber<Vector2, Vector3?> _resolveWorldXz;
    private readonly ICallGateSubscriber<Vector3, int, float, ulong> _moveTo;
    private readonly ICallGateSubscriber<ulong> _moveCurrentPlanId;
    private readonly ICallGateSubscriber<object> _moveStop;

    public NavexIpc()
        : this(Svc.PluginInterface, Svc.Log)
    {
    }

    public NavexIpc(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(log);

        _pluginInterface = pluginInterface;
        _log = log;

        _navIsReady = _pluginInterface.GetIpcSubscriber<bool>("Navex.Nav.IsReady");
        _navIsGroundReady = _pluginInterface.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady");
        _navIsFlightSupported = _pluginInterface.GetIpcSubscriber<bool>("Navex.Nav.IsFlightSupported");
        _navIsBuilding = _pluginInterface.GetIpcSubscriber<bool>("Navex.Nav.IsBuilding");
        _navGroundProgress = _pluginInterface.GetIpcSubscriber<float>("Navex.Nav.GroundProgress");
        _groundNearestPoint = _pluginInterface.GetIpcSubscriber<Vector3, Vector3, Vector3?>("Navex.Query.Ground.NearestPoint");
        _resolveWorldXz = _pluginInterface.GetIpcSubscriber<Vector2, Vector3?>("Navex.Query.ResolveWorldXZ");
        _moveTo = _pluginInterface.GetIpcSubscriber<Vector3, int, float, ulong>("Navex.Move.To");
        _moveCurrentPlanId = _pluginInterface.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID");
        _moveStop = _pluginInterface.GetIpcSubscriber<object>("Navex.Move.Stop");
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
            _log.Debug(ex, "Navex IPC availability probe failed.");
            return false;
        }
    }

    public bool IsReadyRaw()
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
            _log.Debug(ex, "Navex.Nav.IsReady IPC call failed.");
            return false;
        }
    }

    public bool IsGroundReady()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _navIsGroundReady.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Navex.Nav.IsGroundReady IPC call failed.");
            return false;
        }
    }

    public bool IsFlightSupported()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _navIsFlightSupported.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Navex.Nav.IsFlightSupported IPC call failed.");
            return false;
        }
    }

    public bool IsBuilding()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return false;
            }

            return _navIsBuilding.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Navex.Nav.IsBuilding IPC call failed.");
            return false;
        }
    }

    public bool IsReady() => IsGroundReady() || IsReadyRaw();

    public float BuildProgress()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return 0f;
            }

            return _navGroundProgress.InvokeFunc();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Navex.Nav.GroundProgress IPC call failed.");
            return 0f;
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

            return _moveCurrentPlanId.InvokeFunc() != 0UL;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Navex.Move.CurrentPlanID IPC call failed.");
            return false;
        }
    }

    public bool IsPathfinding() => false;

    public bool IsMovingOrPathfinding() => IsRunning();

    public bool MoveTo(Vector3 dest, bool fly, float tolerance = 0f)
    {
        try
        {
            if (!IsPluginLoaded())
            {
                _log.Warning("Cannot call MoveTo: Navex is not loaded.");
                return false;
            }

            var mode = fly ? 0 : 1;
            return _moveTo.InvokeFunc(dest, mode, tolerance) != 0UL;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Navex.Move.To failed for dest={dest}, fly={fly}.");
            return false;
        }
    }

    public bool MoveDirect(Vector3 dest, bool fly) => MoveTo(dest, fly, 0f);

    public void Stop()
    {
        try
        {
            if (!IsPluginLoaded())
            {
                return;
            }

            _moveStop.InvokeAction();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Navex.Move.Stop IPC call failed.");
        }
    }

    public Vector3? PointOnFloor(Vector3 pos, bool allowUnlandable = false, float halfExtentXZ = 2f)
    {
        _ = allowUnlandable;
        try
        {
            if (!IsPluginLoaded())
            {
                return null;
            }

            var near = _groundNearestPoint.InvokeFunc(pos, new Vector3(halfExtentXZ, 10f, halfExtentXZ));
            if (near.HasValue)
            {
                return near.Value;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"Navex.Query.Ground.NearestPoint (floor probe) failed for pos={pos}.");
        }

        try
        {
            if (!IsPluginLoaded())
            {
                return null;
            }

            return _resolveWorldXz.InvokeFunc(new Vector2(pos.X, pos.Z));
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"Navex.Query.ResolveWorldXZ failed for pos={pos}.");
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

            return _groundNearestPoint.InvokeFunc(pos, new Vector3(halfExtentXZ, halfExtentY, halfExtentXZ));
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"Navex.Query.Ground.NearestPoint failed for pos={pos}.");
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
