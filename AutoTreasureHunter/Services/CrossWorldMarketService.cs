using System.Net.Http;
using System.Text.Json;
using AutoTreasureHunter.Data;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter.Services;

public enum WorldPriceStatus
{
    Unknown,
    Affordable,
    Overpriced,
    TravelFailed,
    VisitedFullLoad,
}

public sealed record WorldInfoEntry(uint WorldId, string WorldName, uint DataCenterId, string DataCenterName);

public sealed class WorldPriceRecord
{
    public uint WorldId { get; init; }

    public string WorldName { get; set; } = string.Empty;

    public int? UniversalisMinPrice { get; set; }

    public int? ObservedLowestPrice { get; set; }

    public int ObservedAffordableCount { get; set; }

    public WorldPriceStatus Status { get; set; } = WorldPriceStatus.Unknown;

    public DateTime UpdatedUtc { get; set; } = DateTime.MinValue;

    public WorldPriceRecord Clone() => new()
    {
        WorldId = WorldId,
        WorldName = WorldName,
        UniversalisMinPrice = UniversalisMinPrice,
        ObservedLowestPrice = ObservedLowestPrice,
        ObservedAffordableCount = ObservedAffordableCount,
        Status = Status,
        UpdatedUtc = UpdatedUtc,
    };
}

