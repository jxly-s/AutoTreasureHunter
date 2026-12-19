using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoTreasureHunter.Services;

public enum WatchdogAction
{
    None,
    Rescue,
    PauseAndNotify,
}

public sealed class WatchdogService
{
    public const int MaxRescueAttempts = 3;

    public const double PathfindingTimeoutSeconds = 90.0;
    public const double InteractionTimeoutSeconds = 15.0;
    public const double RestockAndDecipherTimeoutSeconds = 20.0;
    public const double MailTimeoutSeconds = 60.0;
    public const double CombatTimeoutSeconds = 300.0;
    public const double DoorCutsceneTimeoutSeconds = 75.0;

    private readonly IPluginLog _log;
    private readonly Dictionary<string, double> _stateTimeouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Pathfinding"] = PathfindingTimeoutSeconds,
        ["MoveToSpot"] = PathfindingTimeoutSeconds,
        ["MoveToMoogle"] = PathfindingTimeoutSeconds,
        ["MoveToChest"] = PathfindingTimeoutSeconds,
        ["MoveToDoor"] = PathfindingTimeoutSeconds,
        ["Interaction"] = InteractionTimeoutSeconds,
        ["Dig"] = InteractionTimeoutSeconds,
        ["OpenChest"] = InteractionTimeoutSeconds,
        ["EnterPortal"] = InteractionTimeoutSeconds,
        ["Restock"] = RestockAndDecipherTimeoutSeconds,
        ["Decipher"] = RestockAndDecipherTimeoutSeconds,
        ["SaddlebagRestock"] = RestockAndDecipherTimeoutSeconds,
        ["Mail"] = MailTimeoutSeconds,
        ["MailRestock"] = MailTimeoutSeconds,
        ["Combat"] = CombatTimeoutSeconds,
        ["FieldCombat"] = CombatTimeoutSeconds,
        ["DungeonCombat"] = CombatTimeoutSeconds,
        ["DoorTransition"] = DoorCutsceneTimeoutSeconds,
        ["RouletteSpin"] = DoorCutsceneTimeoutSeconds,
        ["Revive"] = DoorCutsceneTimeoutSeconds,
    };

    private string _currentStateKey = string.Empty;
    private DateTime _stateEnteredAtUtc = DateTime.UtcNow;
    private int _consecutiveRescueAttempts;

    public WatchdogService()
        : this(Svc.Log)
    {
    }

    public WatchdogService(IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
    }

    public string CurrentStateKey => _currentStateKey;

    public int ConsecutiveRescueAttempts => _consecutiveRescueAttempts;

    public TimeSpan CurrentStateElapsed =>
        string.IsNullOrEmpty(_currentStateKey) ? TimeSpan.Zero : DateTime.UtcNow - _stateEnteredAtUtc;

    public void ConfigureStateTimeout(string stateKey, double timeoutSeconds)
    {
        if (!string.IsNullOrWhiteSpace(stateKey) && timeoutSeconds > 0)
        {
            _stateTimeouts[stateKey] = timeoutSeconds;
        }
    }

    public double GetTimeoutForState(string stateKey)
    {
        if (!string.IsNullOrWhiteSpace(stateKey) && _stateTimeouts.TryGetValue(stateKey, out var configured))
        {
            return configured;
        }

        if (string.IsNullOrWhiteSpace(stateKey))
        {
            return PathfindingTimeoutSeconds;
        }

        if (stateKey.Contains("Combat", StringComparison.OrdinalIgnoreCase))
        {
            return CombatTimeoutSeconds;
        }

        if (stateKey.Contains("Mail", StringComparison.OrdinalIgnoreCase))
        {
            return MailTimeoutSeconds;
        }

        if (stateKey.Contains("Door", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Roulette", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Cutscene", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Revive", StringComparison.OrdinalIgnoreCase))
        {
            return DoorCutsceneTimeoutSeconds;
        }

        if (stateKey.Contains("Restock", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Decipher", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Gear", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Repair", StringComparison.OrdinalIgnoreCase))
        {
            return RestockAndDecipherTimeoutSeconds;
        }

        if (stateKey.Contains("Interact", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Dig", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Chest", StringComparison.OrdinalIgnoreCase) ||
            stateKey.Contains("Portal", StringComparison.OrdinalIgnoreCase))
        {
            return InteractionTimeoutSeconds;
        }

        return PathfindingTimeoutSeconds;
    }

    public void OnStateChanged(string stateKey)
    {
        var normalized = stateKey?.Trim() ?? string.Empty;
        if (!string.Equals(_currentStateKey, normalized, StringComparison.Ordinal))
        {
            _currentStateKey = normalized;
            _stateEnteredAtUtc = DateTime.UtcNow;
        }
    }

    public WatchdogAction CheckTimeout(string stateKey)
    {
        var timeoutSeconds = GetTimeoutForState(stateKey);
        return CheckTimeout(stateKey, timeoutSeconds);
    }

    public WatchdogAction CheckTimeout(string stateKey, double timeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(stateKey) || timeoutSeconds <= 0)
        {
            return WatchdogAction.None;
        }

        var normalized = stateKey.Trim();
        if (!string.Equals(_currentStateKey, normalized, StringComparison.Ordinal))
        {
            _currentStateKey = normalized;
            _stateEnteredAtUtc = DateTime.UtcNow;
            return WatchdogAction.None;
        }

        var elapsedSeconds = (DateTime.UtcNow - _stateEnteredAtUtc).TotalSeconds;
        if (elapsedSeconds < timeoutSeconds)
        {
            return WatchdogAction.None;
        }

        // Refresh timer so subsequent ticks do not immediately double-increment during a rescue action.
        _stateEnteredAtUtc = DateTime.UtcNow;
        _consecutiveRescueAttempts++;

        if (_consecutiveRescueAttempts <= MaxRescueAttempts)
        {
            _log.Warning(
                $"Watchdog timeout in state '{normalized}' after {elapsedSeconds:F1}s (limit {timeoutSeconds:F0}s). " +
                $"Triggering Rescue ({_consecutiveRescueAttempts}/{MaxRescueAttempts}).");
            return WatchdogAction.Rescue;
        }

        _log.Error(
            $"Watchdog timeout in state '{normalized}' exceeded MaxRescueAttempts ({MaxRescueAttempts}). " +
            "Pausing session and sending notification.");
        return WatchdogAction.PauseAndNotify;
    }

    public void RecordRescueSuccess()
    {
        if (_consecutiveRescueAttempts > 0)
        {
            _log.Info($"Watchdog rescue succeeded; resetting consecutive rescue counter (was {_consecutiveRescueAttempts}).");
        }

        _consecutiveRescueAttempts = 0;
        _stateEnteredAtUtc = DateTime.UtcNow;
    }

    public void Reset()
    {
        _currentStateKey = string.Empty;
        _consecutiveRescueAttempts = 0;
        _stateEnteredAtUtc = DateTime.UtcNow;
    }
}
