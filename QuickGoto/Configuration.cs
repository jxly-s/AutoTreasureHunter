using System.Text.Json.Serialization;
using Dalamud.Configuration;
using Dalamud.Plugin;
using QuickGoto.Data;

namespace QuickGoto;

public enum WaypointTargetType
{
    Coordinate = 0,
    NpcOrObject = 1,
}

public enum ManualControlBehavior
{
    StopNavigation = 0,
    PauseAndResume = 1,
}

public enum EstateKind
{
    Personal = 0,
    FreeCompany = 1,
    Apartment = 2,
    Shared = 3,
}

public enum NavBackendKind
{
    Auto = 0,
    Vnavmesh = 1,
    Navex = 2,
}

public sealed class SavedEstateAnchor
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public EstateKind Kind { get; set; }

    public string Label { get; set; } = string.Empty;

    public uint AetheryteId { get; set; }

    public byte SubIndex { get; set; }

    public uint TerritoryTypeId { get; set; }

    public int HousingWard { get; set; }

    public bool HousingSubdivision { get; set; }

    public int Plot { get; set; }

    public float WorldX { get; set; }

    public float WorldY { get; set; }

    public float WorldZ { get; set; }

    public float MapX { get; set; }

    public float MapY { get; set; }

    public bool HasWorldPosition { get; set; }
}

public sealed class WaypointEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    public string Group { get; set; } = Configuration.DefaultGroupName;

    public WaypointTargetType TargetType { get; set; } = WaypointTargetType.Coordinate;

    public uint TerritoryTypeId { get; set; }

    public uint MapId { get; set; }

    public string ZoneName { get; set; } = string.Empty;

    public float WorldX { get; set; }

    public float WorldY { get; set; }

    public float WorldZ { get; set; }

    public float MapX { get; set; }

    public float MapY { get; set; }

    public bool HasExactWorldY { get; set; }

    public string TargetObjectName { get; set; } = string.Empty;

    public uint TargetDataId { get; set; }

    public bool AutoInteract { get; set; }

    public bool ShowInQuickBar { get; set; } = true;

    public bool PreferFly { get; set; } = true;

    public string Notes { get; set; } = string.Empty;

    public int HousingWard { get; set; }

    public bool HousingSubdivision { get; set; }

    public int HousingPlot { get; set; }

    public WaypointEntry Clone() => new()
    {
        Id = Id,
        Name = Name,
        Group = Group,
        TargetType = TargetType,
        TerritoryTypeId = TerritoryTypeId,
        MapId = MapId,
        ZoneName = ZoneName,
        WorldX = WorldX,
        WorldY = WorldY,
        WorldZ = WorldZ,
        MapX = MapX,
        MapY = MapY,
        HasExactWorldY = HasExactWorldY,
        TargetObjectName = TargetObjectName,
        TargetDataId = TargetDataId,
        AutoInteract = AutoInteract,
        ShowInQuickBar = ShowInQuickBar,
        PreferFly = PreferFly,
        Notes = Notes,
        HousingWard = HousingWard,
        HousingSubdivision = HousingSubdivision,
        HousingPlot = HousingPlot,
    };
}

public sealed class SavedLotteryPlot
{
    public uint TerritoryTypeId { get; set; }

    public int Ward { get; set; }

    public int Plot { get; set; }

    public bool Subdivision { get; set; }

    public string SizeLabel { get; set; } = string.Empty;

    public string TicketNumber { get; set; } = string.Empty;

    public string UsageLabel { get; set; } = string.Empty;

    public bool AutoInteractPlacard { get; set; } = true;

    public float WorldX { get; set; }

    public float WorldY { get; set; }

    public float WorldZ { get; set; }

    public float MapX { get; set; }

    public float MapY { get; set; }

    public bool HasWorldPosition { get; set; }

    [JsonIgnore]
    public bool IsConfigured =>
        ZoneResolver.IsResidentialTerritory(TerritoryTypeId) && Ward is >= 1 and <= 30;

    public SavedLotteryPlot Clone() => new()
    {
        TerritoryTypeId = TerritoryTypeId,
        Ward = Ward,
        Plot = Plot,
        Subdivision = Subdivision,
        SizeLabel = SizeLabel,
        TicketNumber = TicketNumber,
        UsageLabel = UsageLabel,
        AutoInteractPlacard = AutoInteractPlacard,
        WorldX = WorldX,
        WorldY = WorldY,
        WorldZ = WorldZ,
        MapX = MapX,
        MapY = MapY,
        HasWorldPosition = HasWorldPosition,
    };
}

