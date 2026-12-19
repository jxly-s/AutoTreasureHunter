using System.Diagnostics;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoTreasureHunter.Services;

public sealed class StatsService
{
    public const int MaxLogCapacity = 300;

    private readonly Lock _syncLock = new();
    private readonly Stopwatch _sessionStopwatch = new();
    private readonly string[] _ringBuffer = new string[MaxLogCapacity];
    private readonly IPluginLog _log;

    private int _ringHead;
    private int _ringCount;
    private int _mapsDug;
    private int _portalsSpawned;
    private int _fullClears;
    private int _wipes;

    public StatsService()
        : this(Svc.Log)
    {
    }

    public StatsService(IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    public int MapsDug
    {
        get
        {
            lock (_syncLock)
            {
                return _mapsDug;
            }
        }
    }

    public int PortalsSpawned
    {
        get
        {
            lock (_syncLock)
            {
                return _portalsSpawned;
            }
        }
    }

    /// <summary>
    /// Portal spawn ratio in [0.0, 1.0].
    /// </summary>
    public double PortalOpenRate
    {
        get
        {
            lock (_syncLock)
            {
                return _mapsDug > 0 ? (double)_portalsSpawned / _mapsDug : 0.0;
            }
        }
    }

    /// <summary>
    /// Portal spawn percentage in [0.0, 100.0].
    /// </summary>
    public double PortalOpenRatePercent => PortalOpenRate * 100.0;

    public int FullClears
    {
        get
        {
            lock (_syncLock)
            {
                return _fullClears;
            }
        }
    }

    public int Wipes
    {
        get
        {
            lock (_syncLock)
            {
                return _wipes;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_syncLock)
            {
                return _sessionStopwatch.IsRunning;
            }
        }
    }

    public TimeSpan TotalElapsed
    {
        get
        {
            lock (_syncLock)
            {
                return _sessionStopwatch.Elapsed;
            }
        }
    }

    public TimeSpan AverageTimePerMap
    {
        get
        {
            lock (_syncLock)
            {
                return _mapsDug > 0
                    ? TimeSpan.FromTicks(_sessionStopwatch.Elapsed.Ticks / _mapsDug)
                    : TimeSpan.Zero;
            }
        }
    }

    public void StartSession()
    {
        lock (_syncLock)
        {
            if (!_sessionStopwatch.IsRunning)
            {
                _sessionStopwatch.Start();
            }
        }

        AddLog("自动挖宝会话已启动。");
    }

    public void StopSession()
    {
        var wasRunning = false;
        lock (_syncLock)
        {
            if (_sessionStopwatch.IsRunning)
            {
                _sessionStopwatch.Stop();
                wasRunning = true;
            }
        }

        if (wasRunning)
        {
            AddLog("自动挖宝会话已停止。");
        }
    }

    public void ResetStats()
    {
        lock (_syncLock)
        {
            var keepRunning = _sessionStopwatch.IsRunning;
            _sessionStopwatch.Reset();
            if (keepRunning)
            {
                _sessionStopwatch.Start();
            }

            _mapsDug = 0;
            _portalsSpawned = 0;
            _fullClears = 0;
            _wipes = 0;
        }

        AddLog("统计数据已重置。");
    }

    public void RecordMapDug()
    {
        int total;
        lock (_syncLock)
        {
            _mapsDug++;
            total = _mapsDug;
        }

        AddLog($"完成挖掘野外宝箱 (累计挖宝: {total})。");
    }

    public void RecordPortalSpawned()
    {
        int portals;
        int maps;
        lock (_syncLock)
        {
            _portalsSpawned++;
            portals = _portalsSpawned;
            maps = _mapsDug;
        }

        var pct = maps > 0 ? (double)portals / maps * 100.0 : 100.0;
        AddLog($"触发传送魔纹! (开门: {portals}/{maps}, 开门率: {pct:F1}%)");
    }

    public void RecordFullClear()
    {
        int clears;
        lock (_syncLock)
        {
            _fullClears++;
            clears = _fullClears;
        }

        AddLog($"达成宝物库最终层通关下底! (累计下底: {clears})");
    }

    public void RecordWipe()
    {
        int wipes;
        lock (_syncLock)
        {
            _wipes++;
            wipes = _wipes;
        }

        AddLog($"记录一次阵亡/团灭退场 (累计阵亡: {wipes})。");
    }

    public void AddLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var entry = $"[{DateTime.Now:HH:mm:ss}] {message.Trim()}";

        lock (_syncLock)
        {
            var writeIndex = (_ringHead + _ringCount) % MaxLogCapacity;
            _ringBuffer[writeIndex] = entry;

            if (_ringCount < MaxLogCapacity)
            {
                _ringCount++;
            }
            else
            {
                _ringHead = (_ringHead + 1) % MaxLogCapacity;
            }
        }

        _log.Info(entry);
    }

    public IReadOnlyList<string> GetLogsSnapshot()
    {
        lock (_syncLock)
        {
            if (_ringCount == 0)
            {
                return [];
            }

            var snapshot = new string[_ringCount];
            for (var i = 0; i < _ringCount; i++)
            {
                snapshot[i] = _ringBuffer[(_ringHead + i) % MaxLogCapacity];
            }

            return snapshot;
        }
    }

    public void ClearLogs()
    {
        lock (_syncLock)
        {
            Array.Clear(_ringBuffer, 0, _ringBuffer.Length);
            _ringHead = 0;
            _ringCount = 0;
        }
    }
}
