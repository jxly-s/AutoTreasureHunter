using System.Collections.Frozen;

namespace AutoTreasureHunter.Data;

public enum MapTier
{
    G8,
    G10,
    G12,
    G14,
    G15,
    G17,
}

public enum PortalDungeonType
{
    Door,
    Roulette,
}

public enum CombatPluginType
{
    RSR,
    AEAssist,
    WrathCombo,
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
    public const uint LimsaLominsaAetheryteId = 8;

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

    public static readonly IReadOnlyDictionary<MapTier, MapTierInfo> TierInfos = new Dictionary<MapTier, MapTierInfo>
    {
        [MapTier.G8] = new(
            MapTier.G8,
            ItemId: 12243,
            TreasureHuntRankId: 9,
            Name: "陈旧的巨龙革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [558]),
        [MapTier.G10] = new(
            MapTier.G10,
            ItemId: 17836,
            TreasureHuntRankId: 11,
            Name: "陈旧的瞪羚革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [712, 745, 794]),
        [MapTier.G12] = new(
            MapTier.G12,
            ItemId: 26745,
            TreasureHuntRankId: 14,
            Name: "陈旧的缠尾蛟革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [879, 929]),
        [MapTier.G14] = new(
            MapTier.G14,
            ItemId: 36612,
            TreasureHuntRankId: 17,
            Name: "陈旧的巨蜥革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [1060]),
        [MapTier.G15] = new(
            MapTier.G15,
            ItemId: 39591,
            TreasureHuntRankId: 18,
            Name: "陈旧的蛇牛革地图",
            PortalDungeonType: PortalDungeonType.Roulette,
            DungeonTerritoryIds: [1099]),
        [MapTier.G17] = new(
            MapTier.G17,
            ItemId: 43557,
            TreasureHuntRankId: 21,
            Name: "陈旧的狞豹革地图",
            PortalDungeonType: PortalDungeonType.Door,
            DungeonTerritoryIds: [1205, 1273]),
    }.ToFrozenDictionary();

    public static readonly FrozenSet<uint> AllDungeonTerritoryIds = TierInfos.Values
        .SelectMany(static info => info.DungeonTerritoryIds)
        .ToFrozenSet();

    public static MapTierInfo GetTierInfo(MapTier tier) =>
        TierInfos.TryGetValue(tier, out var info) ? info : TierInfos[MapTier.G14];

    public static bool TryGetTierByItemId(uint itemId, out MapTierInfo? info)
    {
        foreach (var candidate in TierInfos.Values)
        {
            if (candidate.ItemId == itemId)
            {
                info = candidate;
                return true;
            }
        }

        info = null;
        return false;
    }

    public static bool IsKnownTreasureDungeon(uint territoryId) =>
        territoryId != 0 && AllDungeonTerritoryIds.Contains(territoryId);
}
