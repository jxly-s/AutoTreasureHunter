using System.Collections.Frozen;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter.Data;

public enum MapTier
{
    G1 = 1,
    G2 = 2,
    G3 = 3,
    G4 = 4,
    G5 = 5,
    G6 = 6,
    G7 = 7,
    G8 = 8,
    G9 = 9,
    G10 = 10,
    G11 = 11,
    G12 = 12,
    G13 = 13,
    G14 = 14,
    G15 = 15,
    G16 = 16,
    G17 = 17,
    G18 = 18,
}

public enum PortalDungeonType
{
    None,
    Door,
    Roulette,
}

public enum CombatPluginType
{
    RSR,
    AEAssist,
    WrathCombo,
}

public enum NavBackendKind
{
    Auto = 0,
    Vnavmesh = 1,
    Navex = 2,
}

public enum DoorPreference
{
    Left,
    Right,
    Random,
}

public enum FallbackDestination
{
    PersonalHouse,
    FreeCompanyHouse,
    Apartment,
    Aetheryte,
}

public enum TreasureRestockDestination
{
    PersonalHouse,
    FreeCompanyHouse,
    LimsaLominsa,
    Gridania,
    Uldah,
}

public enum EmptyMapRestockMode
{
    MailThenMarket,
    MarketDirect,
    MailOnly,
    StopWhenEmpty,
}

public enum CrossWorldFullLoadHistoryPolicy
{
    KeepPreferCurrentWorld,
    MarkVisitedContinueNext,
    ClearAll,
}

public enum CrossWorldStopHistoryPolicy
{
    KeepWithExpiry,
    ClearOnStop,
}

public enum CrossWorldPostBuyBehavior
{
    StayAndHuntAutoReturnWhenNeeded,
    ReturnHomeImmediately,
}

public static class CrossWorldPolicyExtensions
{
    public static string GetDisplayName(this CrossWorldFullLoadHistoryPolicy policy) => policy switch
    {
        CrossWorldFullLoadHistoryPolicy.KeepPreferCurrentWorld => "继续优先留当前服买（保留其余超价跳过记录）",
        CrossWorldFullLoadHistoryPolicy.MarkVisitedContinueNext => "标记当前服已访问，下次去下一未访问服",
        CrossWorldFullLoadHistoryPolicy.ClearAll => "买满后自动清空全部已访问记录",
        _ => "继续优先留当前服买（保留其余超价跳过记录）",
    };

    public static string GetDisplayName(this CrossWorldStopHistoryPolicy policy) => policy switch
    {
        CrossWorldStopHistoryPolicy.KeepWithExpiry => "保留已访问与超价跳过记录（按过期时间失效）",
        CrossWorldStopHistoryPolicy.ClearOnStop => "停止时自动清空全部已访问记录",
        _ => "保留已访问与超价跳过记录（按过期时间失效）",
    };

    public static string GetDisplayName(this CrossWorldPostBuyBehavior behavior) => behavior switch
    {
        CrossWorldPostBuyBehavior.StayAndHuntAutoReturnWhenNeeded => "留在当前服直接挖（需回房/邮箱时自动回本服）",
        CrossWorldPostBuyBehavior.ReturnHomeImmediately => "买完立刻回本服再挖宝",
        _ => "留在当前服直接挖（需回房/邮箱时自动回本服）",
    };
}

public static class FallbackDestinationExtensions
{
    public static string GetDisplayName(this FallbackDestination destination) => destination switch
    {
        FallbackDestination.PersonalHouse => "个人房屋",
        FallbackDestination.FreeCompanyHouse => "部队房屋",
        FallbackDestination.Apartment => "公寓",
        FallbackDestination.Aetheryte => "指定以太之光大水晶",
        _ => "指定以太之光大水晶",
    };
}

public static class EmptyMapRestockModeExtensions
{
    public static string GetDisplayName(this EmptyMapRestockMode mode) => mode switch
    {
        EmptyMapRestockMode.MailThenMarket => "优先查邮箱，邮箱无图则去市场板购买",
        EmptyMapRestockMode.MarketDirect => "跳过邮箱，直接去市场板购买",
        EmptyMapRestockMode.MailOnly => "仅查莫古力邮箱（无图停机）",
        EmptyMapRestockMode.StopWhenEmpty => "不补货（无图直接停机）",
        _ => "优先查邮箱，邮箱无图则去市场板购买",
    };
}

