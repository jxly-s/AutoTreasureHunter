using System.Numerics;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace QuickGoto.Data;

public sealed record NpcCatalogEntry(
    uint NpcId,
    string Name,
    string Title,
    uint TerritoryTypeId,
    uint MapId,
    string ZoneName,
    float WorldX,
    float WorldY,
    float WorldZ,
    float MapX,
    float MapY);

public sealed record VendorOfferEntry(
    NpcCatalogEntry Npc,
    string PriceText,
    string ShopType);

public sealed record ItemVendorCatalogEntry(
    uint ItemId,
    string ItemName,
    IReadOnlyList<VendorOfferEntry> Vendors);

public sealed class WorldCatalogService
{
    private readonly IDataManager _dataManager;
    private readonly ZoneResolver _resolver;
    private readonly IPluginLog _log;
    private readonly Lock _stateLock = new();

    private bool _started;
    private volatile bool _isReady;
    private volatile bool _isBuilding;
    private volatile string _statusText = "等待按需加载离线索引";
    private IReadOnlyList<NpcCatalogEntry> _npcs = [];
    private IReadOnlyList<ItemVendorCatalogEntry> _items = [];
    private int _version;

    public WorldCatalogService(IDataManager dataManager, ZoneResolver resolver, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(log);

        _dataManager = dataManager;
        _resolver = resolver;
        _log = log;
    }

    public bool IsReady => _isReady;

    public bool IsBuilding => _isBuilding;

    public string StatusText => _statusText;

    public int NpcCount => _npcs.Count;

    public int ItemCount => _items.Count;

    public int Version => Volatile.Read(ref _version);

    public void EnsureIndexStarted()
    {
        lock (_stateLock)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _isBuilding = true;
            _statusText = "正在后台建立全游戏 NPC 与商店索引...";
        }

