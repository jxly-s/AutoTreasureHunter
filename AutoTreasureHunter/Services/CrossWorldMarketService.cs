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

    public string DataCenterName { get; set; } = string.Empty;

    public int? UniversalisMinPrice { get; set; }

    public int? ObservedLowestPrice { get; set; }

    public int ObservedAffordableCount { get; set; }

    public WorldPriceStatus Status { get; set; } = WorldPriceStatus.Unknown;

    public DateTime UpdatedUtc { get; set; } = DateTime.MinValue;

    public WorldPriceRecord Clone() => new()
    {
        WorldId = WorldId,
        WorldName = WorldName,
        DataCenterName = DataCenterName,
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

    private static readonly WorldInfoEntry[] KnownCnWorlds =
    [
        // 陆行鸟 (8)
        new(1042, "拉诺西亚", 1, "陆行鸟"),
        new(1044, "幻影群岛", 1, "陆行鸟"),
        new(1060, "萌芽池", 1, "陆行鸟"),
        new(1081, "神意之地", 1, "陆行鸟"),
        new(1167, "红玉海", 1, "陆行鸟"),
        new(1173, "宇宙和音", 1, "陆行鸟"),
        new(1174, "沃仙曦染", 1, "陆行鸟"),
        new(1175, "晨曦王座", 1, "陆行鸟"),

        // 莫古力 (8)
        new(1076, "白金幻象", 2, "莫古力"),
        new(1113, "旅人栈桥", 2, "莫古力"),
        new(1121, "拂晓之间", 2, "莫古力"),
        new(1166, "龙巢神殿", 2, "莫古力"),
        new(1170, "潮风亭", 2, "莫古力"),
        new(1171, "神拳痕", 2, "莫古力"),
        new(1172, "白银乡", 2, "莫古力"),
        new(1176, "梦羽宝境", 2, "莫古力"),

        // 猫小胖 (7)
        new(1043, "紫水栈桥", 3, "猫小胖"),
        new(1045, "摩杜纳", 3, "猫小胖"),
        new(1106, "静语庄园", 3, "猫小胖"),
        new(1169, "延夏", 3, "猫小胖"),
        new(1177, "海猫茶屋", 3, "猫小胖"),
        new(1178, "柔风海湾", 3, "猫小胖"),
        new(1179, "琥珀原", 3, "猫小胖"),

        // 豆豆柴 (5)
        new(1180, "太阳海岸", 4, "豆豆柴"),
        new(1183, "银泪湖", 4, "豆豆柴"),
        new(1186, "伊修加德", 4, "豆豆柴"),
        new(1192, "水晶塔", 4, "豆豆柴"),
        new(1201, "红茶川", 4, "豆豆柴"),
    ];

    private static readonly Dictionary<uint, WorldInfoEntry> KnownCnWorldsById =
        KnownCnWorlds.ToDictionary(static w => w.WorldId);

    private readonly Configuration _config;
    private readonly IObjectTable _objectTable;
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;

    private readonly Lock _ledgerLock = new();
    private readonly Dictionary<uint, WorldPriceRecord> _ledger = [];
    private List<WorldInfoEntry>? _cachedCrossWorlds;
    private uint _cachedHomeWorldId;
    private bool _cachedIsCnRegion;
    private uint _cachedHomeRegion;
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

            if (KnownCnWorldsById.TryGetValue(currentWorldId, out var knownCur))
            {
                if (string.IsNullOrWhiteSpace(currentName))
                {
                    currentName = knownCur.WorldName;
                }

                dcName = knownCur.DataCenterName;
            }
            else if (KnownCnWorldsById.TryGetValue(homeWorldId, out var knownHome))
            {
                if (string.IsNullOrWhiteSpace(dcName) || !IsKnownCnDcName(dcName))
                {
                    dcName = knownHome.DataCenterName;
                }
            }

            if (string.IsNullOrWhiteSpace(homeName) && KnownCnWorldsById.TryGetValue(homeWorldId, out var khFallback))
            {
                homeName = khFallback.WorldName;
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

    public IReadOnlyList<WorldInfoEntry> GetAllCrossWorlds() => GetSameDataCenterWorlds();

    public IReadOnlyList<WorldInfoEntry> GetSameDataCenterWorlds()
    {
        try
        {
            var worldSheet = _dataManager.GetExcelSheet<World>();
            var player = _objectTable.LocalPlayer;
            var homeWorldId = player != null && player.IsValid() ? player.HomeWorld.RowId : 0u;

            uint homeDcId = 0;
            uint homeRegion = 0;
            var homeDcName = string.Empty;

            if (homeWorldId != 0 && worldSheet != null && worldSheet.TryGetRow(homeWorldId, out var homeWorld))
            {
                homeDcId = homeWorld.DataCenter.RowId;
                if (homeDcId != 0 && homeWorld.DataCenter.IsValid)
                {
                    homeRegion = homeWorld.DataCenter.Value.Region.RowId;
                    homeDcName = homeWorld.DataCenter.Value.Name.ToString();
                }
            }

            if (KnownCnWorldsById.TryGetValue(homeWorldId, out var knownHome))
            {
                homeDcName = knownHome.DataCenterName;
            }

            var isCnBySheet = worldSheet != null &&
                              worldSheet.TryGetRow(1060, out var probeRow) &&
                              string.Equals(probeRow.Name.ToString(), "萌芽池", StringComparison.Ordinal);

            var isCnRegion = homeRegion == 5 ||
                             KnownCnWorldsById.ContainsKey(homeWorldId) ||
                             IsKnownCnDcName(homeDcName) ||
                             (homeWorldId == 0 && isCnBySheet);

            if (!isCnRegion && homeWorldId == 0)
            {
                return _cachedCrossWorlds ?? [];
            }

            if (_cachedCrossWorlds is { Count: > 0 } &&
                _cachedHomeWorldId == homeWorldId &&
                _cachedIsCnRegion == isCnRegion)
            {
                return _cachedCrossWorlds;
            }

            var list = new List<WorldInfoEntry>();
            if (isCnRegion)
            {
                var byId = new Dictionary<uint, WorldInfoEntry>(KnownCnWorlds.Length + 8);
                foreach (var known in KnownCnWorlds)
                {
                    var resolvedName = known.WorldName;
                    var resolvedDcId = known.DataCenterId;
                    if (worldSheet != null && worldSheet.TryGetRow(known.WorldId, out var sheetRow))
                    {
                        var sheetName = sheetRow.Name.ToString();
                        if (!string.IsNullOrWhiteSpace(sheetName))
                        {
                            resolvedName = sheetName;
                        }

                        if (sheetRow.DataCenter.RowId != 0)
                        {
                            resolvedDcId = sheetRow.DataCenter.RowId;
                        }
                    }

                    byId[known.WorldId] = new WorldInfoEntry(known.WorldId, resolvedName, resolvedDcId, known.DataCenterName);
                }

                if (homeWorldId != 0 && worldSheet != null)
                {
                    foreach (var row in worldSheet)
                    {
                        if (row.RowId == 0 || byId.ContainsKey(row.RowId) || row.DataCenter.RowId == 0 || !row.DataCenter.IsValid)
                        {
                            continue;
                        }

                        var sameCnScope = homeRegion != 0
                            ? row.DataCenter.Value.Region.RowId == homeRegion
                            : (homeDcId != 0 && row.DataCenter.RowId == homeDcId);
                        if (!sameCnScope)
                        {
                            continue;
                        }

                        var name = row.Name.ToString();
                        var rowDcName = row.DataCenter.Value.Name.ToString();
                        if (!IsLikelyPlayableCnWorldRow(in row, name, rowDcName))
                        {
                            continue;
                        }

                        byId[row.RowId] = new WorldInfoEntry(row.RowId, name, row.DataCenter.RowId, rowDcName);
                    }
                }

                list.AddRange(byId.Values);
            }
            else if (worldSheet != null && (homeRegion != 0 || homeDcId != 0))
            {
                foreach (var row in worldSheet)
                {
                    if (row.RowId == 0 || !row.IsPublic || row.DataCenter.RowId == 0 || !row.DataCenter.IsValid)
                    {
                        continue;
                    }

                    var sameRegion = homeRegion != 0
                        ? row.DataCenter.Value.Region.RowId == homeRegion
                        : row.DataCenter.RowId == homeDcId;
                    if (!sameRegion)
                    {
                        continue;
                    }

                    var name = row.Name.ToString();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var rowDcName = row.DataCenter.Value.Name.ToString();
                    list.Add(new WorldInfoEntry(row.RowId, name, row.DataCenter.RowId, rowDcName));
                }
            }

            if (list.Count == 0)
            {
                return [];
            }

            list.Sort((a, b) =>
            {
                var aIsHomeDc = !string.IsNullOrEmpty(homeDcName) &&
                                string.Equals(a.DataCenterName, homeDcName, StringComparison.Ordinal);
                var bIsHomeDc = !string.IsNullOrEmpty(homeDcName) &&
                                string.Equals(b.DataCenterName, homeDcName, StringComparison.Ordinal);
                if (aIsHomeDc != bIsHomeDc)
                {
                    return aIsHomeDc ? -1 : 1;
                }

                if (isCnRegion)
                {
                    var orderCmp = GetCnDcOrder(a.DataCenterName).CompareTo(GetCnDcOrder(b.DataCenterName));
                    if (orderCmp != 0)
                    {
                        return orderCmp;
                    }
                }

                var dcCmp = string.Compare(a.DataCenterName, b.DataCenterName, StringComparison.Ordinal);
                if (dcCmp != 0)
                {
                    return dcCmp;
                }

                return a.WorldId.CompareTo(b.WorldId);
            });

            _cachedCrossWorlds = list;
            _cachedHomeWorldId = homeWorldId;
            _cachedIsCnRegion = isCnRegion;
            _cachedHomeRegion = isCnRegion ? 5u : homeRegion;
            _cachedDcName = homeDcName;
            return list;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "GetSameDataCenterWorlds failed.");
            return [];
        }
    }

    private static bool IsKnownCnDcName(string dcName) =>
        dcName is "陆行鸟" or "莫古力" or "猫小胖" or "豆豆柴";

    private static int GetCnDcOrder(string dcName) => dcName switch
    {
        "陆行鸟" => 1,
        "莫古力" => 2,
        "猫小胖" => 3,
        "豆豆柴" => 4,
        _ => 99,
    };

    private static bool IsLikelyPlayableCnWorldRow(in World row, string worldName, string dcName)
    {
        if (row.RowId is < 1000 or >= 2500 || string.IsNullOrWhiteSpace(worldName))
        {
            return false;
        }

        if (IsKnownCnDcName(dcName))
        {
            return true;
        }

        foreach (var ch in worldName)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
            {
                return !worldName.Contains("测试", StringComparison.Ordinal) &&
                       !worldName.Contains("开发", StringComparison.Ordinal);
            }
        }

        return false;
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

        var allWorlds = GetAllCrossWorlds();
        var dcName = !string.IsNullOrWhiteSpace(_cachedDcName)
            ? _cachedDcName
            : GetPlayerWorldInfo().DataCenterName;

        string queryScope;
        if (_cachedIsCnRegion || allWorlds.Any(static w => KnownCnWorldsById.ContainsKey(w.WorldId)))
        {
            queryScope = "China";
        }
        else
        {
            queryScope = _cachedHomeRegion switch
            {
                1 => "Japan",
                2 => "North-America",
                3 => "Europe",
                4 => "Oceania",
                5 => "China",
                _ => dcName,
            };
        }

        if (string.IsNullOrWhiteSpace(queryScope) || allWorlds.Count == 0)
        {
            _lastQuerySummary = "未获取到跨服区域信息，降级为全区顺序轮询。";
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
        var worldLookup = allWorlds.ToDictionary(static w => w.WorldId);
        var url = $"https://universalis.app/api/v2/{Uri.EscapeDataString(queryScope)}/{itemId}?listings=500&hq=false";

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

                    foreach (var (worldId, worldInfo) in worldLookup)
                    {
                        if (!_ledger.TryGetValue(worldId, out var rec))
                        {
                            rec = new WorldPriceRecord
                            {
                                WorldId = worldId,
                                WorldName = worldInfo.WorldName,
                                DataCenterName = worldInfo.DataCenterName,
                            };
                            _ledger[worldId] = rec;
                        }

                        rec.WorldName = worldInfo.WorldName;
                        rec.DataCenterName = worldInfo.DataCenterName;
                        if (minByWorld.TryGetValue(worldId, out var minPrice))
                        {
                            rec.UniversalisMinPrice = minPrice;
                        }
                    }
                }

                _lastUniversalisItemId = itemId;
                _lastUniversalisSuccessUtc = DateTime.UtcNow;
                _lastQuerySummary = minByWorld.Count > 0
                    ? $"Universalis 全区查价：已获取 {minByWorld.Count}/{worldLookup.Count} 个服实时参考价。"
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
        var allWorlds = GetAllCrossWorlds();
        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();
            if (currentRec?.UniversalisMinPrice is int curUni && curUni <= maxUnitPrice)
            {
                var hasCheaper = false;
                foreach (var w in allWorlds)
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

        var allWorlds = GetAllCrossWorlds();
        if (allWorlds.Count == 0)
        {
            reason = "未读取到全区跨服服务器列表。";
            return false;
        }

        var currentDcName = allWorlds.FirstOrDefault(w => w.WorldId == currentWorldId)?.DataCenterName
                            ?? GetPlayerWorldInfo().DataCenterName;

        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();

            var affordableByUni = new List<(WorldInfoEntry World, int Price)>();
            var unknownWorlds = new List<WorldInfoEntry>();

            foreach (var w in allWorlds)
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
                affordableByUni.Sort((a, b) =>
                {
                    var priceCmp = a.Price.CompareTo(b.Price);
                    if (priceCmp != 0)
                    {
                        return priceCmp;
                    }

                    var aSameDc = !string.IsNullOrEmpty(currentDcName) &&
                                  string.Equals(a.World.DataCenterName, currentDcName, StringComparison.Ordinal);
                    var bSameDc = !string.IsNullOrEmpty(currentDcName) &&
                                  string.Equals(b.World.DataCenterName, currentDcName, StringComparison.Ordinal);
                    if (aSameDc != bSameDc)
                    {
                        return aSameDc ? -1 : 1;
                    }

                    return a.World.WorldId.CompareTo(b.World.WorldId);
                });
                var best = affordableByUni[0];
                nextWorldId = best.World.WorldId;
                nextWorldName = best.World.WorldName;
                reason = string.IsNullOrWhiteSpace(best.World.DataCenterName)
                    ? $"参考最低价 {best.Price:N0} 金币"
                    : $"{best.World.DataCenterName} · 参考最低价 {best.Price:N0} 金币";
                return true;
            }

            if (unknownWorlds.Count > 0)
            {
                unknownWorlds.Sort((a, b) =>
                {
                    var aSameDc = !string.IsNullOrEmpty(currentDcName) &&
                                  string.Equals(a.DataCenterName, currentDcName, StringComparison.Ordinal);
                    var bSameDc = !string.IsNullOrEmpty(currentDcName) &&
                                  string.Equals(b.DataCenterName, currentDcName, StringComparison.Ordinal);
                    if (aSameDc != bSameDc)
                    {
                        return aSameDc ? -1 : 1;
                    }

                    if (_cachedIsCnRegion)
                    {
                        var orderCmp = GetCnDcOrder(a.DataCenterName).CompareTo(GetCnDcOrder(b.DataCenterName));
                        if (orderCmp != 0)
                        {
                            return orderCmp;
                        }
                    }

                    var dcCmp = string.Compare(a.DataCenterName, b.DataCenterName, StringComparison.Ordinal);
                    if (dcCmp != 0)
                    {
                        return dcCmp;
                    }

                    return a.WorldId.CompareTo(b.WorldId);
                });
                var next = unknownWorlds[0];
                nextWorldId = next.WorldId;
                nextWorldName = next.WorldName;
                reason = string.IsNullOrWhiteSpace(next.DataCenterName)
                    ? "顺序轮询未查价服务器"
                    : $"{next.DataCenterName} · 顺序轮询未查价服务器";
                return true;
            }

            reason = "全区全部可用服务器均已超上限或跳过。";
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
        var allWorlds = GetAllCrossWorlds();
        lock (_ledgerLock)
        {
            PruneExpiredUnlocked();
            var result = new List<WorldPriceRecord>(allWorlds.Count);
            foreach (var w in allWorlds)
            {
                if (_ledger.TryGetValue(w.WorldId, out var rec))
                {
                    var copy = rec.Clone();
                    if (string.IsNullOrWhiteSpace(copy.WorldName))
                    {
                        copy.WorldName = w.WorldName;
                    }

                    if (string.IsNullOrWhiteSpace(copy.DataCenterName))
                    {
                        copy.DataCenterName = w.DataCenterName;
                    }

                    result.Add(copy);
                }
                else
                {
                    result.Add(new WorldPriceRecord
                    {
                        WorldId = w.WorldId,
                        WorldName = w.WorldName,
                        DataCenterName = w.DataCenterName,
                        Status = WorldPriceStatus.Unknown,
                    });
                }
            }

            return result;
        }
    }

    private WorldPriceRecord GetOrCreateUnlocked(uint worldId, string worldName)
    {
        var dcName = KnownCnWorldsById.TryGetValue(worldId, out var known)
            ? known.DataCenterName
            : (_cachedCrossWorlds?.FirstOrDefault(w => w.WorldId == worldId)?.DataCenterName ?? string.Empty);

        if (!_ledger.TryGetValue(worldId, out var rec))
        {
            rec = new WorldPriceRecord
            {
                WorldId = worldId,
                WorldName = worldName,
                DataCenterName = dcName,
            };
            _ledger[worldId] = rec;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(worldName))
            {
                rec.WorldName = worldName;
            }

            if (string.IsNullOrWhiteSpace(rec.DataCenterName) && !string.IsNullOrWhiteSpace(dcName))
            {
                rec.DataCenterName = dcName;
            }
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