public static class TreasureRestockDestinationExtensions
{
    public static string GetDisplayName(this TreasureRestockDestination destination) => destination switch
    {
        TreasureRestockDestination.PersonalHouse => "个人房屋",
        TreasureRestockDestination.FreeCompanyHouse => "部队房屋",
        TreasureRestockDestination.LimsaLominsa => "利姆萨·罗敏萨大水晶",
        TreasureRestockDestination.Gridania => "格里达尼亚大水晶",
        TreasureRestockDestination.Uldah => "乌尔达哈大水晶",
        _ => "利姆萨·罗敏萨大水晶",
    };

    public static bool TryGetAetheryteId(this TreasureRestockDestination destination, out uint aetheryteId)
    {
        switch (destination)
        {
            case TreasureRestockDestination.LimsaLominsa:
                aetheryteId = TreasureMapData.LimsaLominsaAetheryteId;
                return true;
            case TreasureRestockDestination.Gridania:
                aetheryteId = TreasureMapData.GridaniaAetheryteId;
                return true;
            case TreasureRestockDestination.Uldah:
                aetheryteId = TreasureMapData.UldahAetheryteId;
                return true;
            default:
                aetheryteId = 0;
                return false;
        }
    }
}

public sealed record MapTierInfo(
    MapTier Tier,
    uint ItemId,
    uint TreasureHuntRankId,
    string Name,
    PortalDungeonType PortalDungeonType,
    uint[] DungeonTerritoryIds)
{
    public string DisplayName => $"{Tier} {Name}";
}

public static class TreasureMapData
{
    public const uint GridaniaAetheryteId = 2;

    public const uint LimsaLominsaAetheryteId = 8;

    public const uint UldahAetheryteId = 9;

    public const uint GysahlGreensItemId = 4868;

    public const uint DecipherGeneralActionId = 19;

    public const uint DigGeneralActionId = 20;

    public const uint MountRouletteGeneralActionId = 9;

    public const uint RepairGeneralActionId = 6;

    public static readonly uint[] DarkMatterItemIds =
    [
        5594,
        5595,
        5596,
        5597,
        5598,
        10386,
        17837,
        33916,
    ];

    private static readonly Lock SyncLock = new();