        // Pre-warm ZoneResolver cache on caller thread before background workers read it.
        _ = _resolver.GetAllZones();
        _ = Task.Run(BuildIndexSafe);
    }

    public IReadOnlyList<NpcCatalogEntry> SearchNpcs(string query, int limit = 80)
    {
        var snapshot = _npcs;
        if (snapshot.Count == 0 || limit <= 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return snapshot.Take(limit).ToList();
        }

        var trimmed = query.Trim();
        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var scored = new List<(int Score, NpcCatalogEntry Entry)>(Math.Min(limit * 2, 256));

        foreach (var entry in snapshot)
        {
            var idStr = entry.NpcId.ToString();
            var allMatched = true;
            foreach (var tok in tokens)
            {
                if (!entry.Name.Contains(tok, StringComparison.OrdinalIgnoreCase) &&
                    !entry.Title.Contains(tok, StringComparison.OrdinalIgnoreCase) &&
                    !entry.ZoneName.Contains(tok, StringComparison.OrdinalIgnoreCase) &&
                    !idStr.Contains(tok, StringComparison.Ordinal))
                {
                    allMatched = false;
                    break;
                }
            }

            if (!allMatched)
            {
                continue;
            }

            int score;
            if (string.Equals(entry.Name, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(idStr, trimmed, StringComparison.Ordinal))
            {
                score = 0;
            }
            else if (entry.Name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                score = 1;
            }
            else if (entry.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                score = 2;
            }
            else if (entry.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                score = 3;
            }
            else
            {
                score = 4;
            }

            scored.Add((score, entry));
        }

        scored.Sort(static (a, b) =>
        {
            var cmp = a.Score.CompareTo(b.Score);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = string.Compare(a.Entry.Name, b.Entry.Name, StringComparison.CurrentCulture);
            if (cmp != 0)
            {
                return cmp;
            }

            return string.Compare(a.Entry.ZoneName, b.Entry.ZoneName, StringComparison.CurrentCulture);
        });

        var result = new List<NpcCatalogEntry>(Math.Min(limit, scored.Count));
        for (var i = 0; i < scored.Count && i < limit; i++)
        {
            result.Add(scored[i].Entry);
        }

        return result;
    }

    public IReadOnlyList<ItemVendorCatalogEntry> SearchItems(string query, int limit = 60)
    {
        var snapshot = _items;
        if (snapshot.Count == 0 || limit <= 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return snapshot.Take(limit).ToList();
        }

        var trimmed = query.Trim();
        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var scored = new List<(int Score, ItemVendorCatalogEntry Entry)>(Math.Min(limit * 2, 128));

        foreach (var entry in snapshot)
        {
            var idStr = entry.ItemId.ToString();
            var allMatched = true;
            foreach (var tok in tokens)
            {
                if (!entry.ItemName.Contains(tok, StringComparison.OrdinalIgnoreCase) &&
                    !idStr.Contains(tok, StringComparison.Ordinal))
                {
                    allMatched = false;
                    break;
                }
            }

            if (!allMatched)
            {
                continue;
            }

            int score;
            if (string.Equals(entry.ItemName, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(idStr, trimmed, StringComparison.Ordinal))
            {
                score = 0;
            }
            else if (entry.ItemName.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                score = 1;
            }
            else if (entry.ItemName.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                score = 2;
            }
            else
            {
                score = 3;
            }

            scored.Add((score, entry));
        }

        scored.Sort(static (a, b) =>
        {
            var cmp = a.Score.CompareTo(b.Score);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.Entry.ItemName.Length.CompareTo(b.Entry.ItemName.Length);
            if (cmp != 0)
            {
                return cmp;
            }

            return string.Compare(a.Entry.ItemName, b.Entry.ItemName, StringComparison.CurrentCulture);
        });

        var result = new List<ItemVendorCatalogEntry>(Math.Min(limit, scored.Count));
        for (var i = 0; i < scored.Count && i < limit; i++)
        {
            result.Add(scored[i].Entry);
        }

        return result;
    }

    private void BuildIndexSafe()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var validZones = new Dictionary<uint, ZoneMapInfo>();
            foreach (var z in _resolver.GetAllZones())
            {
                validZones.TryAdd(z.TerritoryTypeId, z);
            }

            _statusText = "正在读取全游戏 NPC 名录...";
            var residents = new Dictionary<uint, (string Name, string Title)>();
            try
            {
                var residentSheet = _dataManager.GetExcelSheet<ENpcResident>();
                if (residentSheet != null)
                {
                    foreach (var row in residentSheet)
                    {
                        if (row.RowId == 0)
                        {
                            continue;
                        }

                        var name = CleanSeText(row.Singular.ToString());
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            continue;
                        }

                        var title = CleanSeText(row.Title.ToString());
                        residents[row.RowId] = (name, title);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[WorldCatalog] Failed reading ENpcResident sheet.");
            }

            var npcsById = new Dictionary<uint, List<NpcCatalogEntry>>();
            var allNpcs = new List<NpcCatalogEntry>(4096);

            void TryAddNpcPlacement(uint npcId, ZoneMapInfo zone, float x, float y, float z)
            {
                if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) ||
                    float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z))
                {
                    return;
                }

                if (!residents.TryGetValue(npcId, out var meta))
                {
                    return;
                }

                if (!npcsById.TryGetValue(npcId, out var list))
                {
                    list = [];
                    npcsById[npcId] = list;
                }
                else
                {
                    var pos = new Vector3(x, y, z);
                    foreach (var existing in list)
                    {
                        if (existing.TerritoryTypeId == zone.TerritoryTypeId &&
                            Vector3.DistanceSquared(new Vector3(existing.WorldX, existing.WorldY, existing.WorldZ), pos) < 9.0f)
                        {
                            return;
                        }
                    }
                }

                var (mapX, mapY) = ZoneResolver.WorldToMapCoords(x, z, zone.SizeFactor, zone.OffsetX, zone.OffsetY);
                var entry = new NpcCatalogEntry(
                    NpcId: npcId,
                    Name: meta.Name,
                    Title: meta.Title,
                    TerritoryTypeId: zone.TerritoryTypeId,
                    MapId: zone.MapId,
                    ZoneName: zone.ZoneName,
                    WorldX: x,
                    WorldY: y,
                    WorldZ: z,
                    MapX: mapX,
                    MapY: mapY);
                list.Add(entry);
                allNpcs.Add(entry);
            }

            _statusText = "正在扫描 Level 地图点位表...";
            try
            {
                var levelSheet = _dataManager.GetExcelSheet<Level>();
                if (levelSheet != null)
                {
                    foreach (var row in levelSheet)
                    {
                        var objId = row.Object.RowId;
                        var terrId = row.Territory.RowId;
                        if (row.RowId == 0 || objId == 0 || terrId == 0)
                        {
                            continue;
                        }

                        if (!residents.ContainsKey(objId) || !validZones.TryGetValue(terrId, out var zone))
                        {
                            continue;
                        }

                        TryAddNpcPlacement(objId, zone, row.X, row.Y, row.Z);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[WorldCatalog] Failed scanning Level sheet.");
            }

            _statusText = "正在解析各主城与野外场景 LGB 布局...";
            try
            {
                var territorySheet = _dataManager.GetExcelSheet<TerritoryType>();
                if (territorySheet != null)
                {
                    ReadOnlySpan<string> lgbNames = ["planevent.lgb", "planmap.lgb"];
                    foreach (var terr in territorySheet)
                    {
                        if (terr.RowId == 0 || !validZones.TryGetValue(terr.RowId, out var zone))
                        {
                            continue;
                        }

                        var rawBg = terr.Bg.ToString().Trim().Replace('\\', '/').Trim('/');
                        if (string.IsNullOrEmpty(rawBg))
                        {
                            continue;
                        }

                        var levelIdx = rawBg.IndexOf("/level/", StringComparison.OrdinalIgnoreCase);
                        string bgDir;
                        if (levelIdx > 0)
                        {
                            bgDir = rawBg[..levelIdx];
                        }
                        else
                        {
                            var lastSlash = rawBg.LastIndexOf('/');
                            bgDir = lastSlash > 0 ? rawBg[..lastSlash] : rawBg;
                        }

                        foreach (var lgbFileName in lgbNames)
                        {
                            var lgbPath = $"bg/{bgDir}/level/{lgbFileName}";
                            try
                            {
                                var lgb = _dataManager.GetFile<LgbFile>(lgbPath);
                                if (lgb?.Layers == null)
                                {
                                    continue;
                                }

                                foreach (var layer in lgb.Layers)
                                {
                                    if (layer.InstanceObjects == null)
                                    {
                                        continue;
                                    }

                                    foreach (var inst in layer.InstanceObjects)
                                    {
                                        if (inst.Object is not LayerCommon.ENPCInstanceObject eventNpc)
                                        {
                                            continue;
                                        }

                                        var npcId = eventNpc.ParentData.ParentData.BaseId;
                                        if (npcId == 0 || !residents.ContainsKey(npcId))
                                        {
                                            continue;
                                        }

                                        var tr = inst.Transform.Translation;
                                        TryAddNpcPlacement(npcId, zone, tr.X, tr.Y, tr.Z);
                                    }
                                }
                            }
                            catch
                            {
                                // Missing or unreadable LGB file on specific territories is expected; skip quietly.
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Error(ex, "[WorldCatalog] Failed scanning TerritoryType LGB files.");
            }

            allNpcs.Sort(static (a, b) =>
            {
                var cmp = string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = string.Compare(a.ZoneName, b.ZoneName, StringComparison.CurrentCulture);
                return cmp != 0 ? cmp : a.NpcId.CompareTo(b.NpcId);
            });

            _statusText = "正在关联商人商店与可购道具目录...";
            var allItems = BuildVendorItemCatalog(npcsById);

            _npcs = allNpcs;
            _items = allItems;
            Interlocked.Increment(ref _version);
            _isReady = true;
            _isBuilding = false;
            _statusText = $"已就绪：{allNpcs.Count:N0} 个 NPC 点位 · {allItems.Count:N0} 种可购道具 ({sw.ElapsedMilliseconds}ms)";
            _log.Info($"[QuickGoto] WorldCatalog indexed {allNpcs.Count} NPC placements and {allItems.Count} purchasable items in {sw.ElapsedMilliseconds}ms.");
        }
        catch (Exception ex)
        {
            _isBuilding = false;
            _statusText = $"索引构建异常：{ex.Message}";
            _log.Error(ex, "[WorldCatalog] Unexpected error during BuildIndexSafe.");
        }
    }

    private List<ItemVendorCatalogEntry> BuildVendorItemCatalog(Dictionary<uint, List<NpcCatalogEntry>> npcsById)
    {
        var itemMeta = new Dictionary<uint, (string Name, uint PriceMid)>();
        try
        {
            var itemSheet = _dataManager.GetExcelSheet<Item>();
            if (itemSheet != null)
            {
                foreach (var row in itemSheet)
                {
                    if (row.RowId == 0)
                    {
                        continue;
                    }

                    var name = CleanSeText(row.Name.ToString());
                    if (!string.IsNullOrEmpty(name))
                    {
                        itemMeta[row.RowId] = (name, row.PriceMid);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[WorldCatalog] Failed reading Item sheet.");
        }

        var tomestoneToItem = new Dictionary<uint, uint>();
        try
        {
            var tomestonesSheet = _dataManager.GetExcelSheet<TomestonesItem>();
            if (tomestonesSheet != null)
            {
                foreach (var row in tomestonesSheet)
                {
                    if (row.RowId != 0 && row.Tomestones.RowId != 0 && row.Item.RowId != 0)
                    {
                        tomestoneToItem[row.Tomestones.RowId] = row.Item.RowId;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] TomestonesItem lookup skipped.");
        }

        var topicSelectMap = new Dictionary<uint, List<uint>>();
        try
        {
            var tsSheet = _dataManager.GetExcelSheet<TopicSelect>();
            if (tsSheet != null)
            {
                foreach (var row in tsSheet)
                {
                    if (row.RowId == 0)
                    {
                        continue;
                    }

                    List<uint>? targets = null;
                    foreach (var s in row.Shop)
                    {
                        if (s.RowId != 0)
                        {
                            targets ??= [];
                            targets.Add(s.RowId);
                        }
                    }

                    if (targets != null)
                    {
                        topicSelectMap[row.RowId] = targets;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] TopicSelect scan skipped.");
        }

        var preHandlerMap = new Dictionary<uint, uint>();
        try
        {
            var phSheet = _dataManager.GetExcelSheet<PreHandler>();
            if (phSheet != null)
            {
                foreach (var row in phSheet)
                {
                    if (row.RowId != 0 && row.Target.RowId != 0)
                    {
                        preHandlerMap[row.RowId] = row.Target.RowId;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] PreHandler scan skipped.");
        }

        var inclusionShopMap = new Dictionary<uint, List<uint>>();
        try
        {
            var seriesMap = new Dictionary<uint, List<uint>>();
            var seriesSheet = _dataManager.GetSubrowExcelSheet<InclusionShopSeries>();
            if (seriesSheet != null)
            {
                foreach (var group in seriesSheet)
                {
                    if (group.RowId == 0)
                    {
                        continue;
                    }

                    List<uint>? specialIds = null;
                    foreach (var sub in group)
                    {
                        if (sub.SpecialShop.RowId != 0)
                        {
                            specialIds ??= [];
                            specialIds.Add(sub.SpecialShop.RowId);
                        }
                    }

                    if (specialIds != null)
                    {
                        seriesMap[group.RowId] = specialIds;
                    }
                }
            }

            var incSheet = _dataManager.GetExcelSheet<InclusionShop>();
            if (incSheet != null)
            {
                foreach (var row in incSheet)
                {
                    if (row.RowId == 0)
                    {
                        continue;
                    }

                    List<uint>? targets = null;
                    foreach (var catRef in row.Category)
                    {
                        if (catRef.RowId == 0 || !catRef.IsValid)
                        {
                            continue;
                        }

                        var seriesId = catRef.Value.InclusionShopSeries.RowId;
                        if (seriesId != 0 && seriesMap.TryGetValue(seriesId, out var sIds))
                        {
                            targets ??= [];
                            targets.AddRange(sIds);
                        }
                    }

                    if (targets != null)
                    {
                        inclusionShopMap[row.RowId] = targets;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] InclusionShop scan skipped.");
        }

        var customTalkMap = new Dictionary<uint, List<uint>>();
        try
        {
            var ctSheet = _dataManager.GetExcelSheet<CustomTalk>();
            if (ctSheet != null)
            {
                foreach (var row in ctSheet)
                {
                    if (row.RowId == 0)
                    {
                        continue;
                    }

                    List<uint>? targets = null;
                    if (row.SpecialLinks.RowId != 0)
                    {
                        targets ??= [];
                        targets.Add(row.SpecialLinks.RowId);
                    }

                    foreach (var script in row.Script)
                    {
                        var arg = script.ScriptArg;
                        if (arg == 0)
                        {
                            continue;
                        }

                        var hi = arg & 0xFFFF0000u;
                        if (hi is 0x00040000u or 0x001B0000u or 0x00160000u or 0x002B0000u or 0x00320000u or 0x00350000u or 0x00380000u)
                        {
                            targets ??= [];
                            targets.Add(arg);
                        }
                    }

                    if (targets != null)
                    {
                        customTalkMap[row.RowId] = targets;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] CustomTalk scan skipped.");
        }

        var shopToNpcIds = new Dictionary<uint, HashSet<uint>>();

        void RegisterShopLink(uint handlerId, uint npcId, int depth, HashSet<uint> visited)
        {
            if (handlerId == 0 || depth > 4 || !visited.Add(handlerId))
            {
                return;
            }

            // Record GilShop (0x04xxxx), SpecialShop (0x1Bxxxx), GCShop (0x16xxxx), FccShop (0x2Bxxxx), or any direct shop row ID.
            if (!shopToNpcIds.TryGetValue(handlerId, out var set))
            {
                set = [];
                shopToNpcIds[handlerId] = set;
            }

            set.Add(npcId);

            if (topicSelectMap.TryGetValue(handlerId, out var tsTargets))
            {
                foreach (var next in tsTargets)
                {
                    RegisterShopLink(next, npcId, depth + 1, visited);
                }
            }

            if (preHandlerMap.TryGetValue(handlerId, out var phTarget))
            {
                RegisterShopLink(phTarget, npcId, depth + 1, visited);
            }

            if (inclusionShopMap.TryGetValue(handlerId, out var incTargets))
            {
                foreach (var next in incTargets)
                {
                    RegisterShopLink(next, npcId, depth + 1, visited);
                }
            }

            if (customTalkMap.TryGetValue(handlerId, out var ctTargets))
            {
                foreach (var next in ctTargets)
                {
                    RegisterShopLink(next, npcId, depth + 1, visited);
                }
            }
        }

        try
        {
            var enpcBaseSheet = _dataManager.GetExcelSheet<ENpcBase>();
            if (enpcBaseSheet != null)
            {
                var visited = new HashSet<uint>();
                foreach (var row in enpcBaseSheet)
                {
                    if (row.RowId == 0 || !npcsById.ContainsKey(row.RowId))
                    {
                        continue;
                    }

                    visited.Clear();
                    foreach (var dataRef in row.ENpcData)
                    {
                        if (dataRef.RowId != 0)
                        {
                            RegisterShopLink(dataRef.RowId, row.RowId, 0, visited);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[WorldCatalog] Failed scanning ENpcBase sheet.");
        }

        var offersByItem = new Dictionary<uint, List<VendorOfferEntry>>();
        var seenOfferKeysByItem = new Dictionary<uint, HashSet<(uint NpcId, uint TerritoryId, string Price)>>();

        void AddItemOffer(uint itemId, HashSet<uint> vendorNpcIds, string priceText, string shopType)
        {
            if (itemId == 0 || !itemMeta.ContainsKey(itemId))
            {
                return;
            }

            if (!offersByItem.TryGetValue(itemId, out var offerList))
            {
                offerList = [];
                offersByItem[itemId] = offerList;
            }

            if (!seenOfferKeysByItem.TryGetValue(itemId, out var seenKeys))
            {
                seenKeys = [];
                seenOfferKeysByItem[itemId] = seenKeys;
            }

            foreach (var npcId in vendorNpcIds)
            {
                if (!npcsById.TryGetValue(npcId, out var placements))
                {
                    continue;
                }

                foreach (var npcEntry in placements)
                {
                    if (seenKeys.Add((npcEntry.NpcId, npcEntry.TerritoryTypeId, priceText)))
                    {
                        offerList.Add(new VendorOfferEntry(npcEntry, priceText, shopType));
                    }
                }
            }
        }

        try
        {
            var gilShopItemSheet = _dataManager.GetSubrowExcelSheet<GilShopItem>();
            if (gilShopItemSheet != null)
            {
                foreach (var shopGroup in gilShopItemSheet)
                {
                    if (shopGroup.RowId == 0 || !shopToNpcIds.TryGetValue(shopGroup.RowId, out var npcIds))
                    {
                        continue;
                    }

                    foreach (var sub in shopGroup)
                    {
                        var itemId = sub.Item.RowId;
                        if (itemId == 0 || !itemMeta.TryGetValue(itemId, out var meta))
                        {
                            continue;
                        }

                        var priceText = $"{meta.PriceMid:N0} 金币";
                        AddItemOffer(itemId, npcIds, priceText, "金币商店");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[WorldCatalog] Failed scanning GilShopItem sheet.");
        }

        try
        {
            var specialShopSheet = _dataManager.GetExcelSheet<SpecialShop>();
            if (specialShopSheet != null)
            {
                var costParts = new List<string>(4);
                foreach (var shopRow in specialShopSheet)
                {
                    if (shopRow.RowId == 0 || !shopToNpcIds.TryGetValue(shopRow.RowId, out var npcIds))
                    {
                        continue;
                    }

                    var currencyType = shopRow.UseCurrencyType;
                    foreach (var entry in shopRow.Item)
                    {
                        var hasReceive = false;
                        foreach (var recv in entry.ReceiveItems)
                        {
                            if (recv.Item.RowId != 0)
                            {
                                hasReceive = true;
                                break;
                            }
                        }

                        if (!hasReceive)
                        {
                            continue;
                        }

                        costParts.Clear();
                        foreach (var cost in entry.ItemCosts)
                        {
                            var rawCostId = cost.ItemCost.RowId;
                            var count = cost.CurrencyCost;
                            if (rawCostId == 0 || count == 0)
                            {
                                continue;
                            }

                            var resolvedCostId = rawCostId;
                            if (currencyType == 16 && rawCostId < 16 && tomestoneToItem.TryGetValue(rawCostId, out var mappedTomestone))
                            {
                                resolvedCostId = mappedTomestone;
                            }
                            else if (currencyType == 2 && rawCostId == 1)
                            {
                                resolvedCostId = 1u;
                            }

                            string part;
                            if (resolvedCostId == 1u)
                            {
                                part = $"{count:N0} 金币";
                            }
                            else if (itemMeta.TryGetValue(resolvedCostId, out var costItem))
                            {
                                part = $"{costItem.Name} x{count:N0}";
                            }
                            else
                            {
                                part = $"兑换物#{resolvedCostId} x{count:N0}";
                            }

                            costParts.Add(part);
                        }

                        var priceSummary = costParts.Count > 0
                            ? string.Join(" + ", costParts)
                            : "特殊兑换";

                        foreach (var recv in entry.ReceiveItems)
                        {
                            var recvId = recv.Item.RowId;
                            if (recvId != 0)
                            {
                                AddItemOffer(recvId, npcIds, priceSummary, "特殊兑换");
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[WorldCatalog] Failed scanning SpecialShop sheet.");
        }

        try
        {
            var gcShopSheet = _dataManager.GetExcelSheet<GCShop>();
            var gcCatSheet = _dataManager.GetExcelSheet<GCScripShopCategory>();
            var gcItemSheet = _dataManager.GetSubrowExcelSheet<GCScripShopItem>();
            if (gcShopSheet != null && gcCatSheet != null && gcItemSheet != null)
            {
                var gcIdToNpcIds = new Dictionary<uint, HashSet<uint>>();
                foreach (var gcShop in gcShopSheet)
                {
                    var gcId = gcShop.GrandCompany.RowId;
                    if (gcShop.RowId == 0 || gcId == 0 || !shopToNpcIds.TryGetValue(gcShop.RowId, out var npcIds))
                    {
                        continue;
                    }

                    if (!gcIdToNpcIds.TryGetValue(gcId, out var merged))
                    {
                        merged = [];
                        gcIdToNpcIds[gcId] = merged;
                    }

                    foreach (var nid in npcIds)
                    {
                        merged.Add(nid);
                    }
                }

                foreach (var cat in gcCatSheet)
                {
                    var gcId = cat.GrandCompany.RowId;
                    if (cat.RowId == 0 || gcId == 0 || !gcIdToNpcIds.TryGetValue(gcId, out var npcIds))
                    {
                        continue;
                    }

                    if (!gcItemSheet.TryGetRow(cat.RowId, out var subRows))
                    {
                        continue;
                    }

                    foreach (var sub in subRows)
                    {
                        var itemId = sub.Item.RowId;
                        if (itemId == 0 || sub.CostGCSeals == 0)
                        {
                            continue;
                        }

                        var priceText = $"{sub.CostGCSeals:N0} 军票";
                        AddItemOffer(itemId, npcIds, priceText, "军票商店");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] GCShop scan skipped.");
        }

        try
        {
            var fccShopSheet = _dataManager.GetExcelSheet<FccShop>();
            if (fccShopSheet != null)
            {
                foreach (var row in fccShopSheet)
                {
                    if (row.RowId == 0 || !shopToNpcIds.TryGetValue(row.RowId, out var npcIds))
                    {
                        continue;
                    }

                    foreach (var itemData in row.ItemData)
                    {
                        var itemId = itemData.Item.RowId;
                        if (itemId == 0)
                        {
                            continue;
                        }

                        var priceText = $"{itemData.Cost:N0} 部队战绩";
                        AddItemOffer(itemId, npcIds, priceText, "部队商店");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[WorldCatalog] FccShop scan skipped.");
        }

        var results = new List<ItemVendorCatalogEntry>(offersByItem.Count);
        foreach (var (itemId, offers) in offersByItem)
        {
            if (offers.Count == 0 || !itemMeta.TryGetValue(itemId, out var meta))
            {
                continue;
            }

            offers.Sort(static (a, b) =>
            {
                var cmp = string.Compare(a.Npc.ZoneName, b.Npc.ZoneName, StringComparison.CurrentCulture);
                return cmp != 0 ? cmp : string.Compare(a.Npc.Name, b.Npc.Name, StringComparison.CurrentCulture);
            });

            results.Add(new ItemVendorCatalogEntry(itemId, meta.Name, offers));
        }

        results.Sort(static (a, b) =>
        {
            var cmp = string.Compare(a.ItemName, b.ItemName, StringComparison.CurrentCulture);
            return cmp != 0 ? cmp : a.ItemId.CompareTo(b.ItemId);
        });

        return results;
    }

    private static string CleanSeText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var hasControl = false;
        foreach (var ch in raw)
        {
            if (char.IsControl(ch))
            {
                hasControl = true;
                break;
            }
        }

        if (!hasControl)
        {
            return raw.Trim();
        }

        var chars = new char[raw.Length];
        var len = 0;
        foreach (var ch in raw)
        {
            if (!char.IsControl(ch))
            {
                chars[len++] = ch;
            }
        }

        return new string(chars, 0, len).Trim();
    }
}
