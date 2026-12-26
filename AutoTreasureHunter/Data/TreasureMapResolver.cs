using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter.Data;

public sealed record ResolvedMapTarget(
    uint TerritoryId,
    uint MapId,
    string ZoneName,
    Vector3 WorldPosition,
    uint RankId,
    ushort SpotSubKey,
    string Source);

public sealed record NearestAetheryteResult(
    uint AetheryteId,
    string Name,
    Vector3 Position,
    float Distance);

public sealed class TreasureMapResolver
{
    private const uint DefaultTreasureMapIntendedUseId = 33;
    private const byte MapMarkerAetheryteDataType = 3;

    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private uint? _cachedTreasureMapIntendedUseId;
    private Dictionary<uint, uint>? _cachedKeyItemToRank;

    public TreasureMapResolver()
        : this(Svc.Data, Svc.Log)
    {
    }

    public TreasureMapResolver(IDataManager dataManager, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(log);
        _dataManager = dataManager;
        _log = log;
    }

    public bool HasActiveDecipheredMap()
    {
        if (!TryFindActiveKeyItemMap(out var activeEventItemId, out var activeItemPtr, out _))
        {
            return false;
        }

        // If EventItemManager is accessible and explicitly reports 0 for rank or spot subkey,
        // treat as not actively deciphered; if EventItemManager is unavailable, trust KeyItems.
        if (EventItemManagerBridge.TryProbeState(activeEventItemId, activeItemPtr, out var managerAvailable, out var rankId, out var spotSubKey) &&
            managerAvailable &&
            (rankId == 0 || spotSubKey == 0))
        {
            return false;
        }

        return true;
    }

    public ResolvedMapTarget? ResolveCurrentMap()
    {
        TryResolveCurrentMap(out var target);
        return target;
    }

    public bool TryResolveCurrentMap(out ResolvedMapTarget? target)
    {
        target = null;

        // Strictly verify InventoryType.KeyItems contains an actual deciphered treasure map
        // (TreasureHuntRank.KeyItemName / InstanceMap). Without a real key item, never claim an active map.
        if (!TryFindActiveKeyItemMap(out var activeEventItemId, out var activeItemPtr, out var activeKeyItemRankId))
        {
            return false;
        }

        // Strictly rely on EventItemManager (GetTreasureHuntRank & GetTreasureSpotSubKey).
        // NEVER fall back to AgentMap.FlagMapMarkers (which are user <flag> markers, not treasure maps).
        return TryResolveViaEventItemManager(activeEventItemId, activeItemPtr, activeKeyItemRankId, out target) && target != null;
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

                    // Retain valid Aetheryte rows even when coordinates are missing (Distance = float.MaxValue),
                    // so Dawntrail / newer zones never wrongly return null.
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

    public bool IsInTreasureDungeon(uint territoryId)
    {
        if (territoryId == 0)
        {
            return false;
        }

        if (TreasureMapData.IsKnownTreasureDungeon(territoryId))
        {
            return true;
        }

        try
        {
            var territorySheet = _dataManager.GetExcelSheet<TerritoryType>();
            if (territorySheet == null || !territorySheet.TryGetRow(territoryId, out var row))
            {
                return false;
            }

            var intendedUseId = row.TerritoryIntendedUse.RowId;
            if (intendedUseId == 0)
            {
                return false;
            }

            var treasureIntendedUseId = ResolveTreasureMapIntendedUseId(territorySheet);
            return intendedUseId == treasureIntendedUseId || intendedUseId == DefaultTreasureMapIntendedUseId;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"IsInTreasureDungeon failed for TerritoryId={territoryId}.");
            return false;
        }
    }

    public uint GetActiveDecipheredMapRankId()
    {
        return TryFindActiveKeyItemMap(out _, out _, out var rankId) ? rankId : 0;
    }

