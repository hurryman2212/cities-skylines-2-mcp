using System;
using System.Collections;
using System.Reflection;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        internal sealed class PlatterEditInput
        {
            internal Entity Parcel;
            internal string Zone;
            internal bool Remove, DryRun = true;

            internal string Parse(BridgeRequest request)
            {
                if (request.Path != "/build/platter/edit" || request.Method != "POST" || !string.IsNullOrEmpty(request.Body))
                    return "use POST /build/platter/edit with query arguments";
                foreach (string key in request.Query.Keys)
                    if (key != "parcel" && key != "action" && key != "zone" && key != "dryRun")
                        return "unknown Platter edit option";
                if (!request.Query.TryGetValue("parcel", out string id) || !TryParseEntityRef(id, out Parcel)
                    || Parcel.Index <= 0 || Parcel.Version <= 0) return "provide a parcel index:version";
                if (!request.Query.TryGetValue("action", out var action) || (action != "zone" && action != "remove"))
                    return "action must be zone or remove";
                Remove = action == "remove";
                if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out DryRun))
                    return "dryRun must be true or false";
                request.Query.TryGetValue("zone", out Zone);
                if (Remove && Zone != null) return "remove does not take a zone";
                if (!Remove && string.IsNullOrWhiteSpace(Zone)) return "provide an exact zone name or None";
                if (Zone == "None") Zone = "PlatterUnzoned";
                return null;
            }
        }

        // Never submit a partial lot. The backing block has extra rows for
        // shallow parcels, which must not be selected or counted.
        internal static bool PlatterEditMask(int2 size, int2 block, int4 valid, int length, Func<int, Cell> read,
            ZoneType target, BridgeToolSystem.ZoneBlockChanges change)
        {
            if (size.x < 1 || size.x > 8 || size.y < 2 || size.y > 6 || block.x != size.x || block.y != 6
                || length != block.x * block.y || !valid.Equals(new int4(0, size.x, 0, size.y))) return false;
            const CellFlags unsafeFlags = CellFlags.Occupied | CellFlags.Blocked | CellFlags.Overridden
                | CellFlags.Shared | CellFlags.Selected | CellFlags.Updating;
            for (int i = 0; i < size.x * size.y; i++)
            {
                var cell = read(i);
                if ((cell.m_State & (unsafeFlags | CellFlags.Visible)) != CellFlags.Visible)
                {
                    change.Cells.Clear();
                    return false;
                }
                if (!cell.m_Zone.Equals(target)) change.Cells[i] = target;
            }
            return true;
        }

        // During a relink, one direction may be updated before the other.
        private static bool PlatterHasLink<T>(EntityManager manager, Entity id) where T : unmanaged, IComponentData
        {
            using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<T>(), ComponentType.Exclude<Deleted>());
            using var links = query.ToComponentDataArray<T>(Allocator.Temp);
            var field = typeof(T).GetField("m_Parcel");
            foreach (T link in links)
                if ((Entity)field.GetValue(link) == id) return true;
            return false;
        }

        // The game's marquee can visit several overlapping zoning blocks.
        // Refuse a selection that would paint a neighbor's visible cells.
        private struct ParcelNeighbors : INativeQuadTreeIterator<Entity, Bounds2>
        {
            public EntityManager Manager;
            public Entity Target;
            public Quad2 Brush;
            public bool Conflict;

            public bool Intersect(Bounds2 bounds) => !Conflict && MathUtils.Intersect(bounds, Brush);

            public void Iterate(Bounds2 bounds, Entity entity)
            {
                if (entity == Target || !Intersect(bounds) || !Manager.HasComponent<Block>(entity)
                    || !Manager.HasBuffer<Cell>(entity) || Manager.HasComponent<Deleted>(entity)
                    || Manager.HasComponent<Temp>(entity)) return;
                var block = Manager.GetComponentData<Block>(entity);
                var cells = Manager.GetBuffer<Cell>(entity, true);
                for (int i = 0; i < cells.Length && block.m_Size.x > 0; ++i)
                {
                    if (!IsPrimaryZoneCell(cells[i].m_State)) continue;
                    var position = ZoneUtils.GetCellPosition(block, new int2(i % block.m_Size.x, i / block.m_Size.x));
                    if (!MathUtils.Intersect(Brush, position.xz)) continue;
                    Conflict = true;
                    return;
                }
            }
        }

        private BridgeResponse PlatterEdit(BridgeRequest request, Assembly platter)
        {
            var input = new PlatterEditInput();
            string problem = input.Parse(request);
            if (problem != null) return BridgeResponse.Error(400, problem);
            var manager = EntityManager;
            Entity id = input.Parcel;
            Type Component(string name) => platter.GetType("Platter.Components." + name, true);
            bool Gone(Entity e) => !manager.Exists(e) || manager.HasComponent<Deleted>(e);
            bool Live(Entity e) => e != Entity.Null && !Gone(e) && !manager.HasComponent<Temp>(e);
            if (!Live(id) || !manager.HasComponent<Game.Objects.Transform>(id) || !manager.HasComponent<PrefabRef>(id)
                || !manager.HasComponent(id, ComponentType.ReadOnly(Component("Initialized")))
                || manager.HasComponent(id, ComponentType.ReadOnly(Component("ParcelPlaceholder")))
                || manager.HasComponent<Owner>(id)) return BridgeResponse.Error(404, "missing, stale or non-standalone parcel");
            object parcel = ReadPlatterComponent(manager, id, Component("Parcel"));
            if (parcel == null) return BridgeResponse.Error(404, "not a Platter parcel");
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            if ((Entity)PmProjectApi.Read(parcel, "m_Building") != Entity.Null ||
                (bool)typeof(RequestHandlers).GetMethod(nameof(PlatterHasLink), flags)
                    .MakeGenericMethod(Component("LinkedParcel")).Invoke(null, new object[] { manager, id }))
                return BridgeResponse.Error(409, "parcel has a linked building");

            Entity prefab = manager.GetComponentData<PrefabRef>(id).m_Prefab;
            var prefabs = World.GetExistingSystemManaged<PrefabSystem>();
            object data = ReadPlatterComponent(manager, prefab, Component("ParcelData"));
            if (data == null || !prefabs.TryGetPrefab<PrefabBase>(prefab, out var lot)
                || lot.GetType() != platter.GetType("Game.Prefabs.ParcelPrefab") || IsLocked(prefab))
                return BridgeResponse.Error(409, "parcel prefab missing, invalid or locked");
            int2 size = (int2)PmProjectApi.Read(data, "m_LotSize");
            Entity[] Blocks() => (Entity[])typeof(RequestHandlers).GetMethod(nameof(PlatterSubBlocks), flags)
                .MakeGenericMethod(Component("ParcelSubBlock")).Invoke(null, new object[] { manager, id });
            var blocks = Blocks();
            if (blocks.Length != 1 || !Live(blocks[0])) return BridgeResponse.Error(409, "parcel lacks one live zoning block");
            Entity block = blocks[0];
            var owner = ReadPlatterComponent(manager, block, Component("ParcelOwner"));
            if (owner == null || (Entity)PmProjectApi.Read(owner, "m_Owner") != id
                || !manager.HasComponent<Block>(block) || !manager.HasComponent<ValidArea>(block)
                || !manager.HasBuffer<Cell>(block) || !manager.HasComponent<PrefabRef>(block)
                || !manager.HasComponent<ZoneBlockData>(manager.GetComponentData<PrefabRef>(block).m_Prefab))
                return BridgeResponse.Error(409, "incomplete or mismatched parcel block");

            Entity zoneEntity = Entity.Null;
            PrefabBase zonePrefab = null;
            ZoneType target = ZoneType.None;
            if (!input.Remove)
            {
                if (!TryFindPrefabByName(ZonePrefabQuery, input.Zone, out zoneEntity, out zonePrefab)
                    || zonePrefab.name != input.Zone) return BridgeResponse.Error(404, "use an exact zone name or None");
                target = manager.GetComponentData<ZoneData>(zoneEntity).m_ZoneType;
                var cache = World.GetExistingSystemManaged(platter.GetType("Platter.Systems.P_ZoneCacheSystem", true));
                var zones = (IDictionary)PmProjectApi.Read(cache, "ZoneUIData");
                if (!zones.Contains(target.m_Index) || IsLocked(zoneEntity) || target.Equals(ZoneType.None)
                    || !manager.IsComponentEnabled<PrefabData>(zoneEntity))
                    return BridgeResponse.Error(409, "zone unavailable or locked");
            }
            bool ReadMask(BridgeToolSystem.ZoneBlockChanges mask)
            {
                var cells = manager.GetBuffer<Cell>(block, true);
                return PlatterEditMask(size, manager.GetComponentData<Block>(block).m_Size,
                    manager.GetComponentData<ValidArea>(block).m_Area, cells.Length, i => cells[i], target, mask);
            }
            var change = new BridgeToolSystem.ZoneBlockChanges { Block = block };
            if (!ReadMask(change)) return BridgeResponse.Error(409, "parcel cells are incomplete, occupied, hidden, shared or blocked");
            int total = size.x * size.y;
            int changed = input.Remove ? total : change.Cells.Count;
            // Select centers with half a metre of tolerance, including a
            // one-cell-wide lot. Rotate the brush with the actual parcel.
            var transform = manager.GetComponentData<Game.Objects.Transform>(id);
            var quad = Game.Buildings.BuildingUtils.CalculateCorners(
                transform.m_Position, transform.m_Rotation, (float2)size * 4f - 3.5f);
            if (!input.Remove && changed > 0)
            {
                var tree = World.GetOrCreateSystemManaged<Game.Zones.SearchSystem>().GetSearchTree(true, out var dependencies);
                dependencies.Complete();
                var neighbors = new ParcelNeighbors { Manager = manager, Target = block, Brush = quad.xz };
                tree.Iterate(ref neighbors);
                if (neighbors.Conflict) return BridgeResponse.Error(409, "another visible zone block overlaps the parcel");
            }
            BridgeResponse Result(bool applied) => BridgeResponse.Json(new
            {
                parcel = PlatterRef(id), action = input.Remove ? "remove" : "zone", zone = input.Zone,
                dryRun = input.DryRun, cellCount = total, changedCells = applied ? changed : 0,
                wouldChange = changed, applied, verified = !input.DryRun, removed = applied && input.Remove,
            });
            if (input.DryRun || changed == 0) return Result(false);
            if (GridToolsBusy()) return BridgeResponse.Error(409, "construction tool busy");
            var tool = World.GetExistingSystemManaged<BridgeToolSystem>();
            var deferred = World.GetExistingSystemManaged<BridgeGridBuilderSystem>();
            if (tool == null || deferred == null) return BridgeResponse.Error(503, "construction systems unavailable");
            var proxy = new BridgeRequest { Method = request.Method, Path = request.Path };
            bool queued = input.Remove ? tool.TryQueueDemolish(id, lot.name, proxy)
                : tool.TryQueueZone(zoneEntity, zonePrefab, quad, ZoningFlags.Marquee | ZoningFlags.Zone | ZoningFlags.Overwrite, proxy);
            if (!queued) return BridgeResponse.Error(409, "construction tool busy");
            deferred.Defer(proxy, request, response =>
            {
                if (response.Status != 200) return response;
                bool verified = false;
                if (ActivePlatter() == platter)
                {
                    if (input.Remove) verified = Gone(id) && Gone(block);
                    else if (Live(id) && Live(block) && Blocks() is { Length: 1 } live && live[0] == block)
                    {
                        var check = new BridgeToolSystem.ZoneBlockChanges();
                        verified = ReadMask(check) && check.Cells.Count == 0;
                    }
                }
                return verified ? Result(true) : BridgeResponse.Error(500,
                    "parcel edit submitted but not verified. Inspect cs2_platter_parcels before retrying");
            });
            return null;
        }
    }
}
