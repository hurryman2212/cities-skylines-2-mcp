using System.Collections.Generic;
using System.Reflection;
using Game.Areas;
using Game.Prefabs;
using Game.UI;
using Game.UI.InGame;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private EntityQuery m_ParkAreaQuery;
        private bool m_ParkAreaQueryCreated;

        private BridgeResponse HandleParks(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (request.Path == "/parks/list")
            {
                return ListParks();
            }
            if (request.Path != "/parks/detail" && request.Path != "/build/parks/edit" && request.Path != "/build/parks/delete")
            {
                return BridgeResponse.Error(404, "unknown park operation");
            }

            // The native UI falls back to the selected park for Entity.Null. Never
            // allow missing IDs, ordinary districts, temporary areas or stale IDs.
            if (!request.Query.TryGetValue("park", out string raw) || !TryParseEntityRef(raw, out Entity park)
                || park.Index <= 0 || park.Version <= 0)
            {
                return BridgeResponse.Error(400, "provide a park index:version from cs2_list_parks");
            }
            if (!EntityManager.Exists(park) || !EntityManager.HasComponent<LeisureDistrict>(park)
                || !EntityManager.HasComponent<Area>(park) || !EntityManager.HasComponent<Geometry>(park)
                || EntityManager.HasComponent<Game.Common.Deleted>(park) || EntityManager.HasComponent<Game.Tools.Temp>(park))
            {
                return BridgeResponse.Error(404, "park district no longer exists. Refresh cs2_list_parks");
            }
            if (request.Path == "/parks/detail")
            {
                return ParkDetail(park);
            }
            if (request.Path == "/build/parks/edit")
            {
                if (!EntityManager.HasComponent<PrefabRef>(park))
                {
                    return BridgeResponse.Error(409, "park has no area prefab");
                }
                return ReshapeDistrictArea(request, park, "/parks/detail");
            }
            if (!TryParkDeletionMode(request, out bool deleteBuildings))
            {
                return BridgeResponse.Error(400, "deleteBuildings must be true or false");
            }
            return DeletePark(park, deleteBuildings);
        }

        internal static bool TryParkDeletionMode(BridgeRequest request, out bool deleteBuildings)
        {
            deleteBuildings = false;
            return !request.Query.ContainsKey("deleteBuildings") ||
                request.TryGetBool("deleteBuildings", out deleteBuildings);
        }

        private object DescribePark(Entity park)
        {
            Geometry geometry = EntityManager.GetComponentData<Geometry>(park);
            return new
            {
                park = $"{park.Index}:{park.Version}",
                name = LabelOf(World.GetOrCreateSystemManaged<NameSystem>(), park),
                prefab = PrefabNameOf(park),
                center = new { x = geometry.m_CenterPosition.x, z = geometry.m_CenterPosition.z },
                surfaceArea = geometry.m_SurfaceArea,
            };
        }

        private BridgeResponse ListParks()
        {
            if (!m_ParkAreaQueryCreated)
            {
                m_ParkAreaQuery = EntityManager.CreateEntityQuery(new EntityQueryDesc
                {
                    All = new[]
                    {
                        ComponentType.ReadOnly<LeisureDistrict>(),
                        ComponentType.ReadOnly<Area>(),
                        ComponentType.ReadOnly<Geometry>(),
                    },
                    None = new[] { ComponentType.ReadOnly<Game.Tools.Temp>(), ComponentType.ReadOnly<Game.Common.Deleted>() }
                });
                m_ParkAreaQueryCreated = true;
            }
            var parks = new List<object>();
            using NativeArray<Entity> entities = m_ParkAreaQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity park in entities)
            {
                parks.Add(DescribePark(park));
            }
            return BridgeResponse.Json(new { count = parks.Count, parks });
        }

        private BridgeResponse ParkDetail(Entity park)
        {
            var points = new List<object>();
            if (EntityManager.HasBuffer<Node>(park))
            {
                DynamicBuffer<Node> nodes = EntityManager.GetBuffer<Node>(park, isReadOnly: true);
                for (int i = 0; i < nodes.Length; i++)
                {
                    float3 p = nodes[i].m_Position;
                    points.Add(new { x = p.x, z = p.z });
                }
            }

            // Match the set of buildings the native Delete Park dialog affects.
            var buildings = new List<object>();
            using EntityQuery assigned = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<Game.Buildings.Building>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<CurrentOverlayDistrict>(),
                ComponentType.Exclude<Game.Tools.Temp>(),
                ComponentType.Exclude<Game.Common.Deleted>());
            using (NativeArray<Entity> all = assigned.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity building in all)
                {
                    if (EntityManager.GetComponentData<CurrentOverlayDistrict>(building).m_District == park)
                    {
                        buildings.Add(new { index = building.Index, version = building.Version, prefab = PrefabNameOf(building) });
                    }
                }
            }
            return BridgeResponse.Json(new
            {
                district = DescribePark(park),
                points,
                buildingCount = buildings.Count,
                buildings,
            });
        }

        // Bind only the exact 1.7 Park Management delete action. The native
        // handler processes refunds and schedules deletion at the end of the frame.
        internal static MethodInfo ParkDeleteAction()
        {
            return typeof(LeisureDistrictEconomyUISystem).GetMethod("OnDeletePark",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.ExactBinding,
                null, new[] { typeof(Entity), typeof(bool) }, null);
        }

        private BridgeResponse DeletePark(Entity park, bool deleteBuildings)
        {
            LeisureDistrictEconomyUISystem system = World.GetExistingSystemManaged<LeisureDistrictEconomyUISystem>();
            MethodInfo method = ParkDeleteAction();
            if (system == null || method == null || method.ReturnType != typeof(void)
                || method.GetParameters()[1].Name != "deleteBuildings")
            {
                return BridgeResponse.Error(503, "native Park Management deletion unavailable in this game version");
            }
            try
            {
                method.Invoke(system, new object[] { park, deleteBuildings });
            }
            catch (TargetInvocationException e)
            {
                Mod.Log.Warn($"Park deletion failed: {e.InnerException ?? e}");
                return BridgeResponse.Error(500, "park deletion failed. Check cs2_list_parks before retrying");
            }
            return BridgeResponse.Json(new
            {
                park = $"{park.Index}:{park.Version}",
                deleteBuildings,
                queued = true,
                note = "Deletion is queued for the end of the frame. Check cs2_list_parks before retrying."
            });
        }
    }
}