public sealed class Configuration : IPluginConfiguration
{
    public const string DefaultGroupName = "默认分组";

    public int Version { get; set; } = 3;

    public List<WaypointEntry> Entries { get; set; } = [];

    public List<string> Groups { get; set; } =
    [
        DefaultGroupName,
        "常用NPC",
        "采集点",
        "任务点",
    ];

    public bool ShowQuickBar { get; set; } = true;

    public bool LockQuickBar { get; set; }

    public bool QuickBarShowGroupTabs { get; set; } = true;

    public int QuickBarColumns { get; set; } = 2;

    public float QuickBarAlpha { get; set; } = 0.90f;

    public float MountDistanceThreshold { get; set; } = 25f;

    public float InteractDistance { get; set; } = 4.2f;

    public bool AutoDismountOnArrival { get; set; } = true;

    public bool CloseQuickBarInCombat { get; set; }

    public float LogPanelHeight { get; set; } = 150f;

    public int ThemePresetIndex { get; set; } = 0;

    public float CustomAccentR { get; set; } = 0.220f;

    public float CustomAccentG { get; set; } = 0.741f;

    public float CustomAccentB { get; set; } = 0.973f;

    public float CustomBgR { get; set; } = 0.047f;

    public float CustomBgG { get; set; } = 0.067f;

    public float CustomBgB { get; set; } = 0.106f;

    public ManualControlBehavior ManualControlMode { get; set; } = ManualControlBehavior.StopNavigation;

    public float UiFontScale { get; set; } = 1.00f;

    public List<SavedEstateAnchor> SavedEstates { get; set; } = [];

    public bool EnableEstateShortcut { get; set; } = true;

    public float EstateShortcutMaxDistance { get; set; } = 120f;

    public NavBackendKind NavBackend { get; set; } = NavBackendKind.Auto;

    public SavedLotteryPlot? ActiveLotteryPlot { get; set; }

    public bool AutoSyncLotteryOnLogin { get; set; } = true;

