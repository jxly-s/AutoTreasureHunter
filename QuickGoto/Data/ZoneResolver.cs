using System.Numerics;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using QuickGoto.IPC;

namespace QuickGoto.Data;

public sealed record ZoneMapInfo(
    uint TerritoryTypeId,
    uint MapId,
    string ZoneName,
    ushort SizeFactor,
    short OffsetX,
    short OffsetY);

public sealed record NearestAetheryteResult(
    uint AetheryteId,
    string Name,
    Vector3 Position,
    float Distance);

public sealed record FlagMarkerResult(
    uint TerritoryTypeId,
    uint MapId,
    string ZoneName,
    float MapX,
    float MapY,
    float WorldX,
    float WorldZ);

public enum TeleportRouteKind
{
    DirectAetheryte,
    MasterThenAethernet,
    LifestreamCommand,
}

public sealed record TeleportRoute(
    TeleportRouteKind Kind,
    uint AetheryteId,
    string AetheryteName,
    uint MasterAetheryteId,
    uint MasterTerritoryId,
    string MasterName,
    Vector3 MasterPosition,
    uint ShardAetheryteId,
    string ShardName,
    string LifestreamCommand,
    string Description,
    byte AetheryteSubIndex = 0);

public sealed class ZoneResolver
{
    private const byte MapMarkerAetheryteDataType = 3;
    private const byte MapMarkerAethernetDataType = 4;

    public static readonly IReadOnlyDictionary<uint, string> SpecialLifestreamRoutes = new Dictionary<uint, string>
    {
        [886] = "firmament",
        [1237] = "cosmic",
        [1055] = "island",
        [1252] = "occult s",
        [1346] = "occult",
        [339] = "mist w1",
        [340] = "lavender w1",
        [341] = "goblet w1",
        [641] = "shirogane w1",
        [979] = "empyreum w1",
    };

    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private List<ZoneMapInfo>? _cachedZones;
    private Dictionary<uint, ZoneMapInfo>? _zoneByTerritory;
    private Dictionary<uint, ZoneMapInfo>? _zoneByMapId;

    public ZoneResolver()
        : this(Svc.Data, Svc.Log)
    {
    }

    public ZoneResolver(IDataManager dataManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(log);
        _dataManager = dataManager;
        _log = log;
    }

    public IReadOnlyList<ZoneMapInfo> GetAllZones()
    {
        EnsureZonesLoaded();
        return _cachedZones!;
    }

    public IReadOnlyList<ZoneMapInfo> SearchZones(string query, int limit = 60)
    {
        EnsureZonesLoaded();
        var list = _cachedZones!;
        if (string.IsNullOrWhiteSpace(query))
        {
            return list.Take(limit).ToList();
        }

        var trimmed = query.Trim();
        var matches = new List<ZoneMapInfo>(Math.Min(limit, 32));
        foreach (var zone in list)
        {
            if (zone.ZoneName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(zone.TerritoryTypeId.ToString(), trimmed, StringComparison.Ordinal))
            {
                matches.Add(zone);
                if (matches.Count >= limit)
                {
                    break;
                }
            }
        }

        return matches;
    }

    public ZoneMapInfo? GetZoneByTerritory(uint territoryId)
    {
        if (territoryId == 0)
        {
            return null;
        }

        EnsureZonesLoaded();
        return _zoneByTerritory!.TryGetValue(territoryId, out var info) ? info : null;
    }

    public ZoneMapInfo? GetZoneByMapId(uint mapId)
    {
        if (mapId == 0)
        {
            return null;
        }

        EnsureZonesLoaded();
        return _zoneByMapId!.TryGetValue(mapId, out var info) ? info : null;
    }

