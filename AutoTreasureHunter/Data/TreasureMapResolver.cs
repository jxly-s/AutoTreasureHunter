using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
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
    private const float FlagSpotMatchRadius = 35f;

    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private uint? _cachedTreasureMapIntendedUseId;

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

    public ResolvedMapTarget? ResolveCurrentMap()
    {
        TryResolveCurrentMap(out var target);
        return target;
    }

    public bool TryResolveCurrentMap(out ResolvedMapTarget? target)
    {
        target = null;

        TryFindActiveKeyItemMap(out var activeEventItemId, out var activeItemPtr, out var activeKeyItemRankId);

        if (TryResolveViaEventItemManager(activeEventItemId, activeItemPtr, activeKeyItemRankId, out target) && target != null)
        {
            return true;
        }

        if (TryResolveViaFlagMapMarkers(activeKeyItemRankId, out target) && target != null)
        {
            return true;
        }

        return false;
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
            if (aetheryteSheet == null)
            {
                return null;
            }

            var usePlanarDistance = MathF.Abs(targetPos.Y) < 0.001f;
            var targetXz = new Vector2(targetPos.X, targetPos.Z);
            NearestAetheryteResult? best = null;

            foreach (var row in aetheryteSheet)
            {
                if (row.RowId == 0 || !row.IsAetheryte || row.Invisible || row.Territory.RowId != territoryId)
                {
                    continue;
                }

                if (!TryGetAetherytePosition(row, out var position))
                {
                    continue;
                }

                var distance = usePlanarDistance
                    ? Vector2.Distance(new Vector2(position.X, position.Z), targetXz)
                    : Vector3.Distance(position, targetPos);

                if (best != null && distance >= best.Distance)
                {
                    continue;
                }

                var name = ExtractAetheryteName(row);
                best = new NearestAetheryteResult(row.RowId, name, position, distance);
            }

            return best;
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
        TryFindActiveKeyItemMap(out _, out _, out var rankId);
        return rankId;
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

            if (rankId == 0 && activeKeyItemRankId != 0)
            {
                rankId = activeKeyItemRankId;
            }

            if (rankId == 0)
            {
                return false;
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
            _log.Debug(ex, "EventItemManager treasure map resolution failed; falling back to AgentMap.FlagMapMarkers.");
            return false;
        }
    }

    private unsafe bool TryResolveViaFlagMapMarkers(uint activeKeyItemRankId, out ResolvedMapTarget? target)
    {
        target = null;

        try
        {
            var agentMap = AgentMap.Instance();
            if (agentMap == null)
            {
                return false;
            }

            foreach (ref readonly var marker in agentMap->FlagMapMarkers)
            {
                if (marker.TerritoryId == 0)
                {
                    continue;
                }

                if (float.IsNaN(marker.XFloat) || float.IsNaN(marker.YFloat) ||
                    float.IsInfinity(marker.XFloat) || float.IsInfinity(marker.YFloat))
                {
                    continue;
                }

                var territoryId = marker.TerritoryId;
                var mapId = marker.MapId != 0 ? marker.MapId : GetDefaultMapId(territoryId);
                var worldX = marker.XFloat;
                var worldZ = marker.YFloat;
                var worldY = 0f;
                var matchedRankId = activeKeyItemRankId;
                ushort matchedSubKey = 0;

                if (TryMatchNearestTreasureSpot(territoryId, new Vector2(worldX, worldZ), activeKeyItemRankId, out var matchedSpot, out var matchedLevel))
                {
                    worldY = matchedLevel.Y;
                    matchedRankId = matchedSpot.RowId;
                    matchedSubKey = matchedSpot.SubrowId;
                    if (mapId == 0 && matchedLevel.Map.RowId != 0)
                    {
                        mapId = matchedLevel.Map.RowId;
                    }
                }

                target = new ResolvedMapTarget(
                    TerritoryId: territoryId,
                    MapId: mapId,
                    ZoneName: GetZoneName(territoryId),
                    WorldPosition: new Vector3(worldX, worldY, worldZ),
                    RankId: matchedRankId,
                    SpotSubKey: matchedSubKey,
                    Source: "AgentMap.FlagMapMarkers");
                return true;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Failed to read AgentMap.FlagMapMarkers.");
        }

        return false;
    }

    private bool TryMatchNearestTreasureSpot(
        uint territoryId,
        Vector2 worldXz,
        uint preferredRankId,
        out TreasureSpot bestSpot,
        out Level bestLevel)
    {
        bestSpot = default;
        bestLevel = default;

        try
        {
            var spotSheet = _dataManager.GetSubrowExcelSheet<TreasureSpot>();
            if (spotSheet == null)
            {
                return false;
            }

            var bestDist = FlagSpotMatchRadius;
            var found = false;

            foreach (var group in spotSheet)
            {
                if (preferredRankId != 0 && group.RowId != preferredRankId)
                {
                    continue;
                }

                foreach (var spot in group)
                {
                    if (spot.Location.RowId == 0 || !spot.Location.IsValid)
                    {
                        continue;
                    }

                    var level = spot.Location.Value;
                    if (level.Territory.RowId != territoryId)
                    {
                        continue;
                    }

                    var dist = Vector2.Distance(worldXz, new Vector2(level.X, level.Z));
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestSpot = spot;
                        bestLevel = level;
                        found = true;
                    }
                }
            }

            if (!found && preferredRankId != 0)
            {
                return TryMatchNearestTreasureSpot(territoryId, worldXz, 0, out bestSpot, out bestLevel);
            }

            return found;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "TryMatchNearestTreasureSpot encountered an exception.");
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

            var rankSheet = _dataManager.GetExcelSheet<TreasureHuntRank>();
            if (rankSheet == null)
            {
                return false;
            }

            var keyItemToRank = new Dictionary<uint, uint>();
            foreach (var rank in rankSheet)
            {
                if (rank.RowId != 0 && rank.KeyItemName.RowId != 0)
                {
                    keyItemToRank[rank.KeyItemName.RowId] = rank.RowId;
                }
            }

            if (keyItemToRank.Count == 0)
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

                if (keyItemToRank.TryGetValue(slot->ItemId, out var matchedRank))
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

    private static bool TryGetAetherytePosition(Aetheryte row, out Vector3 position)
    {
        foreach (var levelRef in row.Level)
        {
            if (levelRef.RowId == 0 || !levelRef.IsValid)
            {
                continue;
            }

            var level = levelRef.Value;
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

        public static unsafe bool TryReadDecipheredTreasureSpot(
            uint activeEventItemId,
            nint activeItemPtr,
            out uint rankId,
            out ushort spotSubKey)
        {
            rankId = 0;
            spotSubKey = 0;

            EnsureInitialized();
            if (_instanceMethod == null)
            {
                return false;
            }

            var rawObj = _instanceMethod.Invoke(null, null);
            if (rawObj == null)
            {
                return false;
            }

            nint instancePtr;
            if (rawObj is Pointer boxedPtr)
            {
                var unboxed = Pointer.Unbox(boxedPtr);
                if (unboxed == null)
                {
                    return false;
                }

                instancePtr = (nint)unboxed;
            }
            else if (rawObj is nint ptrVal)
            {
                if (ptrVal == 0)
                {
                    return false;
                }

                instancePtr = ptrVal;
            }
            else
            {
                return false;
            }

            if (!TryInvokeGetter(instancePtr, activeEventItemId, activeItemPtr, _getRank0, _getRankUInt, _getRankPtr, out rankId) ||
                rankId == 0)
            {
                return false;
            }

            if (!TryInvokeGetter(instancePtr, activeEventItemId, activeItemPtr, _getSubKey0, _getSubKeyUInt, _getSubKeyPtr, out var rawSubKey))
            {
                return false;
            }

            spotSubKey = (ushort)rawSubKey;
            return true;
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