    [JsonIgnore]
    private IDalamudPluginInterface? _pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        _pluginInterface = pluginInterface;
        EnsureDefaults();
    }

    public void EnsureDefaults()
    {
        Groups ??= [];
        Entries ??= [];
        SavedEstates ??= [];
        SavedEstates.RemoveAll(static e => e == null);

        foreach (var estate in SavedEstates)
        {
            if (string.IsNullOrWhiteSpace(estate.Id))
            {
                estate.Id = Guid.NewGuid().ToString("N");
            }

            if (!Enum.IsDefined(estate.Kind))
            {
                estate.Kind = EstateKind.Personal;
            }

            estate.Label ??= string.Empty;
            estate.HousingWard = Math.Clamp(estate.HousingWard, 0, 30);
            estate.Plot = Math.Clamp(estate.Plot, 0, 60);
        }

        if (Groups.Count == 0)
        {
            Groups.Add(DefaultGroupName);
            Groups.Add("常用NPC");
            Groups.Add("采集点");
            Groups.Add("任务点");
        }

        // Remove blank or duplicate groups while preserving order.
        var deduped = new List<string>(Groups.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in Groups)
        {
            var g = raw?.Trim();
            if (!string.IsNullOrEmpty(g) && seen.Add(g))
            {
                deduped.Add(g);
            }
        }

        if (deduped.Count == 0)
        {
            deduped.Add(DefaultGroupName);
        }

        Groups = deduped;

        foreach (var entry in Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                entry.Id = Guid.NewGuid().ToString("N");
            }

            if (string.IsNullOrWhiteSpace(entry.Group) || !Groups.Contains(entry.Group))
            {
                entry.Group = Groups[0];
            }

            entry.Name ??= string.Empty;
            entry.ZoneName ??= string.Empty;
            entry.TargetObjectName ??= string.Empty;
            entry.Notes ??= string.Empty;
            entry.HousingWard = Math.Clamp(entry.HousingWard, 0, 30);
            entry.HousingPlot = Math.Clamp(entry.HousingPlot, 0, 60);
        }

        if (ActiveLotteryPlot != null)
        {
            ActiveLotteryPlot.Ward = Math.Clamp(ActiveLotteryPlot.Ward, 0, 30);
            ActiveLotteryPlot.Plot = Math.Clamp(ActiveLotteryPlot.Plot, 0, 60);
            ActiveLotteryPlot.SizeLabel ??= string.Empty;
            ActiveLotteryPlot.TicketNumber ??= string.Empty;
            ActiveLotteryPlot.UsageLabel ??= string.Empty;
            if (ActiveLotteryPlot.Plot > 0)
            {
                ActiveLotteryPlot.Subdivision = ActiveLotteryPlot.Plot > 30;
            }

            if (!ActiveLotteryPlot.IsConfigured)
            {
                ActiveLotteryPlot = null;
            }
        }

        QuickBarColumns = Math.Clamp(QuickBarColumns, 1, 8);
        QuickBarAlpha = Math.Clamp(QuickBarAlpha, 0.25f, 1.0f);
        MountDistanceThreshold = Math.Clamp(MountDistanceThreshold, 5f, 150f);
        InteractDistance = Math.Clamp(InteractDistance, 1.5f, 8.0f);
        LogPanelHeight = Math.Clamp(LogPanelHeight, 85f, 1200f);
        ThemePresetIndex = Math.Clamp(ThemePresetIndex, 0, 9);
        CustomAccentR = Math.Clamp(CustomAccentR, 0f, 1f);
        CustomAccentG = Math.Clamp(CustomAccentG, 0f, 1f);
        CustomAccentB = Math.Clamp(CustomAccentB, 0f, 1f);
        CustomBgR = Math.Clamp(CustomBgR, 0f, 1f);
        CustomBgG = Math.Clamp(CustomBgG, 0f, 1f);
        CustomBgB = Math.Clamp(CustomBgB, 0f, 1f);
        UiFontScale = Math.Clamp(UiFontScale, 0.75f, 1.80f);
        EstateShortcutMaxDistance = Math.Clamp(EstateShortcutMaxDistance, 20f, 400f);
        if (!Enum.IsDefined(ManualControlMode))
        {
            ManualControlMode = ManualControlBehavior.StopNavigation;
        }

        if (!Enum.IsDefined(NavBackend))
        {
            NavBackend = NavBackendKind.Auto;
        }
    }

    public void MigrateCoordinatesIfNeeded(ZoneResolver resolver)
    {
        if (Version >= 3)
        {
            return;
        }

        if (Version < 2)
        {
            foreach (var entry in Entries)
            {
                var zone = resolver.GetZoneByMapId(entry.MapId) ?? resolver.GetZoneByTerritory(entry.TerritoryTypeId);
                if (zone == null || zone.SizeFactor == 100)
                {
                    continue;
                }

                if (entry.HasExactWorldY)
                {
                    var oldAutoPosName = $"{entry.ZoneName} ({entry.MapX:F1}, {entry.MapY:F1})";
                    var (newMapX, newMapY) = ZoneResolver.WorldToMapCoords(entry.WorldX, entry.WorldZ, zone.SizeFactor, zone.OffsetX, zone.OffsetY);
                    if (string.Equals(entry.Name, oldAutoPosName, StringComparison.Ordinal))
                    {
                        entry.Name = $"{entry.ZoneName} ({newMapX:F1}, {newMapY:F1})";
                    }

                    entry.MapX = newMapX;
                    entry.MapY = newMapY;
                }
                else
                {
                    var (newWx, newWz) = ZoneResolver.MapToWorldCoords(entry.MapX, entry.MapY, zone.SizeFactor, zone.OffsetX, zone.OffsetY);
                    entry.WorldX = newWx;
                    entry.WorldZ = newWz;
                }
            }

            Version = 2;
        }

        if (Version < 3)
        {
            if (MathF.Abs(InteractDistance - 3.5f) < 0.05f)
            {
                InteractDistance = 4.2f;
            }

            Version = 3;
        }

        Save();
    }

    public void Save()
    {
        EnsureDefaults();
        _pluginInterface?.SavePluginConfig(this);
    }

    public static Configuration Load(IDalamudPluginInterface pluginInterface)
    {
        var config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);
        return config;
    }
}
