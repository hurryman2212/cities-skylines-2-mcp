using System.Collections.Generic;
using Game.Prefabs;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Every zonable cell with its world position, so a
    /// client can draw a zoning map. cells = [x, z, zone, occupied] where zone indexes
    /// `zones` (-1 = zonable but not zoned) and occupied is 1 when a building stands on it.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        // Match ZoneUtils.GetColorIndex: each physical cell has one visible
        // representative. Other roads can also have Visible | Shared copies.
        internal static bool IsPrimaryZoneCell(CellFlags flags) =>
            (flags & (CellFlags.Visible | CellFlags.Shared)) == CellFlags.Visible;

        private Dictionary<ushort, string> GetZoneNames()
        {
            var zoneNames = new Dictionary<ushort, string>();
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            using (NativeArray<Entity> zonePrefabs = ZonePrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in zonePrefabs)
                {
                    PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(entity);
                    if (prefab != null)
                    {
                        zoneNames[EntityManager.GetComponentData<ZoneData>(entity).m_ZoneType.m_Index] = prefab.name;
                    }
                }
            }

            return zoneNames;
        }

        private BridgeResponse GetZoneCells(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error)) return error;
            if (request.TryGetBool("detail", out bool detail) && detail)
                return GetZoneCellDetails(request);
            request.TryGetBool("zonedOnly", out bool zonedOnly);
            var zoneNames = GetZoneNames();
            var names = new List<string>();
            var nameIndex = new Dictionary<ushort, int>();
            var cellsOut = new List<int[]>();
            using (NativeArray<Entity> blocks = ZoneBlockQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity blockEntity in blocks)
                {
                    Block block = EntityManager.GetComponentData<Block>(blockEntity);
                    DynamicBuffer<Cell> cells = EntityManager.GetBuffer<Cell>(blockEntity, isReadOnly: true);
                    for (int i = 0; i < cells.Length; i++)
                    {
                        Cell cell = cells[i];
                        if (!IsPrimaryZoneCell(cell.m_State))
                        {
                            continue;
                        }
                        int zone = -1;
                        if (!cell.m_Zone.Equals(ZoneType.None))
                        {
                            ushort idx = cell.m_Zone.m_Index;
                            if (!nameIndex.TryGetValue(idx, out zone))
                            {
                                zone = names.Count;
                                nameIndex[idx] = zone;
                                names.Add(zoneNames.TryGetValue(idx, out string n) ? n : "<index " + idx + ">");
                            }
                        }
                        else if (zonedOnly)
                        {
                            continue;
                        }
                        float3 p = ZoneUtils.GetCellPosition(block, new int2(i % block.m_Size.x, i / block.m_Size.x));
                        cellsOut.Add(new[]
                        {
                            (int)math.round(p.x),
                            (int)math.round(p.z),
                            zone,
                            (cell.m_State & CellFlags.Occupied) != 0 ? 1 : 0,
                        });
                    }
                }
            }

            return BridgeResponse.Json(new
            {
                cellSize = kCellSize,
                zones = names,
                count = cellsOut.Count,
                cells = cellsOut,
                note = "cells = [x, z, zone, occupied]; zone indexes 'zones', -1 = zonable but unzoned",
            });
        }

        // Detailed mode uses the actual (unrounded) grid, so shared cells can
        // be explained without guessing from coincident integer coordinates.
        private BridgeResponse GetZoneCellDetails(BridgeRequest request)
        {
            if (!request.TryGetFloat("x", out float x) || !request.TryGetFloat("z", out float z)
                || !math.isfinite(x) || !math.isfinite(z) || math.abs(x) > kWorldHalfSize || math.abs(z) > kWorldHalfSize)
                return BridgeResponse.Error(400, "provide a map location x,z for cell details");
            float radius = 32;
            int limit = 64, offset = 0;
            bool includeOverlaps = false;
            if ((request.Query.ContainsKey("radius") && (!request.TryGetFloat("radius", out radius)
                    || !math.isfinite(radius) || radius < 1 || radius > 256))
                || (request.Query.ContainsKey("limit") && (!request.TryGetInt("limit", out limit) || limit < 1 || limit > 256))
                || (request.Query.ContainsKey("offset") && (!request.TryGetInt("offset", out offset) || offset < 0))
                || (request.Query.ContainsKey("includeOverlaps") && !request.TryGetBool("includeOverlaps", out includeOverlaps)))
                return BridgeResponse.Error(400, "expected radius 1-256, limit 1-256, offset >= 0 and optional includeOverlaps");

            var center = new float2(x, z);
            var names = GetZoneNames();
            var result = new List<object>();
            var blockInfo = new Dictionary<string, object>();
            int primary = 0, total = 0;
            using var blocks = ZoneBlockQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in blocks)
            {
                Block block = EntityManager.GetComponentData<Block>(entity);
                if (math.distance(center, block.m_Position.xz) > radius + 4f * math.length((float2)block.m_Size))
                    continue;
                var cells = EntityManager.GetBuffer<Cell>(entity, true);
                bool hasArea = EntityManager.HasComponent<ValidArea>(entity);
                int4 area = hasArea ? EntityManager.GetComponentData<ValidArea>(entity).m_Area : default;
                string id = $"{entity.Index}:{entity.Version}";
                for (int i = 0; i < cells.Length; i++)
                {
                    Cell cell = cells[i];
                    var flags = cell.m_State;
                    bool counted = IsPrimaryZoneCell(flags);
                    if (!includeOverlaps && !counted) continue;
                    int2 local = new int2(i % block.m_Size.x, i / block.m_Size.x);
                    var p = ZoneUtils.GetCellPosition(block, local);
                    if (math.distancesq(p.xz, center) > radius * radius) continue;
                    if (counted) primary++;
                    if (total++ < offset || result.Count >= limit) continue;
                    if (!blockInfo.ContainsKey(id))
                    {
                        blockInfo[id] = new
                        {
                            direction = new { x = block.m_Direction.x, z = block.m_Direction.y },
                            columns = block.m_Size.x, rows = block.m_Size.y,
                            validArea = hasArea ? new { minColumn = area.x, maxColumnExclusive = area.y,
                                minRow = area.z, maxRowExclusive = area.w } : null,
                        };
                    }
                    result.Add(new
                    {
                        blockId = id, column = local.x, row = local.y,
                        x = p.x, z = p.z,
                        inValidArea = hasArea && math.all((local >= area.xz) & (local < area.yw)),
                        zoneIndex = cell.m_Zone.Equals(ZoneType.None) ? (int?)null : cell.m_Zone.m_Index,
                        zone = cell.m_Zone.Equals(ZoneType.None) ? null :
                            names.TryGetValue(cell.m_Zone.m_Index, out string name) ? name : $"<index {cell.m_Zone.m_Index}>",
                        occupied = (flags & CellFlags.Occupied) != 0,
                        counted, flags = flags.ToString(), rawFlags = (int)flags,
                        frontage = new { front = (flags & CellFlags.Roadside) != 0, left = (flags & CellFlags.RoadLeft) != 0,
                            right = (flags & CellFlags.RoadRight) != 0, back = (flags & CellFlags.RoadBack) != 0 },
                    });
                }
            }
            return BridgeResponse.Json(new
            {
                cellSize = kCellSize, uniqueVisible = primary, matched = total, offset, returned = result.Count,
                nextOffset = offset < total - result.Count ? (int?)(offset + result.Count) : null,
                blocks = blockInfo, cells = result,
                note = "Frontage is relative to the block. Only counted cells contribute to cs2_zoning. Occupancy is not a building validity check.",
            });
        }
    }
}