    public uint GetAetheryteTerritoryId(uint aetheryteId)
    {
        if (aetheryteId == 0)
        {
            return 0;
        }

        try
        {
            var sheet = _dataManager.GetExcelSheet<Aetheryte>();
            if (sheet != null && sheet.TryGetRow(aetheryteId, out var row) && row.Territory.RowId != 0)
            {
                return row.Territory.RowId;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"GetAetheryteTerritoryId failed for AetheryteId={aetheryteId}.");
        }

        return aetheryteId switch
        {
            TreasureMapData.LimsaLominsaAetheryteId => 129,
            TreasureMapData.GridaniaAetheryteId => 132,
            TreasureMapData.UldahAetheryteId => 130,
            _ => 0,
        };
    }

    public uint GetRestockDestinationTerritoryId(TreasureRestockDestination destination)
    {
        if (destination.TryGetAetheryteId(out var aetheryteId))
        {
            var resolved = GetAetheryteTerritoryId(aetheryteId);
            if (resolved != 0)
            {
                return resolved;
            }
        }

        return destination switch
        {
            TreasureRestockDestination.LimsaLominsa => 129,
            TreasureRestockDestination.Gridania => 132,
            TreasureRestockDestination.Uldah => 130,
            _ => 0,
        };
    }

    public string GetZoneName(uint territoryId)
    {
        if (territoryId == 0)
        {
            return string.Empty;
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
            _log.Debug(ex, $"Failed to read zone name for TerritoryId={territoryId}.");
        }

        return $"Zone#{territoryId}";
    }