public sealed class CrossWorldMarketService : IDisposable
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(7),
    };

    private readonly Configuration _config;
    private readonly IObjectTable _objectTable;
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;

    private readonly Lock _ledgerLock = new();
    private readonly Dictionary<uint, WorldPriceRecord> _ledger = [];
    private List<WorldInfoEntry>? _cachedDcWorlds;
    private uint _cachedDcId;
    private string _cachedDcName = string.Empty;
    private uint _lastUniversalisItemId;
    private uint _ledgerItemId;
    private DateTime _lastUniversalisSuccessUtc = DateTime.MinValue;

    private CancellationTokenSource? _queryCts;
    private Task<bool>? _activeQueryTask;
    private string _lastQuerySummary = string.Empty;

    public CrossWorldMarketService(Configuration config)
        : this(config, Svc.Objects, Svc.Data, Svc.Log)
    {
    }

    public CrossWorldMarketService(
        Configuration config,
        IObjectTable objectTable,
        IDataManager dataManager,
        IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(objectTable);
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(log);

        _config = config;
        _objectTable = objectTable;
        _dataManager = dataManager;
        _log = log;
    }

    public bool IsQueryInProgress => _activeQueryTask is { IsCompleted: false };

    public string LastQuerySummary => _lastQuerySummary;

    public uint LedgerItemId
    {
        get
        {
            lock (_ledgerLock)
            {
                return _ledgerItemId;
            }
        }
    }

    public void EnsureItemScope(uint itemId)
    {
        if (itemId == 0)
        {
            return;
        }

        lock (_ledgerLock)
        {
            if (_ledgerItemId != 0 && _ledgerItemId != itemId)
            {
                _ledger.Clear();
                _lastUniversalisSuccessUtc = DateTime.MinValue;
                _lastUniversalisItemId = 0;
                _lastQuerySummary = string.Empty;
            }

            _ledgerItemId = itemId;
        }
    }

    public void Dispose()
    {
        try
        {
            _queryCts?.Cancel();
            _queryCts?.Dispose();
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public (uint CurrentWorldId, string CurrentWorldName, uint HomeWorldId, string HomeWorldName, string DataCenterName) GetPlayerWorldInfo()
    {
        try
        {
            var player = _objectTable.LocalPlayer;
            if (player == null || !player.IsValid())
            {
                return (0, string.Empty, 0, string.Empty, string.Empty);
            }

            var currentWorldId = player.CurrentWorld.RowId;
            var homeWorldId = player.HomeWorld.RowId;
            var worldSheet = _dataManager.GetExcelSheet<World>();
            var currentName = string.Empty;
            var homeName = string.Empty;
            var dcName = string.Empty;

            if (worldSheet != null)
            {
                if (worldSheet.TryGetRow(currentWorldId, out var cw))
                {
                    currentName = cw.Name.ToString();
                    if (cw.DataCenter.RowId != 0 && cw.DataCenter.IsValid)
                    {
                        dcName = cw.DataCenter.Value.Name.ToString();
                    }
                }

                if (worldSheet.TryGetRow(homeWorldId, out var hw))
                {
                    homeName = hw.Name.ToString();
                    if (string.IsNullOrEmpty(dcName) && hw.DataCenter.RowId != 0 && hw.DataCenter.IsValid)
                    {
                        dcName = hw.DataCenter.Value.Name.ToString();
                    }
                }
            }

            return (currentWorldId, currentName, homeWorldId, homeName, dcName);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "GetPlayerWorldInfo failed.");
            return (0, string.Empty, 0, string.Empty, string.Empty);
        }
    }

    public bool IsOnHomeWorld()
    {
        var (currentId, _, homeId, _, _) = GetPlayerWorldInfo();
        return homeId == 0 || currentId == 0 || currentId == homeId;
    }

    public IReadOnlyList<WorldInfoEntry> GetSameDataCenterWorlds()
    {
        try
        {
            var player = _objectTable.LocalPlayer;
            if (player == null || !player.IsValid())
            {
                return _cachedDcWorlds ?? [];
            }

            var homeWorldId = player.HomeWorld.RowId;
            var worldSheet = _dataManager.GetExcelSheet<World>();
            if (worldSheet == null || !worldSheet.TryGetRow(homeWorldId, out var homeWorld))
            {
                return _cachedDcWorlds ?? [];
            }

            var dcId = homeWorld.DataCenter.RowId;
            if (dcId == 0)
            {
                return [];
            }

            if (_cachedDcWorlds != null && _cachedDcId == dcId && _cachedDcWorlds.Count > 0)
            {
                return _cachedDcWorlds;
            }

            var dcName = homeWorld.DataCenter.IsValid ? homeWorld.DataCenter.Value.Name.ToString() : string.Empty;
            var list = new List<WorldInfoEntry>();

            foreach (var row in worldSheet)
            {
                if (row.RowId == 0 || !row.IsPublic || row.DataCenter.RowId != dcId)
                {
                    continue;
                }

                var name = row.Name.ToString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                list.Add(new WorldInfoEntry(row.RowId, name, dcId, dcName));
            }

            list.Sort((a, b) => a.WorldId.CompareTo(b.WorldId));
            _cachedDcWorlds = list;
            _cachedDcId = dcId;
            _cachedDcName = dcName;
            return list;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "GetSameDataCenterWorlds failed.");
            return [];
        }
    }

    public bool ShouldRefreshUniversalis(uint itemId)
    {
        if (!_config.EnableUniversalisPreCheck || itemId == 0)
        {
            return false;
        }

        if (_lastUniversalisItemId != itemId)
        {
            return true;
        }

        var maxAgeSec = _config.VisitedWorldCacheExpireMinutes > 0
            ? Math.Min(_config.VisitedWorldCacheExpireMinutes * 60.0, 300.0)
            : 180.0;
        return (DateTime.UtcNow - _lastUniversalisSuccessUtc).TotalSeconds >= maxAgeSec;
    }

    public void BeginUniversalisQuery(uint itemId)
    {
        if (itemId == 0)
        {
            return;
        }

        EnsureItemScope(itemId);

        var dcWorlds = GetSameDataCenterWorlds();
        var dcName = !string.IsNullOrWhiteSpace(_cachedDcName)
            ? _cachedDcName
            : GetPlayerWorldInfo().DataCenterName;

        if (string.IsNullOrWhiteSpace(dcName) || dcWorlds.Count == 0)
        {
            _lastQuerySummary = "未获取到当前大区名称，降级为本大区顺序轮询。";
            _activeQueryTask = Task.FromResult(false);
            return;
        }

        try
        {
            _queryCts?.Cancel();
            _queryCts?.Dispose();
        }
        catch
        {
            // Ignore cancel errors.
        }

        _queryCts = new CancellationTokenSource();
        var token = _queryCts.Token;
        var worldLookup = dcWorlds.ToDictionary(w => w.WorldId, w => w.WorldName);
        var url = $"https://universalis.app/api/v2/{Uri.EscapeDataString(dcName)}/{itemId}?listings=150&hq=false";

        _activeQueryTask = Task.Run(async () =>
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                var asmVer = typeof(Plugin).Assembly.GetName().Version;
                var ua = asmVer != null ? $"AutoTreasureHunter/{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}" : "AutoTreasureHunter";
                req.Headers.TryAddWithoutValidation("User-Agent", ua);
                using var resp = await SharedHttpClient.SendAsync(req, token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _lastQuerySummary = $"Universalis 返回 HTTP {(int)resp.StatusCode}，降级为顺序轮询。";
                    return false;
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);

                var minByWorld = new Dictionary<uint, int>();
                if (doc.RootElement.TryGetProperty("listings", out var listingsEl) && listingsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var listing in listingsEl.EnumerateArray())
                    {
                        if (!listing.TryGetProperty("worldID", out var widEl) || !widEl.TryGetUInt32(out var worldId))
                        {
                            continue;
                        }

                        if (!worldLookup.ContainsKey(worldId))
                        {
                            continue;
                        }

                        if (!listing.TryGetProperty("pricePerUnit", out var priceEl) || !priceEl.TryGetInt32(out var price) || price <= 0)
                        {
                            continue;
                        }

                        if (!minByWorld.TryGetValue(worldId, out var existing) || price < existing)
                        {
                            minByWorld[worldId] = price;
                        }
                    }
                }

                lock (_ledgerLock)
                {
                    // Reset stale Universalis estimates while keeping live observed records intact.
                    foreach (var rec in _ledger.Values)
                    {
                        rec.UniversalisMinPrice = null;
                    }

                    foreach (var (worldId, worldName) in worldLookup)
                    {
                        if (!_ledger.TryGetValue(worldId, out var rec))
                        {
                            rec = new WorldPriceRecord { WorldId = worldId, WorldName = worldName };
                            _ledger[worldId] = rec;
                        }

                        rec.WorldName = worldName;
                        if (minByWorld.TryGetValue(worldId, out var minPrice))
                        {
                            rec.UniversalisMinPrice = minPrice;
                        }
                    }
                }

                _lastUniversalisItemId = itemId;
                _lastUniversalisSuccessUtc = DateTime.UtcNow;
                _lastQuerySummary = minByWorld.Count > 0
                    ? $"Universalis 已获取 {minByWorld.Count} 个服实时参考价。"
                    : "Universalis 当前无挂单数据，降级为顺序轮询。";
                return minByWorld.Count > 0;
            }
            catch (Exception ex)
            {
                _log.Warning(ex, $"Universalis query failed for url={url}");
                _lastQuerySummary = $"Universalis 查价失败（{ex.GetType().Name}），自动降级为顺序轮询。";
                return false;
            }
        }, token);
    }

    public bool TryConsumeQueryResult(out bool succeeded, out string summary)
    {
        succeeded = false;
        summary = _lastQuerySummary;

        if (_activeQueryTask == null || !_activeQueryTask.IsCompleted)
        {
            return false;
        }

        succeeded = _activeQueryTask.Status == TaskStatus.RanToCompletion && _activeQueryTask.Result;
        summary = _lastQuerySummary;
        _activeQueryTask = null;
        return true;
    }

    public void RecordLiveObservation(uint worldId, string worldName, int lowestPrice, int affordableCount, int maxUnitPrice)
    {
        if (worldId == 0)
        {
            return;
        }

        lock (_ledgerLock)
        {
            var rec = GetOrCreateUnlocked(worldId, worldName);
            rec.ObservedLowestPrice = lowestPrice > 0 ? lowestPrice : null;
            rec.ObservedAffordableCount = Math.Max(0, affordableCount);
            rec.UpdatedUtc = DateTime.UtcNow;
            rec.Status = maxUnitPrice > 0 && lowestPrice > maxUnitPrice
                ? WorldPriceStatus.Overpriced
                : WorldPriceStatus.Affordable;
        }
    }

    public void RecordTravelFailed(uint worldId, string worldName)
    {
        if (worldId == 0)
        {
            return;
        }

        lock (_ledgerLock)
        {
            var rec = GetOrCreateUnlocked(worldId, worldName);
            rec.Status = WorldPriceStatus.TravelFailed;
            rec.UpdatedUtc = DateTime.UtcNow;
        }
    }

    public void RecordSoldOut(uint worldId, string worldName)
    {
        if (worldId == 0)
        {
            return;
        }

        lock (_ledgerLock)
        {
            var rec = GetOrCreateUnlocked(worldId, worldName);
            rec.ObservedLowestPrice = null;
            rec.ObservedAffordableCount = 0;
            rec.Status = WorldPriceStatus.Overpriced;
            rec.UpdatedUtc = DateTime.UtcNow;
        }
    }

    public string OnFullLoadCompleted(
        uint currentWorldId,
        string currentWorldName,
        int remainingLowestPrice,
        int remainingAffordableCount,
        int maxUnitPrice)
    {
        if (_config.CrossWorldFullLoadPolicy == CrossWorldFullLoadHistoryPolicy.ClearAll)
        {
            ClearLedger();
            return "按策略买满 3 张后已自动清空全部已访问服务器记录。";
        }

        if (currentWorldId == 0)
        {
            return string.Empty;
        }

        lock (_ledgerLock)
        {
            var rec = GetOrCreateUnlocked(currentWorldId, currentWorldName);
            rec.ObservedLowestPrice = remainingLowestPrice > 0 ? remainingLowestPrice : null;
            rec.ObservedAffordableCount = Math.Max(0, remainingAffordableCount);
            rec.UpdatedUtc = DateTime.UtcNow;

            var isStillAffordable = remainingLowestPrice > 0 && (maxUnitPrice <= 0 || remainingLowestPrice <= maxUnitPrice);
            if (_config.CrossWorldFullLoadPolicy == CrossWorldFullLoadHistoryPolicy.MarkVisitedContinueNext)
            {
                rec.Status = isStillAffordable ? WorldPriceStatus.VisitedFullLoad : WorldPriceStatus.Overpriced;
                return $"已标记 [{currentWorldName}] 为已访问（剩余最低 {(remainingLowestPrice > 0 ? $"{remainingLowestPrice:N0}" : "未知")}），下次将前往下一未访问服务器。";
            }

            rec.Status = isStillAffordable ? WorldPriceStatus.Affordable : WorldPriceStatus.Overpriced;
            return isStillAffordable
                ? $"[{currentWorldName}] 仍有低价宝图（剩余最低 {remainingLowestPrice:N0}，{remainingAffordableCount} 张），下次继续优先本服。"
                : $"[{currentWorldName}] 剩余最低价已超上限（{remainingLowestPrice:N0}），下次自动跳过并换服。";
        }
    }

    public void OnSessionStopped()
    {
        if (_config.CrossWorldStopPolicy == CrossWorldStopHistoryPolicy.ClearOnStop)
        {
            ClearLedger();
        }
    }

    public bool IsWorldSkipped(uint worldId, out WorldPriceRecord? record)
    {
        record = null;
        if (worldId == 0)
        {
            return false;
        }

        if (_config.ExcludedCrossWorldIds.Contains(worldId))
        {
            return true;
        }

        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();
            if (!_ledger.TryGetValue(worldId, out var rec))
            {
                return false;
            }

            record = rec.Clone();
            return rec.Status is WorldPriceStatus.Overpriced or WorldPriceStatus.TravelFailed or WorldPriceStatus.VisitedFullLoad;
        }
    }

    public bool ShouldStayOnCurrentWorld(uint currentWorldId, int maxUnitPrice)
    {
        if (currentWorldId == 0 || maxUnitPrice <= 0)
        {
            return true;
        }

        if (IsWorldSkipped(currentWorldId, out var currentRec))
        {
            return false;
        }

        if (!_config.EnableUniversalisPreCheck)
        {
            return true;
        }

        // If user chose KeepPreferCurrentWorld and live observation says current world is still affordable, stay!
        if (_config.CrossWorldFullLoadPolicy == CrossWorldFullLoadHistoryPolicy.KeepPreferCurrentWorld &&
            currentRec != null &&
            currentRec.Status == WorldPriceStatus.Affordable &&
            currentRec.ObservedLowestPrice.HasValue &&
            currentRec.ObservedLowestPrice.Value <= maxUnitPrice)
        {
            return true;
        }

        // Otherwise compare Universalis estimate: if another unskipped world is strictly cheaper and affordable, go there.
        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();
            if (currentRec?.UniversalisMinPrice is int curUni && curUni <= maxUnitPrice)
            {
                var hasCheaper = false;
                foreach (var w in GetSameDataCenterWorlds())
                {
                    if (w.WorldId == currentWorldId || _config.ExcludedCrossWorldIds.Contains(w.WorldId))
                    {
                        continue;
                    }

                    if (_ledger.TryGetValue(w.WorldId, out var other) &&
                        other.Status is not (WorldPriceStatus.Overpriced or WorldPriceStatus.TravelFailed or WorldPriceStatus.VisitedFullLoad) &&
                        other.UniversalisMinPrice is int otherUni &&
                        otherUni < curUni)
                    {
                        hasCheaper = true;
                        break;
                    }
                }

                return !hasCheaper;
            }

            return currentRec?.UniversalisMinPrice == null;
        }
    }

    public bool SelectNextCandidateWorld(
        uint currentWorldId,
        int maxUnitPrice,
        out uint nextWorldId,
        out string nextWorldName,
        out string reason)
    {
        nextWorldId = 0;
        nextWorldName = string.Empty;
        reason = string.Empty;

        var dcWorlds = GetSameDataCenterWorlds();
        if (dcWorlds.Count == 0)
        {
            reason = "未读取到同大区服务器列表。";
            return false;
        }

        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();

            var affordableByUni = new List<(WorldInfoEntry World, int Price)>();
            var unknownWorlds = new List<WorldInfoEntry>();

            foreach (var w in dcWorlds)
            {
                if (w.WorldId == currentWorldId || _config.ExcludedCrossWorldIds.Contains(w.WorldId))
                {
                    continue;
                }

                if (_ledger.TryGetValue(w.WorldId, out var rec))
                {
                    if (rec.Status is WorldPriceStatus.Overpriced or WorldPriceStatus.TravelFailed or WorldPriceStatus.VisitedFullLoad)
                    {
                        continue;
                    }

                    if (rec.Status == WorldPriceStatus.Affordable &&
                        rec.ObservedLowestPrice.HasValue &&
                        (maxUnitPrice <= 0 || rec.ObservedLowestPrice.Value <= maxUnitPrice))
                    {
                        affordableByUni.Add((w, rec.ObservedLowestPrice.Value));
                        continue;
                    }

                    if (rec.UniversalisMinPrice is int uniPrice)
                    {
                        if (maxUnitPrice <= 0 || uniPrice <= maxUnitPrice)
                        {
                            affordableByUni.Add((w, uniPrice));
                        }
                        else if (!_config.EnableUniversalisPreCheck)
                        {
                            unknownWorlds.Add(w);
                        }

                        // When Universalis reports strictly overpriced, skip it unless no other worlds exist.
                        continue;
                    }
                }

                unknownWorlds.Add(w);
            }

            if (affordableByUni.Count > 0)
            {
                affordableByUni.Sort((a, b) => a.Price.CompareTo(b.Price));
                var best = affordableByUni[0];
                nextWorldId = best.World.WorldId;
                nextWorldName = best.World.WorldName;
                reason = $"参考最低价 {best.Price:N0} 金币";
                return true;
            }

            if (unknownWorlds.Count > 0)
            {
                var next = unknownWorlds[0];
                nextWorldId = next.WorldId;
                nextWorldName = next.WorldName;
                reason = "顺序轮询未查价服务器";
                return true;
            }

            reason = "同大区全部可用服务器均已超上限或跳过。";
            return false;
        }
    }

    public void ClearLedger()
    {
        lock (_ledgerLock)
        {
            _ledger.Clear();
            _ledgerItemId = 0;
            _lastUniversalisSuccessUtc = DateTime.MinValue;
            _lastUniversalisItemId = 0;
            _lastQuerySummary = string.Empty;
        }
    }

    public IReadOnlyList<WorldPriceRecord> GetLedgerSnapshot()
    {
        var dcWorlds = GetSameDataCenterWorlds();
        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();
            var result = new List<WorldPriceRecord>(dcWorlds.Count);
            foreach (var w in dcWorlds)
            {
                if (_ledger.TryGetValue(w.WorldId, out var rec))
                {
                    result.Add(rec.Clone());
                }
                else
                {
                    result.Add(new WorldPriceRecord
                    {
                        WorldId = w.WorldId,
                        WorldName = w.WorldName,
                        Status = WorldPriceStatus.Unknown,
                    });
                }
            }

            return result;
        }
    }

    private WorldPriceRecord GetOrCreateUnlocked(uint worldId, string worldName)
    {
        if (!_ledger.TryGetValue(worldId, out var rec))
        {
            rec = new WorldPriceRecord { WorldId = worldId, WorldName = worldName };
            _ledger[worldId] = rec;
        }
        else if (!string.IsNullOrWhiteSpace(worldName))
        {
            rec.WorldName = worldName;
        }

        return rec;
    }

    private void PruneExpiredUnlocked()
    {
        var expireMinutes = _config.VisitedWorldCacheExpireMinutes;
        if (expireMinutes <= 0)
        {
            return;
        }

        var cutoff = DateTime.UtcNow.AddMinutes(-expireMinutes);
        foreach (var rec in _ledger.Values)
        {
            if (rec.Status != WorldPriceStatus.Unknown &&
                rec.UpdatedUtc != DateTime.MinValue &&
                rec.UpdatedUtc < cutoff)
            {
                rec.Status = WorldPriceStatus.Unknown;
                rec.ObservedLowestPrice = null;
                rec.ObservedAffordableCount = 0;
            }
        }
    }
}
