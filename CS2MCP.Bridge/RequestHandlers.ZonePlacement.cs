using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Prefabs;
using Game.Zones;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    // Mirrors ZoneCheckSystem.CheckBuildingZonesJob for standalone growables.
    // A sample can match several overlapping blocks at a junction.
    internal sealed class ZonePlacement : INativeQuadTreeIterator<Entity, Bounds2>
    {
        internal struct Sample
        {
            public float2 Position;
            public ZoneType Zone;
            public bool Visible;
            public bool Matched;
            public bool FrontRoadside;
        }

        private readonly EntityManager m_Manager;
        private readonly Bounds2 m_Bounds;
        private readonly Block m_Target;
        private readonly ZoneType m_Required;
        private readonly int m_Width;
        internal readonly Sample[] Cells;
        internal int Matched { get; private set; }
        internal bool FrontRoadside { get; private set; }
        internal bool Valid => Matched == Cells.Length && FrontRoadside;

        internal ZonePlacement(EntityManager manager, int2 size, float3 position, quaternion rotation, ZoneType required)
        {
            m_Manager = manager;
            m_Required = required;
            m_Width = size.x;
            Cells = new Sample[size.x * size.y];
            float2 right = math.rotate(rotation, new float3(8f, 0f, 0f)).xz;
            float2 forward = math.rotate(rotation, new float3(0f, 0f, 8f)).xz;
            m_Target = new Block { m_Direction = forward };
            float2 across = right * (size.x * 0.5f - 0.5f);
            float2 along = forward * (size.y * 0.5f - 0.5f);
            float2 extent = math.abs(across) + math.abs(along);
            m_Bounds = new Bounds2(position.xz - extent, position.xz + extent);
            // Match native iteration order, including rounding on cell boundaries.
            float2 row = position.xz + along + across;
            for (int j = 0; j < size.y; j++, row -= forward)
            {
                float2 point = row;
                for (int i = 0; i < size.x; i++, point -= right)
                    Cells[j * size.x + i].Position = point;
            }
        }

        public bool Intersect(Bounds2 bounds) => MathUtils.Intersect(bounds, m_Bounds);

        public void Iterate(Bounds2 bounds, Entity entity)
        {
            if (!Intersect(bounds) || !m_Manager.HasComponent<ValidArea>(entity)) return;
            var block = m_Manager.GetComponentData<Block>(entity);
            var valid = m_Manager.GetComponentData<ValidArea>(entity);
            var cells = m_Manager.GetBuffer<Cell>(entity, true);
            CheckBlock(block, valid, cells.Length, i => cells[i]);
        }

        internal void CheckBlock(Block block, ValidArea valid, int count, Func<int, Cell> read)
        {
            for (int i = 0; i < Cells.Length; i++)
            {
                ref Sample sample = ref Cells[i];
                int2 cellIndex = ZoneUtils.GetCellIndex(block, sample.Position);
                if (!math.all((cellIndex >= valid.m_Area.xz) & (cellIndex < valid.m_Area.yw))) continue;
                int index = cellIndex.y * block.m_Size.x + cellIndex.x;
                if (index < 0 || index >= count) continue;
                Cell cell = read(index);
                // Unlike display counts, the native check includes Visible | Shared.
                if ((cell.m_State & CellFlags.Visible) == 0) continue;
                sample.Visible = true;
                if (!sample.Matched) sample.Zone = cell.m_Zone;
                if (!cell.m_Zone.Equals(m_Required)) continue;
                if (!sample.Matched) Matched++;
                sample.Matched = true;
                if (i < m_Width && (ZoneUtils.GetRoadDirection(m_Target, block, cell.m_State) & CellFlags.Roadside) != 0)
                    sample.FrontRoadside = FrontRoadside = true;
            }
        }

        internal List<object> Describe(Dictionary<ushort, string> names)
        {
            var result = new List<object>(Cells.Length);
            for (int i = 0; i < Cells.Length; i++)
            {
                Sample s = Cells[i];
                names.TryGetValue(s.Zone.m_Index, out string zone);
                result.Add(new
                {
                    column = i % m_Width, row = i / m_Width, x = s.Position.x, z = s.Position.y,
                    visible = s.Visible, zoneIndex = s.Visible ? (int?)s.Zone.m_Index : null,
                    zone = s.Visible && !s.Zone.Equals(ZoneType.None) ? zone : null,
                    matched = s.Matched, frontRoadside = s.FrontRoadside,
                });
            }
            return result;
        }
    }

    public sealed partial class RequestHandlers
    {
        // Null lets the original handler submit to the normal building tool.
        private BridgeResponse CheckBuildingPlacement(BridgeRequest request, Entity entity, PrefabBase prefab,
            float3 position, quaternion rotation, float rotationDegrees, float? roadWidth = null)
        {
            if (!request.TryGetBool("dryRun", out bool dryRun) && request.Query.ContainsKey("dryRun"))
                return BridgeResponse.Error(400, "dryRun must be true or false");
            var reasons = new List<string>();
            bool locked = IsLocked(entity);
            if (locked && !IsForced(request))
                reasons.Add($"prefab '{prefab.name}' is locked (milestone not reached); pass force=true to place anyway");
            if (roadWidth.HasValue && EntityManager.HasComponent<PlaceableObjectData>(entity)
                && (EntityManager.GetComponentData<PlaceableObjectData>(entity).m_Flags & Game.Objects.PlacementFlags.Shoreline) != 0)
                reasons.Add($"'{prefab.name}' must stand on the water's edge: use cs2_place_shoreline");
            if (!dryRun && reasons.Count > 0) return BridgeResponse.Error(409, reasons[0]);

            bool building = EntityManager.HasComponent<BuildingData>(entity);
            int2 size = building ? EntityManager.GetComponentData<BuildingData>(entity).m_LotSize : default;
            bool required = building && EntityManager.HasComponent<SpawnableBuildingData>(entity)
                && !EntityManager.HasComponent<PlaceableZonedBuildingData>(entity);
            string requiredZone = null;
            int? zoneIndex = null;
            ZonePlacement check = null;
            if (required)
            {
                Entity zone = EntityManager.GetComponentData<SpawnableBuildingData>(entity).m_ZonePrefab;
                if (!EntityManager.HasComponent<ZoneData>(zone) || !EntityManager.HasComponent<PrefabData>(zone)
                    || !EntityManager.IsComponentEnabled<PrefabData>(zone))
                    reasons.Add("building's zone prefab is missing or disabled");
                else if (size.x <= 0 || size.y <= 0 || (long)size.x * size.y > 4096)
                    reasons.Add("invalid growable lot size");
                else
                {
                    ZoneType type = EntityManager.GetComponentData<ZoneData>(zone).m_ZoneType;
                    requiredZone = World.GetOrCreateSystemManaged<PrefabSystem>().GetPrefab<PrefabBase>(zone)?.name;
                    zoneIndex = type.m_Index;
                    var tree = World.GetOrCreateSystemManaged<Game.Zones.SearchSystem>().GetSearchTree(true, out var dependencies);
                    dependencies.Complete();
                    check = new ZonePlacement(EntityManager, size, position, rotation, type);
                    tree.Iterate(ref check);
                    if (check.Matched != check.Cells.Length)
                        reasons.Add($"only {check.Matched}/{check.Cells.Length} lot cells have visible '{requiredZone}' zoning");
                    if (!check.FrontRoadside)
                        reasons.Add($"no front-row cell with '{requiredZone}' zoning faces a road");
                }
            }
            if (!dryRun)
                return reasons.Count == 0 ? null : BridgeResponse.Error(409, "building would risk condemnation: " + string.Join("; ", reasons));

            return BridgeResponse.Json(new
            {
                dryRun = true,
                valid = reasons.Count == 0,
                reasons, locked,
                prefab = prefab.name,
                position = new { x = position.x, y = position.y, z = position.z },
                rotationDegrees, lotDepth = size.y * kCellSize, roadWidth,
                zoning = new
                {
                    required, requiredZone, zoneIndex, width = size.x, depth = size.y,
                    valid = !required || check?.Valid == true, frontRoadside = check?.FrontRoadside,
                    cells = check?.Describe(GetZoneNames()),
                },
                note = "Zoning and placement inputs only. The native tool checks collisions, terrain and cost on submission.",
            });
        }
    }
}
