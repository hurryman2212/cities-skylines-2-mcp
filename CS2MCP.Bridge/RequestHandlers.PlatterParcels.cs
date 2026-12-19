using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Colossal.Mathematics;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Transform = Game.Objects.Transform;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // Bind the optional component type, without guessing a layout or
        // taking a compile-time reference to Platter.
        private static object ReadPlatterComponent(EntityManager manager, Entity entity, Type componentType)
        {
            if (componentType == null || entity == Entity.Null || !manager.Exists(entity)) return null;
            return typeof(RequestHandlers).GetMethod(nameof(ReadPlatterData), BindingFlags.NonPublic | BindingFlags.Static)
                .MakeGenericMethod(componentType).Invoke(null, new object[] { manager, entity });
        }

        private static object ReadPlatterData<T>(EntityManager manager, Entity entity) where T : unmanaged, IComponentData =>
            manager.HasComponent<T>(entity) ? (object)manager.GetComponentData<T>(entity) : null;

        private static Entity[] PlatterSubBlocks<T>(EntityManager manager, Entity entity) where T : unmanaged, IBufferElementData
        {
            if (!manager.HasBuffer<T>(entity)) return Array.Empty<Entity>();
            var blocks = manager.GetBuffer<T>(entity, isReadOnly: true);
            var result = new Entity[blocks.Length];
            var field = typeof(T).GetField("m_SubBlock");
            for (int i = 0; i < blocks.Length; i++) result[i] = (Entity)field.GetValue(blocks[i]);
            return result;
        }

        internal sealed class PlatterParcelFilter
        {
            public Entity Parcel, Road;
            public int Offset, Limit = 50;
            public float2? Center;
            private float m_Radius = 200f;
            private SurfacePolygon.Point[] m_Polygon;

            public string Parse(BridgeRequest request)
            {
                foreach (string key in request.Query.Keys)
                    if (key != "parcel" && key != "road" && key != "x" && key != "z" && key != "radius"
                        && key != "points" && key != "offset" && key != "limit") return "unknown parcel filter";
                if ((request.Query.TryGetValue("parcel", out var id)
                        && (!TryParseEntityRef(id, out Parcel) || Parcel.Index <= 0 || Parcel.Version <= 0))
                    || (request.Query.TryGetValue("road", out var road)
                        && (!TryParseEntityRef(road, out Road) || Road.Index <= 0 || Road.Version <= 0)))
                    return "parcel and road must be positive index:version IDs";
                if ((request.Query.ContainsKey("offset") && (!request.TryGetInt("offset", out Offset) || Offset < 0))
                    || (request.Query.ContainsKey("limit") && (!request.TryGetInt("limit", out Limit) || Limit < 1 || Limit > 200)))
                    return "expected offset >= 0 and limit from 1 to 200";
                if (request.Query.ContainsKey("x") || request.Query.ContainsKey("z") || request.Query.ContainsKey("radius"))
                {
                    if (request.Query.ContainsKey("points")) return "choose a center and radius or a polygon";
                    if (!request.TryGetFloat("x", out float x) || !request.TryGetFloat("z", out float z)
                        || !(math.abs(x) <= kWorldHalfSize && math.abs(z) <= kWorldHalfSize))
                        return "provide finite map coordinates x and z";
                    Center = new float2(x, z);
                    if (request.Query.ContainsKey("radius") &&
                        (!request.TryGetFloat("radius", out m_Radius) || !(m_Radius >= 1 && m_Radius <= 2000)))
                        return "radius must be 1-2000 meters";
                }
                return request.Query.TryGetValue("points", out string points)
                    ? SurfacePolygon.Parse(points, 0.01f, out m_Polygon) : null;
            }

            public bool Contains(float2 point)
            {
                if (!math.all(math.isfinite(point))) return false;
                if (Center.HasValue) return math.distancesq(Center.Value, point) <= m_Radius * m_Radius;
                if (m_Polygon == null) return true;
                bool inside = false;
                var a = m_Polygon[m_Polygon.Length - 1];
                foreach (var b in m_Polygon)
                {
                    double dx = (double)b.X - a.X, dz = (double)b.Z - a.Z;
                    double cross = dx * (point.y - a.Z) - dz * (point.x - a.X);
                    if (cross == 0 && point.x >= Math.Min(a.X, b.X) && point.x <= Math.Max(a.X, b.X)
                        && point.y >= Math.Min(a.Z, b.Z) && point.y <= Math.Max(a.Z, b.Z)) return true;
                    if ((a.Z > point.y) != (b.Z > point.y) && (cross > 0) == (dz > 0)) inside = !inside;
                    a = b;
                }
                return inside;
            }
        }

        // Platter pads even shallow lots to a six-row zone block. Only count
        // the lot rectangle, keeping the native block stride between rows.
        internal sealed class PlatterZoneCounts
        {
            internal readonly SortedDictionary<ushort, int> Counts = new SortedDictionary<ushort, int>();
            internal int Total, Occupied, Blocked, Visible;

            internal void Read(int2 size, int2 blockSize, int length, ushort unzoned, Func<int, Cell> read)
            {
                int width = math.min(size.x, blockSize.x), depth = math.min(size.y, blockSize.y);
                for (int row = 0; row < depth; row++)
                {
                    for (int col = 0; col < width; col++)
                    {
                        int i = row * blockSize.x + col;
                        if (i >= length) return;
                        Cell cell = read(i);
                        ushort index = cell.m_Zone.Equals(ZoneType.None) ? unzoned : cell.m_Zone.m_Index;
                        Counts[index] = Counts.TryGetValue(index, out int n) ? n + 1 : 1;
                        if ((cell.m_State & CellFlags.Occupied) != 0) Occupied++;
                        if ((cell.m_State & CellFlags.Blocked) != 0) Blocked++;
                        if ((cell.m_State & CellFlags.Visible) != 0) Visible++;
                        Total++;
                    }
                }
            }
        }

        private static string PlatterRef(Entity e) => e == Entity.Null ? null : $"{e.Index}:{e.Version}";

        private BridgeResponse PlatterParcels(BridgeRequest request, Assembly platter)
        {
            if (request.Method != "GET") return BridgeResponse.Error(405, "parcel inspection requires GET");
            var filter = new PlatterParcelFilter();
            string error = filter.Parse(request);
            if (error != null) return BridgeResponse.Error(400, error);
            var manager = EntityManager;
            bool Live(Entity e) => e != Entity.Null && manager.Exists(e)
                && !manager.HasComponent<Deleted>(e) && !manager.HasComponent<Temp>(e);
            if (filter.Road != Entity.Null && (!Live(filter.Road) || !manager.HasComponent<Game.Net.Road>(filter.Road)
                || !manager.HasComponent<Game.Net.Edge>(filter.Road)))
                return BridgeResponse.Error(404, "road is missing or stale. Refresh cs2_road_graph");

            Type Component(string name) => platter.GetType("Platter.Components." + name, true);
            const BindingFlags methodFlags = BindingFlags.Static | BindingFlags.NonPublic;
            Type parcelType = Component("Parcel");
            var read = (Func<EntityManager, Entity, object>)typeof(RequestHandlers)
                .GetMethod(nameof(ReadPlatterData), methodFlags).MakeGenericMethod(parcelType)
                .CreateDelegate(typeof(Func<EntityManager, Entity, object>));
            var subBlocks = (Func<EntityManager, Entity, Entity[]>)typeof(RequestHandlers)
                .GetMethod(nameof(PlatterSubBlocks), methodFlags).MakeGenericMethod(Component("ParcelSubBlock"))
                .CreateDelegate(typeof(Func<EntityManager, Entity, Entity[]>));
            var corners = (Func<Transform, int2, Quad2>)platter.GetType("Platter.Utils.ParcelGeometryUtils", true)
                .GetMethod("GetWorldCorners", new[] { typeof(Transform), typeof(int2) })
                .CreateDelegate(typeof(Func<Transform, int2, Quad2>));
            var cacheType = platter.GetType("Platter.Systems.P_ZoneCacheSystem", true);
            var cache = World.GetExistingSystemManaged(cacheType);
            ushort unzoned = ((ZoneType)cacheType.GetProperty("UnzonedZoneType").GetValue(null)).m_Index;
            var names = (IDictionary)cacheType.GetProperty("ZoneUIData").GetValue(cache);
            string ZoneName(ushort index)
            {
                if (index == unzoned || index == ZoneType.None.m_Index) return null;
                object info = names[index];
                return info == null ? $"<index {index}>" : (string)info.GetType().GetField("Name").GetValue(info);
            }

            using var query = manager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly(parcelType), ComponentType.ReadOnly(Component("Initialized")),
                    ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Transform>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly(Component("ParcelPlaceholder")) },
            });
            var roadField = parcelType.GetField("m_RoadEdge");
            var matches = new List<(Entity id, float distance)>();
            bool found = false;
            using var entities = query.ToEntityArray(Allocator.Temp);
            using var transforms = query.ToComponentDataArray<Transform>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Entity id = entities[i];
                if (filter.Parcel != Entity.Null && filter.Parcel != id) continue;
                found = true;
                float2 position = transforms[i].m_Position.xz;
                if (!filter.Contains(position)) continue;
                if (filter.Road != Entity.Null && filter.Road != (Entity)roadField.GetValue(read(manager, id))) continue;
                matches.Add((id, filter.Center.HasValue ? math.distancesq(position, filter.Center.Value) : 0f));
            }
            if (filter.Parcel != Entity.Null && !found)
                return BridgeResponse.Error(404, "parcel is missing, stale or not initialized");

            var items = new List<object>();
            foreach (var match in matches.OrderBy(m => m.distance).ThenBy(m => m.id.Index).Skip(filter.Offset).Take(filter.Limit))
            {
                Entity id = match.id;
                object parcel = read(manager, id);
                Entity road = (Entity)roadField.GetValue(parcel);
                Entity building = (Entity)parcelType.GetField("m_Building").GetValue(parcel);
                if (!Live(road)) road = Entity.Null;
                if (!Live(building)) building = Entity.Null;
                object link = ReadPlatterComponent(manager, building, Component("LinkedParcel"));
                bool linked = link != null && (Entity)link.GetType().GetField("m_Parcel").GetValue(link) == id;
                var transform = manager.GetComponentData<Transform>(id);
                float3 p = transform.m_Position;
                float3 forward = math.forward(transform.m_Rotation);
                Entity prefab = manager.GetComponentData<PrefabRef>(id).m_Prefab;
                object data = ReadPlatterComponent(manager, prefab, Component("ParcelData"));
                if (data == null) return BridgeResponse.Error(503, "Platter parcel prefab is not ready");
                int2 size = (int2)data.GetType().GetField("m_LotSize").GetValue(data);
                Quad2 quad = corners(transform, size);
                var cells = new PlatterZoneCounts();
                Entity zoneBlock = Entity.Null;
                foreach (Entity candidate in subBlocks(manager, id))
                {
                    if (!Live(candidate) || !manager.HasComponent<Block>(candidate) || !manager.HasBuffer<Cell>(candidate)) continue;
                    object owner = ReadPlatterComponent(manager, candidate, Component("ParcelOwner"));
                    if (owner == null || (Entity)owner.GetType().GetField("m_Owner").GetValue(owner) != id) continue;
                    var block = manager.GetComponentData<Block>(candidate);
                    var buffer = manager.GetBuffer<Cell>(candidate, isReadOnly: true);
                    cells.Read(size, block.m_Size, buffer.Length, unzoned, index => buffer[index]);
                    zoneBlock = candidate;
                    break; // P_ParcelUpdateSystem maintains one zoning block per lot.
                }
                bool complete = zoneBlock != Entity.Null && cells.Total > 0 && cells.Total == size.x * size.y;
                bool uniform = complete && cells.Counts.Count == 1;
                var preZone = (ZoneType)parcelType.GetField("m_PreZoneType").GetValue(parcel);
                int flags = Convert.ToInt32(parcelType.GetField("m_State").GetValue(parcel));
                items.Add(new
                {
                    parcel = PlatterRef(id), prefab = PrefabNameOf(id), width = size.x, depth = size.y,
                    position = new { x = p.x, y = p.y, z = p.z },
                    rotationDegrees = math.degrees(math.atan2(forward.x, forward.z)),
                    footprint = new[] { quad.a, quad.b, quad.c, quad.d }.Select(q => new { x = q.x, z = q.y }).ToArray(),
                    road = PlatterRef(road), roadPrefab = road == Entity.Null ? null : PrefabNameOf(road),
                    curvePosition = road == Entity.Null ? null : (float?)parcelType.GetField("m_CurvePosition").GetValue(parcel),
                    building = PlatterRef(building), buildingPrefab = building == Entity.Null ? null : PrefabNameOf(building),
                    linked, spawnable = manager.HasComponent(id, ComponentType.ReadOnly(Component("ParcelSpawnable"))),
                    flags, frontage = new { front = (flags & 32) != 0, back = (flags & 16) != 0,
                        left = (flags & 4) != 0, right = (flags & 8) != 0 },
                    zoneBlock = PlatterRef(zoneBlock), preZone = ZoneName(preZone.m_Index), complete,
                    uniform = complete ? (bool?)uniform : null, zone = uniform ? ZoneName(cells.Counts.First().Key) : null,
                    zones = cells.Counts.Select(kv => new { index = kv.Key, zone = ZoneName(kv.Key), count = kv.Value }).ToArray(),
                    cellCount = cells.Total, visibleCells = cells.Visible, occupiedCells = cells.Occupied, blockedCells = cells.Blocked,
                });
            }
            return BridgeResponse.Json(new
            {
                total = matches.Count, offset = filter.Offset, returned = items.Count, parcels = items,
                nextOffset = filter.Offset < matches.Count - filter.Limit ? (int?)(filter.Offset + filter.Limit) : null,
                note = "Spatial filters use parcel centers. Width and depth are 8 m cells. Zones count actual lot cells. " +
                    "A null zone in the breakdown is unzoned. preZone is Platter's summary. linked checks the building's back-reference.",
            });
        }
    }
}
