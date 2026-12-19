using Game.Prefabs;
using Game.Simulation;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private EntityQuery m_PropPrefabs;
        private bool m_PropPrefabsCreated;

        private EntityQuery PropPrefabs
        {
            get
            {
                if (!m_PropPrefabsCreated)
                {
                    m_PropPrefabs = EntityManager.CreateEntityQuery(
                        ComponentType.ReadOnly<PrefabData>(),
                        ComponentType.ReadOnly<StaticObjectData>(),
                        ComponentType.ReadOnly<PlaceableObjectData>(),
                        ComponentType.ReadOnly<UIObjectData>());
                    m_PropPrefabsCreated = true;
                }
                return m_PropPrefabs;
            }
        }

        // The landscaping menu is authoritative. Benches don't have OnGround,
        // and PlantObject pots aren't tagged as props by the asset editor.
        private bool IsDecoration(Entity entity, PrefabBase prefab)
        {
            Entity group = EntityManager.GetComponentData<UIObjectData>(entity).m_Group;
            if (!(prefab is StaticObjectPrefab) || group == Entity.Null) return false;
            var category = World.GetExistingSystemManaged<PrefabSystem>().GetPrefab<PrefabBase>(group);
            return category != null && IsPropCategory(category.name);
        }

        internal static bool IsPropCategory(string name) =>
            name != null && name.StartsWith("Props", System.StringComparison.Ordinal);

        internal static bool ReadPropPose(BridgeRequest request, out float3 position, out float rotation)
        {
            position = default;
            rotation = 0;
            if (!request.TryGetFloat("x", out float x) || !request.TryGetFloat("z", out float z)
                || !math.isfinite(x) || !math.isfinite(z) || math.abs(x) > kWorldHalfSize || math.abs(z) > kWorldHalfSize)
                return false;
            if (request.Query.ContainsKey("rotation") &&
                (!request.TryGetFloat("rotation", out rotation) || !math.isfinite(rotation))) return false;
            position = new float3(x, 0, z);
            rotation %= 360f;
            return true;
        }

        private BridgeResponse PlaceProp(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error)) return error;
            if (!ReadPropPose(request, out float3 position, out float degrees))
                return BridgeResponse.Error(400, "expected finite map coordinates x,z and optional rotation in degrees");
            if (!request.Query.TryGetValue("prefab", out var name)
                || !TryFindPrefabByName(PropPrefabs, name, out var entity, out var prefab)
                || !IsDecoration(entity, prefab))
                return BridgeResponse.Error(404, "unknown ground prop; search with cs2_find_prefabs category=prop");
            if (IsLocked(entity)) return BridgeResponse.Error(409, "prop is locked");
            var heights = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
            position.y = TerrainUtils.SampleHeight(ref heights, position);
            var tool = World.GetOrCreateSystemManaged<BridgeToolSystem>();
            var proxy = new BridgeRequest { Method = request.Method, Path = request.Path };
            if (!tool.TryQueuePlacement(entity, prefab, position, quaternion.RotateY(math.radians(degrees)), proxy))
                return BridgeResponse.Error(409, "another build operation is in progress, retry shortly");
            World.GetOrCreateSystemManaged<BridgeGridBuilderSystem>().Defer(proxy, request, response =>
                response.Status != 200 ? response : BridgeResponse.Json(new
                {
                    placed = true,
                    prefab = prefab.name,
                    position = new { x = position.x, y = position.y, z = position.z },
                    rotation = degrees,
                    note = "Check the placed decoration with cs2_screenshot.",
                }));
            return null;
        }
    }
}
