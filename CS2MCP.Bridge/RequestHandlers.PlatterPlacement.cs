using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Mathematics;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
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
        internal sealed class PlatterLotInput
        {
            public int2 Size;
            public float3 Position;
            public float Degrees;
            public bool DryRun = true;
            public string Zone;

            public string Parse(BridgeRequest request, int4 limits)
            {
                bool lookup = request.Path == "/platter/sizes";
                if ((!lookup && request.Path != "/build/platter/place") || request.Method != (lookup ? "GET" : "POST"))
                    return "use GET /platter/sizes or POST /build/platter/place";
                if (!string.IsNullOrEmpty(request.Body)) return "use query arguments only";
                foreach (string key in request.Query.Keys)
                {
                    if (key == "zone") continue;
                    if (lookup || (key != "width" && key != "depth" && key != "x" && key != "z"
                        && key != "rotation" && key != "dryRun")) return "unknown Platter placement option";
                }
                if (request.Query.TryGetValue("zone", out Zone) && string.IsNullOrWhiteSpace(Zone))
                    return "supply a zone name or omit zone";
                if (lookup) return null;
                if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out DryRun))
                    return "dryRun must be true or false";
                if (!request.TryGetInt("width", out Size.x) || !request.TryGetInt("depth", out Size.y)
                    || math.any(Size < limits.xy) || math.any(Size > limits.zw))
                    return $"lot width must be {limits.x}..{limits.z} and depth {limits.y}..{limits.w} cells";
                if (!ReadPropPose(request, out Position, out Degrees)) return "provide finite world x,z and optional rotation in degrees";
                float angle = math.radians(Degrees);
                float2 extent = 4f * (math.abs(math.cos(angle)) * (float2)Size + math.abs(math.sin(angle)) * (float2)Size.yx);
                if (math.any(math.abs(Position.xz) + extent > kWorldHalfSize)) return "parcel extends outside the world";
                return null;
            }
        }

        // Use the temporary object, whose geometry participates in validation.
        // Platter swaps it for the permanent marker after the game applies it.
        private bool PlatterPair(Assembly mod, object factory, int2 size, out PrefabBase placeholder,
            out Entity preview, out Entity permanent)
        {
            preview = permanent = Entity.Null;
            placeholder = null;
            object[] args = { size, null };
            if (!(bool)PmProjectApi.Call(factory, "TryGetSizedPlaceholderPrefab", args)
                || !(args[1] is StaticObjectPrefab candidate) || candidate.GetType() != mod.GetType("Game.Prefabs.ParcelPlaceholderPrefab")
                || (int)PmProjectApi.Read(candidate, "m_LotWidth") != size.x || (int)PmProjectApi.Read(candidate, "m_LotDepth") != size.y)
                return false;
            var prefabs = World.GetExistingSystemManaged<PrefabSystem>();
            if (!prefabs.TryGetEntity(candidate, out preview) || !EntityManager.HasComponent<PlaceableObjectData>(preview)
                || !EntityManager.HasComponent<ObjectGeometryData>(preview) || IsLocked(preview)) return false;
            object[] pair = { preview, null };
            if (!(bool)PmProjectApi.Call(factory, "TryGetParcelPair", pair) || !(pair[1] is Entity entity)
                || !prefabs.TryGetPrefab<PrefabBase>(entity, out var target) || target.GetType() != mod.GetType("Game.Prefabs.ParcelPrefab")
                || IsLocked(entity)) return false;
            permanent = entity;
            placeholder = candidate;
            return true;
        }

        private BridgeResponse PlatterPlacement(BridgeRequest request, Assembly platter)
        {
            if (!TryGetCity(out _, out var error)) return error;
            object Existing(string name) => World.GetExistingSystemManaged(platter.GetType("Platter.Systems." + name, true));
            object factory = Existing("P_PrefabsCreateSystem");
            object ui = Existing("P_UISystem");
            object cache = Existing("P_ZoneCacheSystem");
            object buildings = Existing("P_BuildingCacheSystem");
            if (factory == null || ui == null || cache == null || buildings == null)
                return BridgeResponse.Error(409, "Platter systems are not ready");
            int4 limits = (int4)PmProjectApi.Read(factory.GetType(), "AvailableParcelLotSizes");
            var input = new PlatterLotInput();
            string problem = input.Parse(request, limits);
            if (problem != null) return BridgeResponse.Error(400, problem);

            ZoneType selected = (ZoneType)PmProjectApi.Read(ui, "PreZoneType");
            var supported = (IDictionary)PmProjectApi.Read(cache, "ZoneUIData");
            var names = GetZoneNames();
            if (!names.TryGetValue(selected.m_Index, out string currentZone) || !supported.Contains(selected.m_Index))
                return BridgeResponse.Error(409, "Platter has no active pre-zone yet");
            string zone = input.Zone ?? currentZone;
            if (!TryFindPrefabByName(ZonePrefabQuery, zone, out Entity zoneEntity, out PrefabBase zonePrefab))
                return BridgeResponse.Error(404, "unknown zone. See cs2_list_zones");
            ZoneType requested = EntityManager.GetComponentData<ZoneData>(zoneEntity).m_ZoneType;
            if (!supported.Contains(requested.m_Index)) return BridgeResponse.Error(400, "Platter does not support this zone");
            bool locked = IsLocked(zoneEntity);
            bool unzoned = requested.Equals((ZoneType)PmProjectApi.Read(cache.GetType(), "UnzonedZoneType"));
            if (request.Path == "/platter/sizes")
            {
                var sizes = new List<object>();
                for (int width = limits.x; width <= limits.z; width++)
                {
                    for (int depth = limits.y; depth <= limits.w; depth++)
                    {
                        bool available = PlatterPair(platter, factory, new int2(width, depth), out var asset, out _, out _);
                        object counts = unzoned ? null : PmProjectApi.Call(buildings, "GetBuildingAccessCount", requested.m_Index, width, depth);
                        sizes.Add(new
                        {
                            width, depth, available, prefab = available ? asset.name : null,
                            buildingCount = unzoned ? (int?)null : (int)PmProjectApi.Read(counts, "Total"),
                            access = counts
                        });
                    }
                }
                return BridgeResponse.Json(new
                {
                    currentZone, zone = zonePrefab.name, locked, unzoned, count = sizes.Count, sizes,
                    note = "Sizes are in 8 m cells. Counts are level-one assets, not a guarantee of growth. Placement uses the active pre-zone."
                });
            }

            if (!selected.Equals(requested))
                return BridgeResponse.Error(409, $"active Platter pre-zone is '{currentZone}'. Select '{zonePrefab.name}' in Platter first");
            if (locked) return BridgeResponse.Error(409, "selected zone is locked");
            if (!PlatterPair(platter, factory, input.Size, out var placeholder, out var preview, out var permanent))
                return BridgeResponse.Error(409, "Platter lot prefab unavailable or locked");

            var heights = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
            var position = input.Position;
            position.y = TerrainUtils.SampleHeight(ref heights, position);
            var rotation = quaternion.RotateY(math.radians(input.Degrees));
            var parcelType = platter.GetType("Platter.Components.Parcel", true);
            if (PlatterOverlaps(platter, parcelType, position, rotation, input.Size, limits.zw))
                return BridgeResponse.Error(409, "the requested parcel overlaps a building or an existing parcel");
            if (input.DryRun)
            {
                return BridgeResponse.Json(new
                {
                    dryRun = true, placed = false, prefab = placeholder.name, currentZone,
                    width = input.Size.x, depth = input.Size.y, rotation = input.Degrees,
                    position = new { x = position.x, y = position.y, z = position.z },
                    note = "Preview of footprint and active zone. Full game validation runs only on submission."
                });
            }

            if (GridToolsBusy()) return BridgeResponse.Error(409, "construction tool busy");
            var proxy = new BridgeRequest { Method = request.Method, Path = request.Path };
            var tool = World.GetOrCreateSystemManaged<BridgeToolSystem>();
            if (!tool.TryQueuePlacement(preview, placeholder, position, rotation, proxy))
                return BridgeResponse.Error(409, "another build operation is in progress, retry shortly");
            World.GetOrCreateSystemManaged<BridgeGridBuilderSystem>().Defer(proxy, request, result =>
                result.Status != 200 ? result : PlatterReadPlacement(parcelType, permanent, position, selected, currentZone, input));
            return null;
        }

        private EntityQuery PlatterPlacedQuery(Type parcelType) => EntityManager.CreateEntityQuery(
            ComponentType.ReadOnly(parcelType), ComponentType.ReadOnly<Transform>(), ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());

        private bool PlatterOverlaps(Assembly platter, Type parcelType, float3 position, quaternion rotation, int2 size, int2 maxSize)
        {
            // A narrow inset permits flush neighbours, including rotated lots.
            Quad2 area = BuildingUtils.CalculateCorners(position, rotation, (float2)size * 4f - 0.01f).xz;
            float radius = math.length((float2)size) * 4f;
            using (var buildings = PlacedBuildingQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity building in buildings)
                {
                    Entity prefab = EntityManager.GetComponentData<PrefabRef>(building).m_Prefab;
                    if (!EntityManager.HasComponent<BuildingData>(prefab)) continue;
                    int2 lot = EntityManager.GetComponentData<BuildingData>(prefab).m_LotSize;
                    Transform transform = EntityManager.GetComponentData<Transform>(building);
                    if (math.distance(position.xz, transform.m_Position.xz) > radius + 4f * math.length((float2)lot)) continue;
                    if (MathUtils.Intersect(area, BuildingUtils.CalculateCorners(transform, lot).xz)) return true;
                }
            }
            using var query = PlatterPlacedQuery(parcelType);
            using var parcels = query.ToEntityArray(Allocator.Temp);
            var dataType = platter.GetType("Platter.Components.ParcelData", true);
            float searchRadius = radius + 4f * math.length((float2)maxSize);
            foreach (Entity parcel in parcels)
            {
                Transform transform = EntityManager.GetComponentData<Transform>(parcel);
                if (math.distance(position.xz, transform.m_Position.xz) > searchRadius) continue;
                Entity prefab = EntityManager.GetComponentData<PrefabRef>(parcel).m_Prefab;
                object data = ReadPlatterComponent(EntityManager, prefab, dataType);
                if (data == null || MathUtils.Intersect(area,
                    BuildingUtils.CalculateCorners(transform, (int2)PmProjectApi.Read(data, "m_LotSize")).xz)) return true;
            }
            return false;
        }

        private BridgeResponse PlatterReadPlacement(Type parcelType, Entity permanent, float3 position, ZoneType selected,
            string zone, PlatterLotInput input)
        {
            using var query = PlatterPlacedQuery(parcelType);
            using var parcels = query.ToEntityArray(Allocator.Temp);
            foreach (Entity id in parcels)
            {
                if (EntityManager.GetComponentData<PrefabRef>(id).m_Prefab != permanent ||
                    math.distance(position.xz, EntityManager.GetComponentData<Transform>(id).m_Position.xz) > 0.1f) continue;
                object lot = ReadPlatterComponent(EntityManager, id, parcelType);
                if (lot == null || !selected.Equals((ZoneType)PmProjectApi.Read(lot, "m_PreZoneType"))) break;
                return BridgeResponse.Json(new
                {
                    placed = true, dryRun = false, parcel = $"{id.Index}:{id.Version}", zone,
                    width = input.Size.x, depth = input.Size.y, rotation = input.Degrees,
                    position = new { x = position.x, y = position.y, z = position.z },
                    note = "Parcel confirmed. Road access and building growth are evaluated separately."
                });
            }
            return BridgeResponse.Error(500, "placement submitted but permanent parcel and pre-zone not verified. Inspect the parcel list before retrying");
        }
    }
}