    private static readonly Dictionary<MapTier, MapTierInfo> TierMap = new()
    {
        [MapTier.G1] = new(
            MapTier.G1,
            ItemId: 6688,
            TreasureHuntRankId: 1,
            Name: "陈旧的鞣革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G2] = new(
            MapTier.G2,
            ItemId: 6689,
            TreasureHuntRankId: 2,
            Name: "陈旧的山羊革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G3] = new(
            MapTier.G3,
            ItemId: 6690,
            TreasureHuntRankId: 3,
            Name: "陈旧的巨蟾蜍革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G4] = new(
            MapTier.G4,
            ItemId: 6691,
            TreasureHuntRankId: 4,
            Name: "陈旧的野猪革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G5] = new(
            MapTier.G5,
            ItemId: 6692,
            TreasureHuntRankId: 5,
            Name: "陈旧的毒蜥蜴革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G6] = new(
            MapTier.G6,
            ItemId: 12241,
            TreasureHuntRankId: 7,
            Name: "陈旧的古鸟革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G7] = new(
            MapTier.G7,
            ItemId: 12242,
            TreasureHuntRankId: 8,
            Name: "陈旧的飞龙革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G8] = new(
            MapTier.G8,
            ItemId: 12243,
            TreasureHuntRankId: 9,
            Name: "陈旧的巨龙革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [558]),
        [MapTier.G9] = new(
            MapTier.G9,
            ItemId: 17835,
            TreasureHuntRankId: 10,
            Name: "陈旧的迦迦纳怪鸟革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G10] = new(
            MapTier.G10,
            ItemId: 17836,
            TreasureHuntRankId: 11,
            Name: "陈旧的瞪羚革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [712, 745, 794]),
        [MapTier.G11] = new(
            MapTier.G11,
            ItemId: 26744,
            TreasureHuntRankId: 13,
            Name: "陈旧的绿飘龙革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G12] = new(
            MapTier.G12,
            ItemId: 26745,
            TreasureHuntRankId: 14,
            Name: "陈旧的缠尾蛟革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [879, 929]),
        [MapTier.G13] = new(
            MapTier.G13,
            ItemId: 36611,
            TreasureHuntRankId: 16,
            Name: "陈旧的赛加羚羊革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G14] = new(
            MapTier.G14,
            ItemId: 36612,
            TreasureHuntRankId: 17,
            Name: "陈旧的金毗罗鳄革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [1060]),
        [MapTier.G15] = new(
            MapTier.G15,
            ItemId: 39591,
            TreasureHuntRankId: 18,
            Name: "陈旧的蛇牛革地图",
            PortalDungeonType: PortalDungeonType.Roulette,
            DungeonTerritoryIds: [1099]),
        [MapTier.G16] = new(
            MapTier.G16,
            ItemId: 43556,
            TreasureHuntRankId: 20,
            Name: "陈旧的银狼革地图",
            PortalDungeonType: PortalDungeonType.None,
            DungeonTerritoryIds: []),
        [MapTier.G17] = new(
            MapTier.G17,
            ItemId: 43557,
            TreasureHuntRankId: 21,
            Name: "陈旧的狞豹革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [1205, 1273]),
        [MapTier.G18] = new(
            MapTier.G18,
            ItemId: 0,
            TreasureHuntRankId: 0,
            Name: "陈旧的卡冈图亚革地图",
            PortalDungeonType: PortalDungeonType.Roulette,
            DungeonTerritoryIds: []),
    };

    public static IReadOnlyDictionary<MapTier, MapTierInfo> TierInfos => TierMap;

    public static readonly FrozenSet<uint> AllDungeonTerritoryIds = TierMap.Values
        .SelectMany(static info => info.DungeonTerritoryIds)
        .ToFrozenSet();

    public static void InitializeFromLumina(IDataManager dataManager)
    {
        if (dataManager == null)
        {
            return;
        }

        lock (SyncLock)
        {
            var nameToTier = new Dictionary<string, MapTier>(StringComparer.Ordinal);
            foreach (var (tier, info) in TierMap)
            {
                // Strictly match by pure item name (never include "GXX " UI DisplayName prefix).
                nameToTier[info.Name.Trim()] = tier;
            }

            try
            {
                var rankSheet = dataManager.GetExcelSheet<TreasureHuntRank>();
                if (rankSheet != null)
                {
                    foreach (var row in rankSheet)
                    {
                        if (row.RowId == 0 || row.ItemName.RowId == 0 || !row.ItemName.IsValid)
                        {
                            continue;
                        }

                        var item = row.ItemName.Value;
                        var itemName = item.Name.ToString().Trim();
                        if (string.IsNullOrEmpty(itemName) || !nameToTier.TryGetValue(itemName, out var matchedTier))
                        {
                            continue;
                        }

                        var current = TierMap[matchedTier];
                        var resolvedItemId = item.RowId != 0 ? item.RowId : row.ItemName.RowId;
                        TierMap[matchedTier] = current with
                        {
                            ItemId = resolvedItemId != 0 ? resolvedItemId : current.ItemId,
                            TreasureHuntRankId = row.RowId,
                        };
                    }
                }
            }
            catch
            {
                // Retain fallback IDs when TreasureHuntRank sheet lookup fails.
            }

            if (TierMap.Values.Any(static v => v.ItemId == 0))
            {
                try
                {
                    var itemSheet = dataManager.GetExcelSheet<Item>();
                    if (itemSheet != null)
                    {
                        foreach (var itemRow in itemSheet)
                        {
                            if (itemRow.RowId == 0)
                            {
                                continue;
                            }

                            var itemName = itemRow.Name.ToString().Trim();
                            if (string.IsNullOrEmpty(itemName) || !nameToTier.TryGetValue(itemName, out var matchedTier))
                            {
                                continue;
                            }

                            var current = TierMap[matchedTier];
                            if (current.ItemId == 0)
                            {
                                TierMap[matchedTier] = current with { ItemId = itemRow.RowId };
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore secondary Item sheet fallback failure.
                }
            }
        }
    }

    public static MapTierInfo GetInfo(MapTier tier)
    {
        lock (SyncLock)
        {
            return TierMap.TryGetValue(tier, out var info) ? info : TierMap[MapTier.G14];
        }
    }

    public static MapTierInfo GetTierInfo(MapTier tier) => GetInfo(tier);

    public static bool TryGetTierByItemId(uint itemId, out MapTierInfo? info)
    {
        if (itemId == 0)
        {
            info = null;
            return false;
        }

        lock (SyncLock)
        {
            foreach (var candidate in TierMap.Values)
            {
                if (candidate.ItemId == itemId)
                {
                    info = candidate;
                    return true;
                }
            }
        }

        info = null;
        return false;
    }

    public static bool IsKnownTreasureDungeon(uint territoryId) =>
        territoryId != 0 && AllDungeonTerritoryIds.Contains(territoryId);
}