    public string GetZoneName(uint territoryId)
    {
        var info = GetZoneByTerritory(territoryId);
        if (info != null && !string.IsNullOrWhiteSpace(info.ZoneName))
        {
            return info.ZoneName;
        }

        try
        {
            var territorySheet = _dataManager.GetExcelSheet<TerritoryType>();
            if (territorySheet != null && territorySheet.TryGetRow(territoryId, out var row))
            {
                if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
                {
                    var text = row.PlaceName.Value.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }

                var fallback = row.Name.ToString();
                if (!string.IsNullOrWhiteSpace(fallback))
                {
                    return fallback;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"GetZoneName failed for TerritoryId={territoryId}.");
        }

        return $"Zone#{territoryId}";
    }

    public unsafe ZoneMapInfo? GetCurrentZoneInfo(uint territoryId)
    {
        try
        {
            var agent = AgentMap.Instance();
            if (agent != null && agent->CurrentMapId != 0)
            {
                var byMapId = GetZoneByMapId(agent->CurrentMapId);
                if (byMapId != null)
                {
                    return byMapId;
                }

                var mapSheet = _dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>();
                if (mapSheet != null && mapSheet.TryGetRow(agent->CurrentMapId, out var mapRow))
                {
                    var zoneName = mapRow.PlaceName.RowId != 0 && mapRow.PlaceName.IsValid
                        ? mapRow.PlaceName.Value.Name.ToString()
                        : GetZoneName(territoryId);
                    if (string.IsNullOrWhiteSpace(zoneName))
                    {
                        zoneName = GetZoneName(territoryId);
                    }

                    return new ZoneMapInfo(
                        TerritoryTypeId: territoryId != 0 ? territoryId : mapRow.TerritoryType.RowId,
                        MapId: agent->CurrentMapId,
                        ZoneName: zoneName,
                        SizeFactor: mapRow.SizeFactor == 0 ? (ushort)100 : mapRow.SizeFactor,
                        OffsetX: mapRow.OffsetX,
                        OffsetY: mapRow.OffsetY);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"GetCurrentZoneInfo failed for TerritoryId={territoryId}.");
        }

        return GetZoneByTerritory(territoryId);
    }

    public static (float MapX, float MapY) WorldToMapCoords(float worldX, float worldZ, ushort sizeFactor, short offsetX, short offsetY)
    {
        var scale = sizeFactor / 100.0f;
        if (scale <= 0.001f)
        {
            scale = 1.0f;
        }

        var mapX = (41.0f / scale) * (((worldX + offsetX) * scale + 1024.0f) / 2048.0f) + 1.0f;
        var mapY = (41.0f / scale) * (((worldZ + offsetY) * scale + 1024.0f) / 2048.0f) + 1.0f;
        return (MathF.Round(mapX, 2), MathF.Round(mapY, 2));
    }

    public static (float WorldX, float WorldZ) MapToWorldCoords(float mapX, float mapY, ushort sizeFactor, short offsetX, short offsetY)
    {
        var scale = sizeFactor / 100.0f;
        if (scale <= 0.001f)
        {
            scale = 1.0f;
        }

        var worldX = (((mapX - 1.0f) * scale / 41.0f - 0.5f) * 2048.0f) / scale - offsetX;
        var worldZ = (((mapY - 1.0f) * scale / 41.0f - 0.5f) * 2048.0f) / scale - offsetY;
        return (worldX, worldZ);
    }

    public (float MapX, float MapY) WorldToMapCoords(uint territoryId, float worldX, float worldZ)
    {
        var info = GetZoneByTerritory(territoryId);
        if (info == null)
        {
            return (0f, 0f);
        }

        return WorldToMapCoords(worldX, worldZ, info.SizeFactor, info.OffsetX, info.OffsetY);
    }

    public (float WorldX, float WorldZ) MapToWorldCoords(uint territoryId, float mapX, float mapY)
    {
        var info = GetZoneByTerritory(territoryId);
        if (info == null)
        {
            return (0f, 0f);
        }

        return MapToWorldCoords(mapX, mapY, info.SizeFactor, info.OffsetX, info.OffsetY);
    }

    public unsafe bool TryGetFlagMarker(out FlagMarkerResult? marker)
    {
        marker = null;
        try
        {
            var agent = AgentMap.Instance();
            if (agent == null)
            {
                return false;
            }

            foreach (ref readonly var flag in agent->FlagMapMarkers)
            {
                if (flag.TerritoryId == 0 && flag.MapId == 0)
                {
                    continue;
                }

                if (float.IsNaN(flag.XFloat) || float.IsNaN(flag.YFloat) ||
                    float.IsInfinity(flag.XFloat) || float.IsInfinity(flag.YFloat))
                {
                    continue;
                }

                var territoryId = flag.TerritoryId;
                var mapId = flag.MapId;
                if (territoryId == 0 && mapId != 0)
                {
                    territoryId = GetZoneByMapId(mapId)?.TerritoryTypeId ?? 0;
                }

                if (territoryId == 0)
                {
                    continue;
                }

                var zone = GetZoneByMapId(mapId) ?? GetZoneByTerritory(territoryId);
                var worldX = flag.XFloat;
                var worldZ = flag.YFloat;
                var mapX = 0f;
                var mapY = 0f;
                var zoneName = zone?.ZoneName ?? GetZoneName(territoryId);

                if (zone != null)
                {
                    (mapX, mapY) = WorldToMapCoords(worldX, worldZ, zone.SizeFactor, zone.OffsetX, zone.OffsetY);
                }

                marker = new FlagMarkerResult(territoryId, mapId != 0 ? mapId : zone?.MapId ?? 0, zoneName, mapX, mapY, worldX, worldZ);
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "TryGetFlagMarker failed.");
            return false;
        }
    }

    public static bool IsResidentialTerritory(uint territoryId) =>
        territoryId is 339 or 340 or 341 or 641 or 979;

    public static bool TryGetResidentialKeyword(uint territoryId, out string keyword)
    {
        keyword = territoryId switch
        {
            339 => "mist",
            340 => "lavender",
            341 => "goblet",
            641 => "shirogane",
            979 => "empyreum",
            _ => string.Empty,
        };
        return !string.IsNullOrEmpty(keyword);
    }

    public static string FormatZoneWithWard(string zoneName, uint territoryId, int housingWard, bool housingSubdivision)
    {
        if (IsResidentialTerritory(territoryId) && housingWard > 0)
        {
            return $"{zoneName} {housingWard}区{(housingSubdivision ? "扩展" : string.Empty)}";
        }

        return zoneName;
    }

    public static string GetEstateKindLabel(EstateKind kind) => kind switch
    {
        EstateKind.Personal => "个人房屋",
        EstateKind.FreeCompany => "部队房屋",
        EstateKind.Apartment => "公寓",
        EstateKind.Shared => "共享房屋",
        _ => "个人房屋",
    };

    private static bool TryParseResidentialEstateInfo(
        in TeleportInfo info,
        out EstateKind kind,
        out int ward,
        out int plot,
        out bool subdivision)
    {
        kind = EstateKind.Personal;
        ward = 0;
        plot = 0;
        subdivision = false;

        if (info.AetheryteId == 0 || !IsResidentialTerritory(info.TerritoryId))
        {
            return false;
        }

        if (info.IsSharedHouse)
        {
            kind = EstateKind.Shared;
        }
        else if (info.IsApartment || info.EstateType is EstateType.ApartmentBuilding or EstateType.ApartmentRoom)
        {
            kind = EstateKind.Apartment;
        }
        else if (info.EstateType == EstateType.FreeCompanyEstate)
        {
            kind = EstateKind.FreeCompany;
        }
        else
        {
            kind = EstateKind.Personal;
        }

        if (info.IsSharedHouse)
        {
            ward = info.Ward;
            plot = info.Plot;
            subdivision = plot > 30;
        }
        else if (info.HouseId.Id != 0)
        {
            ward = info.HouseId.WardIndex + 1;
            if (kind == EstateKind.Apartment)
            {
                subdivision = info.HouseId.ApartmentDivision == 1;
            }
            else
            {
                plot = info.HouseId.PlotIndex + 1;
                subdivision = plot > 30;
            }
        }

        ward = Math.Clamp(ward, 0, 30);
        plot = Math.Clamp(plot, 0, 60);
        return true;
    }

    public string BuildEstateLabel(EstateKind kind, uint territoryId, int ward, bool subdivision, int plot)
    {
        var kindLabel = GetEstateKindLabel(kind);
        var zoneName = GetZoneName(territoryId);
        if (ward > 0 && plot > 0)
        {
            return $"{kindLabel} · {zoneName} {ward}区{(subdivision ? "扩展 " : " ")}{plot}号";
        }

        if (ward > 0)
        {
            return $"{kindLabel} · {zoneName} {ward}区{(subdivision ? "扩展" : string.Empty)}";
        }

        return $"{kindLabel} · {zoneName}";
    }

    public unsafe int SyncOwnedEstatesFromGame(Configuration config, LifestreamIpc lifestream)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(lifestream);

        try
        {
            var telepo = Telepo.Instance();
            if (telepo == null)
            {
                return 0;
            }

            if (telepo->TeleportList.Count == 0)
            {
                _ = telepo->UpdateAetheryteList();
            }

            config.SavedEstates ??= [];
            var matchedIds = new HashSet<string>(StringComparer.Ordinal);
            var changed = false;
            var totalFound = 0;

            foreach (var info in telepo->TeleportList)
            {
                if (!TryParseResidentialEstateInfo(in info, out var kind, out var ward, out var plot, out var subdivision))
                {
                    continue;
                }

                totalFound++;

                var existing = config.SavedEstates.FirstOrDefault(
                    e => !matchedIds.Contains(e.Id) &&
                         e.AetheryteId == info.AetheryteId &&
                         e.SubIndex == info.SubIndex);

                existing ??= config.SavedEstates.FirstOrDefault(
                    e => !matchedIds.Contains(e.Id) &&
                         e.Kind == kind &&
                         e.TerritoryTypeId == info.TerritoryId &&
                         e.HousingWard == ward &&
                         e.Plot == plot);

                if (existing == null && ward > 0)
                {
                    existing = config.SavedEstates.FirstOrDefault(
                        e => !matchedIds.Contains(e.Id) &&
                             e.Kind == kind &&
                             e.TerritoryTypeId == info.TerritoryId &&
                             e.HousingWard == ward &&
                             e.Plot == 0 &&
                             e.HousingSubdivision == subdivision);
                }

                var defaultLabel = BuildEstateLabel(kind, info.TerritoryId, ward, subdivision, plot);

                if (existing == null)
                {
                    existing = new SavedEstateAnchor
                    {
                        Kind = kind,
                        Label = defaultLabel,
                        AetheryteId = info.AetheryteId,
                        SubIndex = info.SubIndex,
                        TerritoryTypeId = info.TerritoryId,
                        HousingWard = ward,
                        HousingSubdivision = subdivision,
                        Plot = plot,
                    };
                    config.SavedEstates.Add(existing);
                    changed = true;
                }
                else
                {
                    var metaChanged =
                        existing.Kind != kind ||
                        existing.AetheryteId != info.AetheryteId ||
                        existing.SubIndex != info.SubIndex ||
                        existing.TerritoryTypeId != info.TerritoryId ||
                        existing.HousingWard != ward ||
                        existing.HousingSubdivision != subdivision ||
                        (plot > 0 && existing.Plot != plot);

                    if (metaChanged || string.IsNullOrWhiteSpace(existing.Label))
                    {
                        existing.Kind = kind;
                        existing.AetheryteId = info.AetheryteId;
                        existing.SubIndex = info.SubIndex;
                        existing.TerritoryTypeId = info.TerritoryId;
                        existing.HousingWard = ward;
                        existing.HousingSubdivision = subdivision;
                        if (plot > 0)
                        {
                            existing.Plot = plot;
                        }

                        existing.Label = defaultLabel;
                        changed = true;
                    }
                }

                matchedIds.Add(existing.Id);

                if (!existing.HasWorldPosition && plot is >= 1 and <= 60)
                {
                    var entrance = lifestream.GetPlotEntrance(info.TerritoryId, plot - 1);
                    if (entrance.HasValue)
                    {
                        var pos = entrance.Value;
                        var (mapX, mapY) = WorldToMapCoords(info.TerritoryId, pos.X, pos.Z);
                        existing.WorldX = pos.X;
                        existing.WorldY = pos.Y;
                        existing.WorldZ = pos.Z;
                        existing.MapX = mapX;
                        existing.MapY = mapY;
                        existing.HasWorldPosition = true;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                config.Save();
            }

            return totalFound;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "SyncOwnedEstatesFromGame failed.");
            return 0;
        }
    }

    public unsafe bool TryFindOwnedEstateTeleportMatch(
        uint territoryId,
        int ward,
        bool subdivision,
        EstateKind preferredKind,
        out uint aetheryteId,
        out byte subIndex)
    {
        aetheryteId = 0;
        subIndex = 0;

        if (!IsResidentialTerritory(territoryId))
        {
            return false;
        }

        try
        {
            var telepo = Telepo.Instance();
            if (telepo == null)
            {
                return false;
            }

            if (telepo->TeleportList.Count == 0)
            {
                _ = telepo->UpdateAetheryteList();
            }

            uint fallbackId = 0;
            byte fallbackSub = 0;
            var bestScore = -1;

            foreach (var info in telepo->TeleportList)
            {
                if (info.TerritoryId != territoryId ||
                    !TryParseResidentialEstateInfo(in info, out var kind, out var parsedWard, out _, out var parsedSub))
                {
                    continue;
                }

                var wardMatches = ward <= 0 || parsedWard <= 0 || parsedWard == ward;
                if (!wardMatches)
                {
                    continue;
                }

                var subMatches = ward <= 0 || parsedWard <= 0 || parsedSub == subdivision;
                var score = 0;
                if (kind == preferredKind)
                {
                    score += 100;
                }

                if (ward > 0 && parsedWard == ward)
                {
                    score += 20;
                }

                if (subMatches)
                {
                    score += 10;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    fallbackId = info.AetheryteId;
                    fallbackSub = info.SubIndex;
                }
            }

            if (fallbackId != 0)
            {
                aetheryteId = fallbackId;
                subIndex = fallbackSub;
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"TryFindOwnedEstateTeleportMatch failed for TerritoryId={territoryId}, Ward={ward}.");
        }

        return false;
    }

    public unsafe bool TryGetNativeEstateTeleport(
        EstateKind kind,
        out uint aetheryteId,
        out byte subIndex,
        out string description)
    {
        aetheryteId = 0;
        subIndex = 0;
        description = string.Empty;

        try
        {
            var telepo = Telepo.Instance();
            if (telepo == null)
            {
                return false;
            }

            if (telepo->TeleportList.Count == 0)
            {
                _ = telepo->UpdateAetheryteList();
            }

            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var info in telepo->TeleportList)
                {
                    if (!TryParseResidentialEstateInfo(in info, out var parsedKind, out var ward, out var plot, out var subdivision) ||
                        parsedKind != kind)
                    {
                        continue;
                    }

                    aetheryteId = info.AetheryteId;
                    subIndex = info.SubIndex;
                    description = BuildEstateLabel(parsedKind, info.TerritoryId, ward, subdivision, plot);
                    return true;
                }

                if (pass == 0)
                {
                    _ = telepo->UpdateAetheryteList();
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"TryGetNativeEstateTeleport failed for Kind={kind}.");
        }

        return false;
    }

    public SavedEstateAnchor? FindBestNearbyEstate(
        Configuration config,
        uint territoryId,
        Vector3 targetPos,
        int targetWard,
        bool targetSubdivision,
        out float distance)
    {
        distance = float.MaxValue;
        if (config == null || !config.EnableEstateShortcut || !IsResidentialTerritory(territoryId))
        {
            return null;
        }

        var maxDist = Math.Clamp(config.EstateShortcutMaxDistance, 20f, 400f);
        var targetXz = new Vector2(targetPos.X, targetPos.Z);
        SavedEstateAnchor? best = null;

        foreach (var estate in config.SavedEstates)
        {
            if (estate == null ||
                !estate.HasWorldPosition ||
                estate.AetheryteId == 0 ||
                estate.TerritoryTypeId != territoryId)
            {
                continue;
            }

            if (targetWard > 0 && (estate.HousingWard != targetWard || estate.HousingSubdivision != targetSubdivision))
            {
                continue;
            }

            var dist = Vector2.Distance(new Vector2(estate.WorldX, estate.WorldZ), targetXz);
            if (dist <= maxDist && dist < distance)
            {
                distance = dist;
                best = estate;
            }
        }

        return best;
    }

    public string FormatLotteryPlotLabel(SavedLotteryPlot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        var zoneName = GetZoneName(plot.TerritoryTypeId);
        var division = (plot.Plot > 0 ? plot.Plot > 30 : plot.Subdivision) ? "扩建区" : "主区";
        var baseText = plot.Plot > 0
            ? $"{zoneName} {plot.Ward}区 {division} {plot.Plot}号"
            : $"{zoneName} {plot.Ward}区 {division}";
        return string.IsNullOrWhiteSpace(plot.SizeLabel)
            ? baseText
            : $"{baseText} [{plot.SizeLabel.Trim()}]";
    }

    public string? FindMainDivisionAethernetName(uint territoryId)
    {
        if (territoryId == 0)
        {
            return null;
        }

        try
        {
            var sheet = _dataManager.GetExcelSheet<HousingAethernet>();
            if (sheet == null)
            {
                return null;
            }

            var rows = new List<HousingAethernet>();
            foreach (var row in sheet)
            {
                if (row.RowId != 0 && row.TerritoryType.RowId == territoryId)
                {
                    rows.Add(row);
                }
            }

            if (rows.Count == 0)
            {
                return null;
            }

            rows.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            foreach (var row in rows)
            {
                if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
                {
                    var name = row.PlaceName.Value.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name.Trim();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"FindMainDivisionAethernetName failed for TerritoryId={territoryId}.");
        }

        return null;
    }

    public string? FindSubdivisionAethernetName(uint territoryId)
    {
        if (territoryId == 0)
        {
            return null;
        }

        try
        {
            var sheet = _dataManager.GetExcelSheet<HousingAethernet>();
            if (sheet == null)
            {
                return null;
            }

            var rows = new List<HousingAethernet>();
            foreach (var row in sheet)
            {
                if (row.RowId != 0 && row.TerritoryType.RowId == territoryId)
                {
                    rows.Add(row);
                }
            }

            if (rows.Count == 0)
            {
                return null;
            }

            rows.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            var halfCount = rows.Count / 2;
            foreach (var row in rows)
            {
                if (row.Order < halfCount)
                {
                    continue;
                }

                if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
                {
                    var name = row.PlaceName.Value.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name.Trim();
                    }
                }
            }

            for (var i = halfCount; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
                {
                    var name = row.PlaceName.Value.Name.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name.Trim();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"FindSubdivisionAethernetName failed for TerritoryId={territoryId}.");
        }

        return null;
    }

    public TeleportRoute? ResolveTeleportRoute(
        uint territoryId,
        Vector3 targetPos,
        int housingWard = 0,
        bool housingSubdivision = false,
        Configuration? config = null,
        int housingPlot = 0)
    {
        if (territoryId == 0)
        {
            return null;
        }

        if (IsResidentialTerritory(territoryId) && config != null)
        {
            var estate = FindBestNearbyEstate(config, territoryId, targetPos, housingWard, housingSubdivision, out var dist);
            if (estate != null)
            {
                var estateLabel = string.IsNullOrWhiteSpace(estate.Label)
                    ? GetEstateKindLabel(estate.Kind)
                    : estate.Label;
                return new TeleportRoute(
                    Kind: TeleportRouteKind.DirectAetheryte,
                    AetheryteId: estate.AetheryteId,
                    AetheryteName: estateLabel,
                    MasterAetheryteId: 0,
                    MasterTerritoryId: 0,
                    MasterName: string.Empty,
                    MasterPosition: Vector3.Zero,
                    ShardAetheryteId: 0,
                    ShardName: string.Empty,
                    LifestreamCommand: string.Empty,
                    Description: $"自家房屋直传：{estateLabel}（距目标 {dist:F0}m）",
                    AetheryteSubIndex: estate.SubIndex);
            }
        }

        if (IsResidentialTerritory(territoryId) &&
            housingWard is >= 1 and <= 30 &&
            TryGetResidentialKeyword(territoryId, out var kw))
        {
            string housingCmd;
            string desc;
            if (housingPlot is >= 1 and <= 60)
            {
                housingCmd = $"{kw} w{housingWard} p{housingPlot}";
                var divLabel = housingPlot > 30 ? "扩建区" : "主区";
                desc = $"住宅区定向：{housingWard}区 {divLabel} {housingPlot}号 (/li {housingCmd})";
            }
            else if (housingSubdivision)
            {
                var subShard = FindSubdivisionAethernetName(territoryId);
                housingCmd = !string.IsNullOrWhiteSpace(subShard)
                    ? $"{kw} w{housingWard} {subShard}"
                    : $"{kw} w{housingWard}";
                desc = $"住宅区定向：{housingWard}区 扩建区 (/li {housingCmd})";
            }
            else
            {
                var mainShard = FindMainDivisionAethernetName(territoryId);
                housingCmd = !string.IsNullOrWhiteSpace(mainShard)
                    ? $"{kw} w{housingWard} {mainShard}"
                    : $"{kw} w{housingWard}";
                desc = $"住宅区定向：{housingWard}区 主区 (/li {housingCmd})";
            }

            return new TeleportRoute(
                Kind: TeleportRouteKind.LifestreamCommand,
                AetheryteId: 0,
                AetheryteName: string.Empty,
                MasterAetheryteId: 0,
                MasterTerritoryId: 0,
                MasterName: string.Empty,
                MasterPosition: Vector3.Zero,
                ShardAetheryteId: 0,
                ShardName: string.Empty,
                LifestreamCommand: housingCmd,
                Description: desc);
        }

        var direct = FindNearestAetheryte(territoryId, targetPos);
        if (direct != null)
        {
            return new TeleportRoute(
                Kind: TeleportRouteKind.DirectAetheryte,
                AetheryteId: direct.AetheryteId,
                AetheryteName: direct.Name,
                MasterAetheryteId: 0,
                MasterTerritoryId: 0,
                MasterName: string.Empty,
                MasterPosition: Vector3.Zero,
                ShardAetheryteId: 0,
                ShardName: string.Empty,
                LifestreamCommand: string.Empty,
                Description: $"以太之光：{direct.Name}");
        }

        try
        {
            var aetheryteSheet = _dataManager.GetExcelSheet<Aetheryte>();
            if (aetheryteSheet != null)
            {
                var mastersByGroup = new Dictionary<uint, Aetheryte>();
                foreach (var row in aetheryteSheet)
                {
                    if (row.RowId == 0 || !row.IsAetheryte || row.AethernetGroup == 0)
                    {
                        continue;
                    }

                    var groupKey = (uint)row.AethernetGroup;
                    if (!mastersByGroup.TryGetValue(groupKey, out var existing) || (existing.Invisible && !row.Invisible))
                    {
                        mastersByGroup[groupKey] = row;
                    }
                }

                var usePlanarDistance = MathF.Abs(targetPos.Y) < 0.001f;
                var targetXz = new Vector2(targetPos.X, targetPos.Z);
                Aetheryte? bestShard = null;
                Aetheryte bestMaster = default;
                var bestDist = float.MaxValue;

                foreach (var row in aetheryteSheet)
                {
                    // Never filter row.Invisible here: shards such as Phantom Village (#239), Gangos (#163),
                    // Dravanian Hinterlands (#91/#92), and Airship Landings (#93) have Invisible == true.
                    if (row.RowId == 0 || row.IsAetheryte || row.AethernetGroup == 0 || row.Territory.RowId != territoryId)
                    {
                        continue;
                    }

                    if (!mastersByGroup.TryGetValue((uint)row.AethernetGroup, out var master) || master.RowId == 0)
                    {
                        continue;
                    }

                    var hasPos = TryGetAetherytePositionFromLevels(row, out var shardPos)
                                 || TryGetAetherytePositionFromMapMarker(row, out shardPos);
                    var dist = hasPos
                        ? (usePlanarDistance || MathF.Abs(shardPos.Y) < 0.001f
                            ? Vector2.Distance(new Vector2(shardPos.X, shardPos.Z), targetXz)
                            : Vector3.Distance(shardPos, targetPos))
                        : float.MaxValue;

                    if (bestShard.HasValue && dist >= bestDist)
                    {
                        continue;
                    }

                    bestShard = row;
                    bestMaster = master;
                    bestDist = dist;
                }

                if (bestShard.HasValue)
                {
                    var shard = bestShard.Value;
                    var shardName = ExtractAethernetShardName(shard);
                    var masterName = ExtractAetheryteName(bestMaster);
                    var hasMasterPos = TryGetAetherytePositionFromLevels(bestMaster, out var masterPos)
                                       || TryGetAetherytePositionFromMapMarker(bestMaster, out masterPos);

                    return new TeleportRoute(
                        Kind: TeleportRouteKind.MasterThenAethernet,
                        AetheryteId: 0,
                        AetheryteName: string.Empty,
                        MasterAetheryteId: bestMaster.RowId,
                        MasterTerritoryId: bestMaster.Territory.RowId,
                        MasterName: masterName,
                        MasterPosition: hasMasterPos ? masterPos : Vector3.Zero,
                        ShardAetheryteId: shard.RowId,
                        ShardName: shardName,
                        LifestreamCommand: string.Empty,
                        Description: $"主城中转：{masterName} -> {shardName}");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"ResolveTeleportRoute aethernet scan failed for TerritoryId={territoryId}.");
        }

        if (SpecialLifestreamRoutes.TryGetValue(territoryId, out var cmd) && !string.IsNullOrWhiteSpace(cmd))
        {
            return new TeleportRoute(
                Kind: TeleportRouteKind.LifestreamCommand,
                AetheryteId: 0,
                AetheryteName: string.Empty,
                MasterAetheryteId: 0,
                MasterTerritoryId: 0,
                MasterName: string.Empty,
                MasterPosition: Vector3.Zero,
                ShardAetheryteId: 0,
                ShardName: string.Empty,
                LifestreamCommand: cmd,
                Description: $"Lifestream 指令：/li {cmd}");
        }

        return null;
    }

    public NearestAetheryteResult? FindNearestAetheryte(uint territoryId, Vector3 targetPos)
    {
        if (territoryId == 0)
        {
            return null;
        }

        try
        {
            var aetheryteSheet = _dataManager.GetExcelSheet<Aetheryte>();
            var usePlanarDistance = MathF.Abs(targetPos.Y) < 0.001f;
            var targetXz = new Vector2(targetPos.X, targetPos.Z);
            NearestAetheryteResult? best = null;

            if (aetheryteSheet != null)
            {
                foreach (var row in aetheryteSheet)
                {
                    if (row.RowId == 0 || !row.IsAetheryte || row.Invisible || row.Territory.RowId != territoryId)
                    {
                        continue;
                    }

                    var hasPosition = TryGetAetherytePositionFromLevels(row, out var position)
                                      || TryGetAetherytePositionFromMapMarker(row, out position);

                    var distance = hasPosition
                        ? (usePlanarDistance || MathF.Abs(position.Y) < 0.001f
                            ? Vector2.Distance(new Vector2(position.X, position.Z), targetXz)
                            : Vector3.Distance(position, targetPos))
                        : float.MaxValue;

                    if (best != null && distance >= best.Distance)
                    {
                        continue;
                    }

                    var name = ExtractAetheryteName(row);
                    best = new NearestAetheryteResult(row.RowId, name, hasPosition ? position : Vector3.Zero, distance);
                }
            }

            if (best != null)
            {
                return best;
            }

            return TryFindAetheryteViaTelepo(territoryId, targetPos, usePlanarDistance, aetheryteSheet);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"FindNearestAetheryte failed for TerritoryId={territoryId}.");
            return null;
        }
    }

    private unsafe NearestAetheryteResult? TryFindAetheryteViaTelepo(
        uint territoryId,
        Vector3 targetPos,
        bool usePlanarDistance,
        ExcelSheet<Aetheryte>? aetheryteSheet)
    {
        try
        {
            var telepo = Telepo.Instance();
            if (telepo == null)
            {
                return null;
            }

            if (telepo->TeleportList.Count == 0)
            {
                _ = telepo->UpdateAetheryteList();
            }

            var targetXz = new Vector2(targetPos.X, targetPos.Z);
            NearestAetheryteResult? best = null;

            foreach (var info in telepo->TeleportList)
            {
                if (info.AetheryteId == 0 || info.TerritoryId != territoryId)
                {
                    continue;
                }

                var name = $"Aetheryte#{info.AetheryteId}";
                var position = Vector3.Zero;
                var distance = float.MaxValue;

                if (aetheryteSheet != null && aetheryteSheet.TryGetRow(info.AetheryteId, out var row))
                {
                    name = ExtractAetheryteName(row);
                    if (TryGetAetherytePositionFromLevels(row, out var resolvedPos) ||
                        TryGetAetherytePositionFromMapMarker(row, out resolvedPos))
                    {
                        position = resolvedPos;
                        distance = usePlanarDistance || MathF.Abs(position.Y) < 0.001f
                            ? Vector2.Distance(new Vector2(position.X, position.Z), targetXz)
                            : Vector3.Distance(position, targetPos);
                    }
                }

                if (best != null && distance >= best.Distance)
                {
                    continue;
                }

                best = new NearestAetheryteResult(info.AetheryteId, name, position, distance);
            }

            return best;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"TryFindAetheryteViaTelepo failed for TerritoryId={territoryId}.");
            return null;
        }
    }

    private bool TryGetAetherytePositionFromMapMarker(Aetheryte row, out Vector3 position)
    {
        position = default;

        byte expectedDataType;
        uint expectedDataKey;
        if (row.IsAetheryte)
        {
            expectedDataType = MapMarkerAetheryteDataType;
            expectedDataKey = row.RowId;
        }
        else
        {
            if (row.AethernetName.RowId == 0)
            {
                return false;
            }

            expectedDataType = MapMarkerAethernetDataType;
            expectedDataKey = row.AethernetName.RowId;
        }

        try
        {
            Lumina.Excel.Sheets.Map mapRow;
            if (row.Map.RowId != 0 && row.Map.IsValid)
            {
                mapRow = row.Map.Value;
            }
            else if (row.Territory.RowId != 0 && row.Territory.IsValid &&
                     row.Territory.Value.Map.RowId != 0 && row.Territory.Value.Map.IsValid)
            {
                mapRow = row.Territory.Value.Map.Value;
            }
            else
            {
                return false;
            }

            if (mapRow.MapMarkerRange == 0 || mapRow.SizeFactor == 0)
            {
                return false;
            }

            var markerSheet = _dataManager.GetSubrowExcelSheet<MapMarker>();
            if (markerSheet == null || !markerSheet.TryGetRow(mapRow.MapMarkerRange, out var markerGroup))
            {
                return false;
            }

            var scale = mapRow.SizeFactor / 100f;
            if (scale <= 0.001f)
            {
                return false;
            }

            foreach (var marker in markerGroup)
            {
                if (marker.DataType != expectedDataType)
                {
                    continue;
                }

                var dataKeyRowId = ExtractDataKeyRowId(marker.DataKey);
                if (dataKeyRowId != expectedDataKey)
                {
                    continue;
                }

                var worldX = ((marker.X - 1024f) / scale) - mapRow.OffsetX;
                var worldZ = ((marker.Y - 1024f) / scale) - mapRow.OffsetY;
                if (float.IsNaN(worldX) || float.IsNaN(worldZ) ||
                    float.IsInfinity(worldX) || float.IsInfinity(worldZ))
                {
                    continue;
                }

                position = new Vector3(worldX, 0f, worldZ);
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"TryGetAetherytePositionFromMapMarker failed for AetheryteId={row.RowId}.");
        }

        return false;
    }

    private static uint ExtractDataKeyRowId(object? raw) => raw switch
    {
        uint u => u,
        ushort us => us,
        int i when i > 0 => (uint)i,
        RowRef r => r.RowId,
        _ => 0,
    };

    private static bool TryGetAetherytePositionFromLevels(Aetheryte row, out Vector3 position)
    {
        foreach (var levelRef in row.Level)
        {
            if (levelRef.RowId == 0 || !levelRef.IsValid)
            {
                continue;
            }

            var level = levelRef.Value;
            if (float.IsNaN(level.X) || float.IsNaN(level.Y) || float.IsNaN(level.Z) ||
                float.IsInfinity(level.X) || float.IsInfinity(level.Y) || float.IsInfinity(level.Z))
            {
                continue;
            }

            position = new Vector3(level.X, level.Y, level.Z);
            return true;
        }

        position = default;
        return false;
    }

    private static string ExtractAetheryteName(Aetheryte row)
    {
        if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
        {
            var placeName = row.PlaceName.Value.Name.ToString();
            if (!string.IsNullOrWhiteSpace(placeName))
            {
                return placeName;
            }
        }

        if (row.AethernetName.RowId != 0 && row.AethernetName.IsValid)
        {
            var aethernetName = row.AethernetName.Value.Name.ToString();
            if (!string.IsNullOrWhiteSpace(aethernetName))
            {
                return aethernetName;
            }
        }

        return $"Aetheryte#{row.RowId}";
    }

    private static string ExtractAethernetShardName(Aetheryte row)
    {
        if (row.AethernetName.RowId != 0 && row.AethernetName.IsValid)
        {
            var aethernetName = row.AethernetName.Value.Name.ToString();
            if (!string.IsNullOrWhiteSpace(aethernetName))
            {
                return aethernetName;
            }
        }

        if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
        {
            var placeName = row.PlaceName.Value.Name.ToString();
            if (!string.IsNullOrWhiteSpace(placeName))
            {
                return placeName;
            }
        }

        return $"Aethernet#{row.RowId}";
    }

    private void EnsureZonesLoaded()
    {
        if (_cachedZones != null && _zoneByTerritory != null && _zoneByMapId != null)
        {
            return;
        }

        var zones = new List<ZoneMapInfo>();
        var byTerritory = new Dictionary<uint, ZoneMapInfo>();
        var byMapId = new Dictionary<uint, ZoneMapInfo>();

        try
        {
            var reachableTerritories = new HashSet<uint>(SpecialLifestreamRoutes.Keys);
            var aetheryteSheet = _dataManager.GetExcelSheet<Aetheryte>();
            if (aetheryteSheet != null)
            {
                foreach (var ae in aetheryteSheet)
                {
                    if (ae.RowId == 0 || ae.Territory.RowId == 0)
                    {
                        continue;
                    }

                    if ((ae.IsAetheryte && !ae.Invisible) || (!ae.IsAetheryte && ae.AethernetGroup != 0))
                    {
                        reachableTerritories.Add(ae.Territory.RowId);
                    }
                }
            }

            var territorySheet = _dataManager.GetExcelSheet<TerritoryType>();
            if (territorySheet != null)
            {
                foreach (var row in territorySheet)
                {
                    if (row.RowId == 0 || row.Map.RowId == 0 || !row.Map.IsValid)
                    {
                        continue;
                    }

                    // Keep reachable teleport territories, or public overworld / city / housing territories.
                    var intendedUse = row.TerritoryIntendedUse.RowId;
                    var isReachable = reachableTerritories.Contains(row.RowId);
                    if (!isReachable && intendedUse is not (0 or 1 or 13 or 14 or 15 or 19 or 21 or 23 or 41 or 44 or 47))
                    {
                        continue;
                    }

                    var name = row.PlaceName.RowId != 0 && row.PlaceName.IsValid
                        ? row.PlaceName.Value.Name.ToString()
                        : string.Empty;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var map = row.Map.Value;
                    var info = new ZoneMapInfo(
                        TerritoryTypeId: row.RowId,
                        MapId: row.Map.RowId,
                        ZoneName: name,
                        SizeFactor: map.SizeFactor == 0 ? (ushort)100 : map.SizeFactor,
                        OffsetX: map.OffsetX,
                        OffsetY: map.OffsetY);

                    zones.Add(info);
                    byTerritory.TryAdd(info.TerritoryTypeId, info);
                    byMapId.TryAdd(info.MapId, info);
                }
            }

            // Sort: reachable territories first, then alphabetically by name.
            zones.Sort((a, b) =>
            {
                var reachA = reachableTerritories.Contains(a.TerritoryTypeId) ? 0 : 1;
                var reachB = reachableTerritories.Contains(b.TerritoryTypeId) ? 0 : 1;
                var cmp = reachA.CompareTo(reachB);
                return cmp != 0 ? cmp : string.Compare(a.ZoneName, b.ZoneName, StringComparison.CurrentCulture);
            });
        }
        catch (Exception ex)
        {
            _log.Error(ex, "EnsureZonesLoaded failed.");
        }

        _cachedZones = zones;
        _zoneByTerritory = byTerritory;
        _zoneByMapId = byMapId;
    }
}