    private bool TryResolveViaEventItemManager(
        uint activeEventItemId,
        nint activeItemPtr,
        uint activeKeyItemRankId,
        out ResolvedMapTarget? target)
    {
        target = null;

        try
        {
            if (!EventItemManagerBridge.TryReadDecipheredTreasureSpot(
                    activeEventItemId,
                    activeItemPtr,
                    out var rankId,
                    out var spotSubKey))
            {
                return false;
            }

            // Strictly require both RankId and SpotSubKey to be non-zero.
            if (rankId == 0 || spotSubKey == 0)
            {
                return false;
            }

            if (activeKeyItemRankId != 0 && rankId != activeKeyItemRankId)
            {
                _log.Debug($"EventItemManager rankId ({rankId}) differs from KeyItem rankId ({activeKeyItemRankId}); using EventItemManager rankId.");
            }

            var spotSheet = _dataManager.GetSubrowExcelSheet<TreasureSpot>();
            if (spotSheet == null || !spotSheet.TryGetSubrow(rankId, spotSubKey, out var spot))
            {
                return false;
            }

            if (spot.Location.RowId == 0 || !spot.Location.IsValid)
            {
                return false;
            }

            var level = spot.Location.Value;
            var territoryId = level.Territory.RowId;
            if (territoryId == 0)
            {
                return false;
            }

            var mapId = level.Map.RowId != 0 ? level.Map.RowId : GetDefaultMapId(territoryId);
            var zoneName = GetZoneName(territoryId);
            var worldPos = new Vector3(level.X, level.Y, level.Z);

            target = new ResolvedMapTarget(
                TerritoryId: territoryId,
                MapId: mapId,
                ZoneName: zoneName,
                WorldPosition: worldPos,
                RankId: rankId,
                SpotSubKey: spotSubKey,
                Source: "EventItemManager");
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "EventItemManager treasure map resolution failed.");
            return false;
        }
    }

    private unsafe bool TryFindActiveKeyItemMap(out uint eventItemId, out nint itemPtr, out uint rankId)
    {
        eventItemId = 0;
        itemPtr = 0;
        rankId = 0;

        try
        {
            var inventoryManager = InventoryManager.Instance();
            if (inventoryManager == null)
            {
                return false;
            }

            var container = inventoryManager->GetInventoryContainer(InventoryType.KeyItems);
            if (container == null || !container->IsLoaded || container->Size <= 0)
            {
                return false;
            }

            var keyItemToRank = GetOrBuildKeyItemToRankMap();
            if (keyItemToRank == null || keyItemToRank.Count == 0)
            {
                return false;
            }

            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0)
                {
                    continue;
                }

                var baseItemId = slot->GetBaseItemId();
                if (keyItemToRank.TryGetValue(slot->ItemId, out var matchedRank) ||
                    (baseItemId != 0 && keyItemToRank.TryGetValue(baseItemId, out matchedRank)))
                {
                    eventItemId = slot->ItemId;
                    itemPtr = (nint)slot;
                    rankId = matchedRank;
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryFindActiveKeyItemMap failed.");
        }

        return false;
    }

    private Dictionary<uint, uint>? GetOrBuildKeyItemToRankMap()
    {
        if (_cachedKeyItemToRank is { Count: > 0 })
        {
            return _cachedKeyItemToRank;
        }

        var rankSheet = _dataManager.GetExcelSheet<TreasureHuntRank>();
        if (rankSheet == null)
        {
            return null;
        }

        var map = new Dictionary<uint, uint>();
        foreach (var rank in rankSheet)
        {
            if (rank.RowId == 0)
            {
                continue;
            }

            if (rank.KeyItemName.RowId != 0)
            {
                map[rank.KeyItemName.RowId] = rank.RowId;
            }

            if (rank.InstanceMap.RowId != 0)
            {
                map[rank.InstanceMap.RowId] = rank.RowId;
            }
        }

        if (map.Count > 0)
        {
            _cachedKeyItemToRank = map;
        }

        return map;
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

    private uint GetDefaultMapId(uint territoryId)
    {
        try
        {
            var territorySheet = _dataManager.GetExcelSheet<TerritoryType>();
            if (territorySheet != null && territorySheet.TryGetRow(territoryId, out var row))
            {
                return row.Map.RowId;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, $"GetDefaultMapId failed for TerritoryId={territoryId}.");
        }

        return 0;
    }

    private uint ResolveTreasureMapIntendedUseId(ExcelSheet<TerritoryType> territorySheet)
    {
        if (_cachedTreasureMapIntendedUseId.HasValue)
        {
            return _cachedTreasureMapIntendedUseId.Value;
        }

        foreach (var sampleTerritoryId in TreasureMapData.AllDungeonTerritoryIds)
        {
            if (territorySheet.TryGetRow(sampleTerritoryId, out var sampleRow) &&
                sampleRow.TerritoryIntendedUse.RowId != 0)
            {
                _cachedTreasureMapIntendedUseId = sampleRow.TerritoryIntendedUse.RowId;
                return _cachedTreasureMapIntendedUseId.Value;
            }
        }

        try
        {
            var asm = typeof(InventoryManager).Assembly;
            var enumType = asm.GetType("FFXIVClientStructs.FFXIV.Client.Enums.TerritoryIntendedUse")
                           ?? asm.GetType("FFXIVClientStructs.FFXIV.Client.Game.Enums.TerritoryIntendedUse");
            if (enumType is { IsEnum: true } && Enum.TryParse(enumType, "TreasureMapInstance", ignoreCase: true, out var parsed) && parsed != null)
            {
                _cachedTreasureMapIntendedUseId = Convert.ToUInt32(parsed);
                return _cachedTreasureMapIntendedUseId.Value;
            }
        }
        catch
        {
            // Fall back to canonical constant 33.
        }

        _cachedTreasureMapIntendedUseId = DefaultTreasureMapIntendedUseId;
        return DefaultTreasureMapIntendedUseId;
    }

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

    private static class EventItemManagerBridge
    {
        private delegate uint PtrCall0(nint instancePtr);
        private delegate uint PtrCallUInt(nint instancePtr, uint arg0);
        private delegate uint PtrCallPtr(nint instancePtr, nint arg0);

        private static readonly Lock InitLock = new();
        private static bool _initialized;
        private static MethodInfo? _instanceMethod;
        private static PtrCall0? _getRank0;
        private static PtrCallUInt? _getRankUInt;
        private static PtrCallPtr? _getRankPtr;
        private static PtrCall0? _getSubKey0;
        private static PtrCallUInt? _getSubKeyUInt;
        private static PtrCallPtr? _getSubKeyPtr;

        public static bool TryProbeState(
            uint activeEventItemId,
            nint activeItemPtr,
            out bool managerAvailable,
            out uint rankId,
            out ushort spotSubKey)
        {
            managerAvailable = false;
            rankId = 0;
            spotSubKey = 0;

            try
            {
                EnsureInitialized();
                if (_instanceMethod == null)
                {
                    return true;
                }

                if (!TryGetInstancePointer(out var instancePtr))
                {
                    return true;
                }

                managerAvailable = true;
                if (!TryInvokeGetter(instancePtr, activeEventItemId, activeItemPtr, _getRank0, _getRankUInt, _getRankPtr, out rankId))
                {
                    rankId = 0;
                }

                if (!TryInvokeGetter(instancePtr, activeEventItemId, activeItemPtr, _getSubKey0, _getSubKeyUInt, _getSubKeyPtr, out var rawSubKey))
                {
                    rawSubKey = 0;
                }

                spotSubKey = (ushort)rawSubKey;
                return true;
            }
            catch
            {
                managerAvailable = false;
                return false;
            }
        }

        public static bool TryReadDecipheredTreasureSpot(
            uint activeEventItemId,
            nint activeItemPtr,
            out uint rankId,
            out ushort spotSubKey)
        {
            rankId = 0;
            spotSubKey = 0;

            EnsureInitialized();
            if (_instanceMethod == null || !TryGetInstancePointer(out var instancePtr))
            {
                return false;
            }

            if (!TryInvokeGetter(instancePtr, activeEventItemId, activeItemPtr, _getRank0, _getRankUInt, _getRankPtr, out rankId) ||
                rankId == 0)
            {
                return false;
            }

            if (!TryInvokeGetter(instancePtr, activeEventItemId, activeItemPtr, _getSubKey0, _getSubKeyUInt, _getSubKeyPtr, out var rawSubKey) ||
                rawSubKey == 0)
            {
                return false;
            }

            spotSubKey = (ushort)rawSubKey;
            return true;
        }

        private static unsafe bool TryGetInstancePointer(out nint instancePtr)
        {
            instancePtr = 0;
            var rawObj = _instanceMethod?.Invoke(null, null);
            if (rawObj == null)
            {
                return false;
            }

            if (rawObj is Pointer boxedPtr)
            {
                var unboxed = Pointer.Unbox(boxedPtr);
                if (unboxed == null)
                {
                    return false;
                }

                instancePtr = (nint)unboxed;
                return instancePtr != 0;
            }

            if (rawObj is nint ptrVal && ptrVal != 0)
            {
                instancePtr = ptrVal;
                return true;
            }

            return false;
        }

        private static bool TryInvokeGetter(
            nint instancePtr,
            uint activeEventItemId,
            nint activeItemPtr,
            PtrCall0? call0,
            PtrCallUInt? callUInt,
            PtrCallPtr? callPtr,
            out uint value)
        {
            if (call0 != null)
            {
                value = call0(instancePtr);
                return true;
            }

            if (callUInt != null && activeEventItemId != 0)
            {
                value = callUInt(instancePtr, activeEventItemId);
                return true;
            }

            if (callPtr != null && activeItemPtr != 0)
            {
                value = callPtr(instancePtr, activeItemPtr);
                return true;
            }

            value = 0;
            return false;
        }

        private static void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            lock (InitLock)
            {
                if (_initialized)
                {
                    return;
                }

                try
                {
                    var asm = typeof(InventoryManager).Assembly;
                    var managerType = asm.GetType("FFXIVClientStructs.FFXIV.Client.Game.EventItemManager")
                                      ?? asm.GetType("FFXIVClientStructs.FFXIV.Client.Game.UI.EventItemManager")
                                      ?? FindTypeSafe(asm, "EventItemManager");

                    if (managerType != null)
                    {
                        _instanceMethod = managerType.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
                        BindGetter(managerType, "GetTreasureHuntRank", out _getRank0, out _getRankUInt, out _getRankPtr);
                        BindGetter(managerType, "GetTreasureSpotSubKey", out _getSubKey0, out _getSubKeyUInt, out _getSubKeyPtr);
                    }
                }
                catch
                {
                    _instanceMethod = null;
                }
                finally
                {
                    _initialized = true;
                }
            }
        }

        private static Type? FindTypeSafe(Assembly asm, string simpleName)
        {
            try
            {
                return asm.GetTypes().FirstOrDefault(t => string.Equals(t.Name, simpleName, StringComparison.Ordinal));
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.FirstOrDefault(t => t != null && string.Equals(t.Name, simpleName, StringComparison.Ordinal));
            }
        }

        private static void BindGetter(
            Type managerType,
            string methodName,
            out PtrCall0? call0,
            out PtrCallUInt? callUInt,
            out PtrCallPtr? callPtr)
        {
            call0 = null;
            callUInt = null;
            callPtr = null;

            var methods = managerType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => string.Equals(m.Name, methodName, StringComparison.Ordinal))
                .ToArray();

            foreach (var method in methods)
            {
                if (!IsNumericReturn(method.ReturnType))
                {
                    continue;
                }

                var parameters = method.GetParameters();
                if (parameters.Length == 0)
                {
                    call0 ??= BuildCall0(managerType, method);
                }
                else if (parameters.Length == 1)
                {
                    var paramType = parameters[0].ParameterType;
                    if (paramType.IsPointer || paramType == typeof(nint) || paramType == typeof(nuint))
                    {
                        callPtr ??= BuildCallPtr(managerType, method);
                    }
                    else if (IsNumericParameter(paramType))
                    {
                        callUInt ??= BuildCallUInt(managerType, method);
                    }
                }
            }
        }

        private static bool IsNumericReturn(Type type) =>
            type == typeof(byte) || type == typeof(sbyte) ||
            type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) ||
            type == typeof(long) || type == typeof(ulong);

        private static bool IsNumericParameter(Type type) =>
            type == typeof(byte) || type == typeof(ushort) ||
            type == typeof(short) || type == typeof(int) || type == typeof(uint);

        private static PtrCall0? BuildCall0(Type ownerType, MethodInfo method)
        {
            try
            {
                var dm = new DynamicMethod(
                    $"ATH_{ownerType.Name}_{method.Name}_0",
                    typeof(uint),
                    [typeof(nint)],
                    typeof(EventItemManagerBridge).Module,
                    skipVisibility: true);

                var il = dm.GetILGenerator();
                if (!method.IsStatic)
                {
                    il.Emit(OpCodes.Ldarg_0);
                }

                il.Emit(OpCodes.Call, method);
                if (method.ReturnType == typeof(long) || method.ReturnType == typeof(ulong))
                {
                    il.Emit(OpCodes.Conv_U4);
                }

                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate<PtrCall0>();
            }
            catch
            {
                return null;
            }
        }

        private static PtrCallUInt? BuildCallUInt(Type ownerType, MethodInfo method)
        {
            try
            {
                var dm = new DynamicMethod(
                    $"ATH_{ownerType.Name}_{method.Name}_U32",
                    typeof(uint),
                    [typeof(nint), typeof(uint)],
                    typeof(EventItemManagerBridge).Module,
                    skipVisibility: true);

                var il = dm.GetILGenerator();
                if (!method.IsStatic)
                {
                    il.Emit(OpCodes.Ldarg_0);
                }

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, method);
                if (method.ReturnType == typeof(long) || method.ReturnType == typeof(ulong))
                {
                    il.Emit(OpCodes.Conv_U4);
                }

                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate<PtrCallUInt>();
            }
            catch
            {
                return null;
            }
        }

        private static PtrCallPtr? BuildCallPtr(Type ownerType, MethodInfo method)
        {
            try
            {
                var dm = new DynamicMethod(
                    $"ATH_{ownerType.Name}_{method.Name}_Ptr",
                    typeof(uint),
                    [typeof(nint), typeof(nint)],
                    typeof(EventItemManagerBridge).Module,
                    skipVisibility: true);

                var il = dm.GetILGenerator();
                if (!method.IsStatic)
                {
                    il.Emit(OpCodes.Ldarg_0);
                }

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, method);
                if (method.ReturnType == typeof(long) || method.ReturnType == typeof(ulong))
                {
                    il.Emit(OpCodes.Conv_U4);
                }

                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate<PtrCallPtr>();
            }
            catch
            {
                return null;
            }
        }
    }
}
