using System.Numerics;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Lumina.Excel.Sheets;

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

public sealed class ZoneResolver
{
    private const byte MapMarkerAetheryteDataType = 3;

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
                zone.TerritoryTypeId.ToString().Contains(trimmed, StringComparison.Ordinal))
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
                if (marker.DataType != MapMarkerAetheryteDataType)
                {
                    continue;
                }

                var dataKeyRowId = ExtractDataKeyRowId(marker.DataKey);
                if (dataKeyRowId != row.RowId)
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
            var aetheryteTerritories = new HashSet<uint>();
            var aetheryteSheet = _dataManager.GetExcelSheet<Aetheryte>();
            if (aetheryteSheet != null)
            {
                foreach (var ae in aetheryteSheet)
                {
                    if (ae.RowId != 0 && ae.IsAetheryte && !ae.Invisible && ae.Territory.RowId != 0)
                    {
                        aetheryteTerritories.Add(ae.Territory.RowId);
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

                    // Keep zones with an aetheryte, or public overworld / city / housing territories (intended use 0, 1, 13, 14, 15, 21, etc.).
                    var intendedUse = row.TerritoryIntendedUse.RowId;
                    var hasAetheryte = aetheryteTerritories.Contains(row.RowId);
                    if (!hasAetheryte && intendedUse is not (0 or 1 or 13 or 14 or 15 or 19 or 21 or 23 or 41 or 44 or 47))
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

            // Sort: zones with aetherytes first, then alphabetically by name.
            zones.Sort((a, b) =>
            {
                var aeA = aetheryteTerritories.Contains(a.TerritoryTypeId) ? 0 : 1;
                var aeB = aetheryteTerritories.Contains(b.TerritoryTypeId) ? 0 : 1;
                var cmp = aeA.CompareTo(aeB);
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
