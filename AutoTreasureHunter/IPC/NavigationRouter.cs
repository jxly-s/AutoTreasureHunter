using System.Numerics;
using AutoTreasureHunter.Data;

namespace AutoTreasureHunter.IPC;

public sealed class NavigationRouter
{
    private readonly Configuration _config;
    private readonly VnavmeshIpc _vnavmesh;
    private readonly NavexIpc _navex;

    public NavigationRouter(Configuration config, VnavmeshIpc vnavmesh, NavexIpc navex)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(vnavmesh);
        ArgumentNullException.ThrowIfNull(navex);

        _config = config;
        _vnavmesh = vnavmesh;
        _navex = navex;
    }

    public VnavmeshIpc Vnavmesh => _vnavmesh;

    public NavexIpc Navex => _navex;

    public bool UseNavex => _config.NavBackend switch
    {
        NavBackendKind.Navex => true,
        NavBackendKind.Vnavmesh => false,
        _ => !_vnavmesh.IsAvailable() && _navex.IsAvailable(),
    };

    public string ActiveBackendName => UseNavex ? NavexIpc.PluginInternalName : VnavmeshIpc.PluginInternalName;

    public bool IsAvailable() => UseNavex ? _navex.IsAvailable() : _vnavmesh.IsAvailable();

    public bool IsReady() => UseNavex ? _navex.IsReady() : _vnavmesh.IsReady();

    public float BuildProgress() => UseNavex ? _navex.BuildProgress() : _vnavmesh.BuildProgress();

    public bool IsRunning() => UseNavex ? _navex.IsRunning() : _vnavmesh.IsRunning();

    public bool IsPathfinding() => UseNavex ? _navex.IsPathfinding() : _vnavmesh.IsPathfinding();

    public bool IsMovingOrPathfinding() => UseNavex ? _navex.IsMovingOrPathfinding() : _vnavmesh.IsMovingOrPathfinding();

    public bool MoveTo(Vector3 dest, bool fly, float tolerance = 0f) =>
        UseNavex ? _navex.MoveTo(dest, fly, tolerance) : _vnavmesh.MoveTo(dest, fly);

    public bool MoveDirect(Vector3 dest, bool fly, float tolerance = 2.5f)
    {
        if (UseNavex)
        {
            if (_vnavmesh.IsAvailable())
            {
                return _vnavmesh.MoveDirect(dest, fly);
            }

            return _navex.MoveDirect(dest, fly, MathF.Max(2.5f, tolerance));
        }

        return _vnavmesh.MoveDirect(dest, fly);
    }

    public void Stop()
    {
        _vnavmesh.Stop();
        _navex.Stop();
    }

    public Vector3? PointOnFloor(Vector3 pos, bool allowUnlandable = false, float halfExtent = 5f) =>
        UseNavex
            ? _navex.PointOnFloor(pos, allowUnlandable, halfExtent)
            : _vnavmesh.PointOnFloor(pos, allowUnlandable, halfExtent);
}
