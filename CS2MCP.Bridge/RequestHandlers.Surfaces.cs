using System;
using System.Collections.Generic;
using System.Linq;
using Game.Areas;
using Game.Common;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Surface = Game.Areas.Surface;
using AreaNode = Game.Areas.Node;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private EntityQuery m_SurfaceTypes;
        private EntityQuery m_Surfaces;
        private bool m_SurfaceQueriesCreated;

        private BridgeResponse HandleSurfaces(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error)) return error;
            if (!m_SurfaceQueriesCreated)
            {
                m_SurfaceTypes = EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<PrefabData>(), ComponentType.ReadOnly<SurfaceData>(),
                    ComponentType.ReadOnly<UIObjectData>(),
                    ComponentType.ReadOnly<RenderedAreaData>(), ComponentType.ReadOnly<AreaGeometryData>(),
                    ComponentType.ReadOnly<AreaData>());
                m_Surfaces = EntityManager.CreateEntityQuery(new EntityQueryDesc
                {
                    All = new[]
                    {
                        ComponentType.ReadOnly<Surface>(), ComponentType.ReadOnly<Area>(),
                        ComponentType.ReadOnly<AreaNode>(), ComponentType.ReadOnly<PrefabRef>(),
                        ComponentType.ReadOnly<Game.Areas.Geometry>(),
                    },
                    None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() },
                });
                m_SurfaceQueriesCreated = true;
            }
            switch (request.Path)
            {
                case "/surfaces/types": return SurfaceTypes(request);
                case "/surfaces/list": return ListSurfaces(request);
                case "/build/surfaces/draw": return ChangeSurface(request, SurfaceAction.Draw);
                case "/build/surfaces/replace": return ChangeSurface(request, SurfaceAction.Replace);
                case "/build/surfaces/layer": return ChangeSurface(request, SurfaceAction.Layer);
                default: return BridgeResponse.Error(404, "unknown surface endpoint");
            }
        }

        private bool IsRenderedSurface(Entity prefab)
        {
            if (!EntityManager.HasComponent<SurfaceData>(prefab)
                || !EntityManager.HasComponent<AreaGeometryData>(prefab)
                || !EntityManager.HasComponent<RenderedAreaData>(prefab)) return false;
            AreaGeometryData geometry = EntityManager.GetComponentData<AreaGeometryData>(prefab);
            return geometry.m_Type == Game.Areas.AreaType.Surface
                && (geometry.m_Flags & Game.Areas.GeometryFlags.HiddenIngame) == 0;
        }

        private BridgeResponse SurfaceTypes(BridgeRequest request)
        {
            request.Query.TryGetValue("query", out string search);
            var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            var items = new List<object>();
            using (NativeArray<Entity> entities = m_SurfaceTypes.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!SelectableSurface(entity)) continue;
                    var prefab = prefabs.GetPrefab<PrefabBase>(entity) as SurfacePrefab;
                    if (prefab == null || (!string.IsNullOrEmpty(search)
                        && prefab.name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                    AreaGeometryData data = EntityManager.GetComponentData<AreaGeometryData>(entity);
                    items.Add(new
                    {
                        name = prefab.name,
                        locked = IsLocked(entity),
                        minEdgeMeters = AreaUtils.GetMinNodeDistance(data),
                        flags = data.m_Flags.ToString(),
                    });
                }
            }
            return BridgeResponse.Json(new { count = items.Count, prefabs = items, stalenessWarning = LockStalenessWarning });
        }

        // Existing surfaces may use an internal material. Only offer menu
        // materials as destinations, never the missing-area fallback or placeholders.
        private bool SelectableSurface(Entity entity) =>
            IsRenderedSurface(entity) && EntityManager.GetComponentData<UIObjectData>(entity).m_Group != Entity.Null;

        // Native AreaToolSystem permits replacement of standalone surfaces and those
        // rooted in a building. Traverse the whole owner chain, including upgrades.
        private bool SurfaceOwner(Entity surface, out Entity owner, out Entity building)
        {
            owner = building = Entity.Null;
            if (!EntityManager.HasComponent<Owner>(surface)) return true;
            owner = EntityManager.GetComponentData<Owner>(surface).m_Owner;
            Entity current = owner;
            for (int depth = 0; depth < 32 && current != Entity.Null; depth++)
            {
                if (!EntityManager.Exists(current) || EntityManager.HasComponent<Deleted>(current)
                    || EntityManager.HasComponent<Temp>(current)) return false;
                if (!EntityManager.HasComponent<Owner>(current))
                {
                    if (!EntityManager.HasComponent<Game.Buildings.Building>(current)) return false;
                    building = current;
                    return true;
                }
                current = EntityManager.GetComponentData<Owner>(current).m_Owner;
            }
            return false;
        }

        private SurfaceLayer CurrentSurfaceLayer(Entity area)
        {
            return EntityManager.HasComponent<SurfaceLayerData>(area)
                ? EntityManager.GetComponentData<SurfaceLayerData>(area).m_Layer : SurfaceLayer.None;
        }

        private BridgeResponse ListSurfaces(BridgeRequest request)
        {
            Entity target = Entity.Null, ownerFilter = Entity.Null;
            if ((request.Query.TryGetValue("surface", out string id) && (!TryParseEntityRef(id, out target) || target == Entity.Null))
                || (request.Query.TryGetValue("owner", out string who) && (!TryParseEntityRef(who, out ownerFilter) || ownerFilter == Entity.Null)))
                return BridgeResponse.Error(400, "expected an entity index:version for surface or owner");
            bool spatial = request.Query.ContainsKey("x") || request.Query.ContainsKey("z") || request.Query.ContainsKey("radius");
            float x = 0, z = 0, radius = 100;
            if (spatial && (!request.TryGetFloat("x", out x) || !request.TryGetFloat("z", out z)
                || !math.isfinite(x) || !math.isfinite(z)
                || (request.Query.ContainsKey("radius") && (!request.TryGetFloat("radius", out radius)
                    || !math.isfinite(radius) || radius <= 0 || radius > 2000))))
                return BridgeResponse.Error(400, "provide finite x,z and optionally radius in (0, 2000]");
            int limit = request.TryGetInt("limit", out int n) ? math.clamp(n, 1, 200) : 50;
            int offset = request.TryGetInt("offset", out int skip) ? Math.Max(skip, 0) : 0;
            request.Query.TryGetValue("query", out string search);
            request.TryGetBool("points", out bool includePoints);
            var found = new List<(Entity area, float distance, Entity owner, Entity building)>();
            using (NativeArray<Entity> areas = m_Surfaces.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity area in areas)
                {
                    if (target != Entity.Null && target != area) continue;
                    Game.Areas.Geometry geo = EntityManager.GetComponentData<Game.Areas.Geometry>(area);
                    // Distance to bounds includes large surfaces spanning the search point.
                    var point = new float2(x, z);
                    float distance = spatial ? math.distance(point, math.clamp(point, geo.m_Bounds.min.xz, geo.m_Bounds.max.xz)) : 0;
                    if (distance > radius || !IsRenderedSurface(EntityManager.GetComponentData<PrefabRef>(area).m_Prefab)
                        || !SurfaceOwner(area, out Entity owner, out Entity building)
                        || (ownerFilter != Entity.Null && ownerFilter != owner && ownerFilter != building)
                        || (EntityManager.GetComponentData<Area>(area).m_Flags & AreaFlags.Complete) == 0) continue;
                    if (!string.IsNullOrEmpty(search) && (PrefabNameOf(area) ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    found.Add((area, distance, owner, building));
                }
            }
            var items = new List<object>();
            foreach (var match in found.OrderBy(v => v.distance).ThenBy(v => v.area.Index).Skip(offset).Take(limit))
            {
                Entity area = match.area;
                var geo = EntityManager.GetComponentData<Game.Areas.Geometry>(area);
                var nodes = EntityManager.GetBuffer<AreaNode>(area, true);
                List<object> polygon = null;
                if (includePoints || target != Entity.Null)
                {
                    polygon = new List<object>(nodes.Length);
                    for (int i = 0; i < nodes.Length; i++)
                        polygon.Add(new { x = nodes[i].m_Position.x, z = nodes[i].m_Position.z });
                }
                items.Add(new
                {
                    surface = SurfacePlan.Id(area),
                    prefab = PrefabNameOf(area),
                    owner = SurfacePlan.Id(match.owner),
                    building = SurfacePlan.Id(match.building),
                    layer = CurrentSurfaceLayer(area).ToString().ToLowerInvariant(),
                    canChangeLayer = match.owner == Entity.Null,
                    center = new { x = geo.m_CenterPosition.x, z = geo.m_CenterPosition.z },
                    squareMeters = geo.m_SurfaceArea, corners = nodes.Length, points = polygon,
                });
            }
            return BridgeResponse.Json(new { matched = found.Count, offset, returned = items.Count, surfaces = items });
        }

        private BridgeResponse ChangeSurface(BridgeRequest request, SurfaceAction action)
        {
            if (!string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase))
                return BridgeResponse.Error(405, "surface changes require POST");
            var plan = new SurfacePlan { Action = action };
            if (request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out plan.DryRun))
                return BridgeResponse.Error(400, "dryRun must be true or false");
            bool draw = action == SurfaceAction.Draw;
            if (draw && request.Query.ContainsKey("surface"))
                return BridgeResponse.Error(400, "drawing creates a new standalone surface");
            if (!draw)
            {
                if (request.Query.ContainsKey("points")) return BridgeResponse.Error(400, "only draw accepts points");
                if (!request.Query.TryGetValue("surface", out string id) || !TryParseEntityRef(id, out plan.Original)
                    || plan.Original.Index <= 0 || !EntityManager.Exists(plan.Original)
                    || !EntityManager.HasComponent<Surface>(plan.Original)
                    || !EntityManager.HasComponent<Area>(plan.Original) || !EntityManager.HasBuffer<AreaNode>(plan.Original)
                    || !EntityManager.HasComponent<PrefabRef>(plan.Original) || EntityManager.HasComponent<Temp>(plan.Original)
                    || EntityManager.HasComponent<Deleted>(plan.Original) || EntityManager.HasComponent<Hidden>(plan.Original))
                    return BridgeResponse.Error(404, "surface unavailable or stale; refresh cs2_list_surfaces");
                plan.SourcePrefab = EntityManager.GetComponentData<PrefabRef>(plan.Original).m_Prefab;
                if (!IsRenderedSurface(plan.SourcePrefab)
                    || (EntityManager.GetComponentData<Area>(plan.Original).m_Flags & AreaFlags.Complete) == 0
                    || !SurfaceOwner(plan.Original, out plan.Owner, out _))
                    return BridgeResponse.Error(409, "expected a complete visible standalone or building-owned surface");
                plan.Layer = CurrentSurfaceLayer(plan.Original);
                var nodes = EntityManager.GetBuffer<AreaNode>(plan.Original, true);
                plan.Nodes = new AreaNode[nodes.Length];
                for (int i = 0; i < nodes.Length; i++) plan.Nodes[i] = nodes[i];
            }

            request.Query.TryGetValue("layer", out string layer);
            string layerError = plan.SelectLayer(layer);
            if (layerError != null) return BridgeResponse.Error(plan.Owner == Entity.Null ? 400 : 409, layerError);
            if (draw || action == SurfaceAction.Replace)
            {
                if (!request.Query.TryGetValue("prefab", out string name) || string.IsNullOrWhiteSpace(name)
                    || !TryFindPrefabByName(m_SurfaceTypes, name, out plan.Prefab, out plan.Asset)
                    || !(plan.Asset is SurfacePrefab) || !SelectableSurface(plan.Prefab))
                    return BridgeResponse.Error(404, "unknown or hidden rendered surface; use cs2_surface_types");
                if (IsLocked(plan.Prefab)) return BridgeResponse.Error(409, "surface prefab is milestone-locked");
            }
            else
            {
                plan.Prefab = plan.SourcePrefab;
                plan.Asset = World.GetOrCreateSystemManaged<PrefabSystem>().GetPrefab<PrefabBase>(plan.Prefab);
            }
            if (draw)
            {
                float min = AreaUtils.GetMinNodeDistance(EntityManager.GetComponentData<AreaGeometryData>(plan.Prefab));
                request.Query.TryGetValue("points", out string raw);
                string problem = SurfacePolygon.Parse(raw, min, out var points);
                if (problem != null) return BridgeResponse.Error(400, problem);
                var heights = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
                plan.Nodes = new AreaNode[points.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    float3 p = new float3(points[i].X, 0f, points[i].Z);
                    p.y = TerrainUtils.SampleHeight(ref heights, p);
                    plan.Nodes[i] = new AreaNode(p, float.MinValue);
                }
            }
            else if (plan.Prefab == plan.SourcePrefab && plan.Layer == CurrentSurfaceLayer(plan.Original))
            {
                return BridgeResponse.Json(new { changed = false, dryRun = plan.DryRun, surface = SurfacePlan.Id(plan.Original), note = "already matches" });
            }
            if (GridToolsBusy() || !World.GetOrCreateSystemManaged<BridgeSurfaceToolSystem>().TryQueue(plan, request))
                return BridgeResponse.Error(409, "another construction operation is in progress");
            return null;
        }
    }
}
