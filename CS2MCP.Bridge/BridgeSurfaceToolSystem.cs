using System;
using Game.Areas;
using Game.Common;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using UnityEngine.Scripting;
using AreaNode = Game.Areas.Node;
using Surface = Game.Areas.Surface;

namespace CS2MCP
{
    internal enum SurfaceAction { Draw, Replace, Layer }

    internal sealed class SurfacePlan
    {
        public SurfaceAction Action;
        public Entity Original, SourcePrefab, Owner, Prefab;
        public SurfaceLayer Layer = SurfaceLayer.Below;
        public PrefabBase Asset;
        public AreaNode[] Nodes;
        public bool DryRun;

        // The native surface tool uses Replace even when only the layer changes.
        public CreationDefinition Definition => new CreationDefinition
        {
            m_Prefab = Prefab,
            m_Original = Original,
            m_Owner = Owner,
            m_Flags = Action == SurfaceAction.Draw ? default : CreationFlags.Replace,
        };

        public string SelectLayer(string requested)
        {
            if (requested == null)
                return Action == SurfaceAction.Layer ? "layer is required" : null;
            if (Owner != Entity.Null)
                return "attached surfaces keep their original layer; omit layer to replace only the material";
            if (requested == "above") Layer = SurfaceLayer.Above;
            else if (requested == "below") Layer = SurfaceLayer.Below;
            else return "layer must be above or below";
            return null;
        }

        public static object Id(Entity entity) => entity == Entity.Null
            ? null : new { index = entity.Index, version = entity.Version };
    }

    /// <summary>
    /// Runs a single area definition through the game's preview and validation stages.
    /// In 1.7 the replacement preview becomes the live entity. Its old id expires.
    /// </summary>
    public sealed partial class BridgeSurfaceToolSystem : ToolBaseSystem
    {
        private enum Stage { Idle, CreateDefinitions, Apply, Rejected, Finish }
        private Stage m_Stage;
        private ToolOutputBarrier m_Barrier;
        private EntityQuery m_Previews;
        private ToolBaseSystem m_Previous;
        private SurfacePlan m_Plan;
        private BridgeRequest m_Request;
        private Entity m_Preview;
        private bool m_Applied;

        public override string toolID => "CS2MCP.Surface";
        public bool IsBusy => m_Stage != Stage.Idle;
        public override PrefabBase GetPrefab() => m_Plan?.Asset;
        public override bool TrySetPrefab(PrefabBase prefab) => false;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Barrier = World.GetOrCreateSystemManaged<ToolOutputBarrier>();
            m_Previews = EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Surface>(), ComponentType.ReadOnly<Temp>() },
                None = new[] { ComponentType.ReadOnly<Deleted>() },
            });
        }

        internal bool TryQueue(SurfacePlan plan, BridgeRequest request)
        {
            if (IsBusy) return false;
            m_Plan = plan;
            m_Request = request;
            m_Previous = m_ToolSystem.activeTool;
            m_Applied = false;
            m_Preview = Entity.Null;
            m_Stage = Stage.CreateDefinitions;
            m_ToolSystem.activeTool = this;
            return true;
        }

        [Preserve]
        protected override JobHandle OnUpdate(JobHandle inputDeps)
        {
            try
            {
                switch (m_Stage)
                {
                    case Stage.CreateDefinitions:
                        applyMode = ApplyMode.Clear;
                        if (m_Plan.Original != Entity.Null && !Matches(m_Plan.Original, m_Plan.SourcePrefab, false))
                        {
                            Finish(BridgeResponse.Error(409, "the target surface changed before preview"));
                            break;
                        }
                        Define();
                        m_Stage = Stage.Apply;
                        break;
                    case Stage.Apply:
                        applyMode = ApplyMode.Clear;
                        if (!GetAllowApply() || !FindPreview())
                        {
                            // Keep this tool active while Clear removes the failed preview.
                            m_Stage = Stage.Rejected;
                            break;
                        }
                        if (!m_Plan.DryRun)
                        {
                            applyMode = ApplyMode.Apply;
                            m_Applied = true;
                        }
                        m_Stage = Stage.Finish;
                        break;
                    case Stage.Rejected:
                        applyMode = ApplyMode.None;
                        Finish(BridgeResponse.Error(409, "no valid matching surface preview; check ownership, shape and city limits"));
                        break;
                    case Stage.Finish:
                        applyMode = ApplyMode.None;
                        Finish(Result());
                        break;
                    default:
                        applyMode = ApplyMode.None;
                        if (m_ToolSystem.activeTool == this) m_ToolSystem.activeTool = m_DefaultToolSystem;
                        break;
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"Surface operation failed at {m_Stage}: {e}");
                applyMode = ApplyMode.Clear;
                Finish(BridgeResponse.Error(500, m_Applied
                    ? "surface result uncertain after apply; check cs2_list_surfaces before retrying"
                    : $"surface preview failed: {e.Message}"));
            }
            return inputDeps;
        }

        private void Define()
        {
            var commands = m_Barrier.CreateCommandBuffer();
            Entity definition = commands.CreateEntity();
            bool draw = m_Plan.Action == SurfaceAction.Draw;
            commands.AddComponent(definition, m_Plan.Definition);
            commands.AddComponent(definition, default(Updated));
            commands.AddComponent(definition, new SurfaceLayerData(m_Plan.Layer));
            var polygon = commands.AddBuffer<AreaNode>(definition);
            foreach (AreaNode node in m_Plan.Nodes) polygon.Add(node);
            // GenerateAreasSystem consumes the repeated closing vertex for new areas.
            // Replacements already have AreaFlags.Complete and use the original buffer.
            if (draw) polygon.Add(m_Plan.Nodes[0]);
            else if (EntityManager.HasBuffer<LocalNodeCache>(m_Plan.Original))
                commands.AddBuffer<LocalNodeCache>(definition).CopyFrom(
                    EntityManager.GetBuffer<LocalNodeCache>(m_Plan.Original, true).AsNativeArray());
        }

        private bool Live(Entity entity) => EntityManager.Exists(entity) && !EntityManager.HasComponent<Deleted>(entity);

        private bool Matches(Entity area, Entity prefab, bool checkLayer)
        {
            if (!Live(area) || !EntityManager.HasComponent<Surface>(area)
                || EntityManager.GetComponentData<PrefabRef>(area).m_Prefab != prefab
                || (EntityManager.GetComponentData<Area>(area).m_Flags & AreaFlags.Complete) == 0) return false;
            Entity owner = EntityManager.HasComponent<Owner>(area)
                ? EntityManager.GetComponentData<Owner>(area).m_Owner : Entity.Null;
            if (owner != m_Plan.Owner || (owner != Entity.Null && !Live(owner))) return false;
            if (checkLayer && (!EntityManager.HasComponent<SurfaceLayerData>(area)
                || EntityManager.GetComponentData<SurfaceLayerData>(area).m_Layer != m_Plan.Layer)) return false;
            var nodes = EntityManager.GetBuffer<AreaNode>(area, true);
            if (nodes.Length != m_Plan.Nodes.Length) return false;
            for (int i = 0; i < nodes.Length; i++)
                if (!nodes[i].m_Position.xz.Equals(m_Plan.Nodes[i].m_Position.xz)) return false;
            return true;
        }

        private bool FindPreview()
        {
            // Never apply a stale or ambiguous preview from an interrupted tool.
            using (var entities = m_Previews.ToEntityArray(Allocator.Temp))
            {
                Entity candidate = Entity.Null;
                foreach (Entity area in entities)
                {
                    if ((EntityManager.GetComponentData<Area>(area).m_Flags & AreaFlags.Slave) != 0) continue;
                    if (candidate != Entity.Null) return false;
                    candidate = area;
                }
                if (candidate == Entity.Null) return false;
                // GenerateAreasSystem can add slave surfaces owned by this preview.
                // No other tool's children may be included in the same Apply.
                foreach (Entity area in entities)
                {
                    if (area != candidate && (!EntityManager.HasComponent<Owner>(area)
                        || EntityManager.GetComponentData<Owner>(area).m_Owner != candidate)) return false;
                }
                var temp = EntityManager.GetComponentData<Temp>(candidate);
                TempFlags flag = m_Plan.Action == SurfaceAction.Draw ? TempFlags.Create : TempFlags.Replace;
                if (temp.m_Original != m_Plan.Original || (temp.m_Flags & flag) == 0
                    || (temp.m_Flags & TempFlags.Cancel) != 0
                    || !Matches(candidate, m_Plan.Prefab, true)) return false;
                m_Preview = candidate;
                return true;
            }
        }

        private BridgeResponse Result()
        {
            if (m_Applied)
            {
                if ((m_Plan.Original != Entity.Null && Live(m_Plan.Original))
                    || !Matches(m_Preview, m_Plan.Prefab, true) || EntityManager.HasComponent<Temp>(m_Preview))
                    return BridgeResponse.Error(500, "apply issued but result not verified; check cs2_list_surfaces before retrying");
            }
            return BridgeResponse.Json(new
            {
                action = m_Plan.Action.ToString().ToLowerInvariant(),
                dryRun = m_Plan.DryRun,
                changed = m_Applied,
                original = SurfacePlan.Id(m_Plan.Original),
                surface = SurfacePlan.Id(m_Applied ? m_Preview : m_Plan.Original),
                owner = SurfacePlan.Id(m_Plan.Owner),
                prefab = m_Plan.Asset.name,
                layer = m_Plan.Layer.ToString().ToLowerInvariant(),
                corners = m_Plan.Nodes.Length,
                note = m_Plan.DryRun ? "game preview validated and cleared" : "applied and verified",
            });
        }

        private void Finish(BridgeResponse response)
        {
            m_Request?.Complete(response);
            m_Stage = Stage.Idle;
            m_Request = null;
            m_Plan = null;
            if (m_ToolSystem.activeTool == this)
                m_ToolSystem.activeTool = m_Previous != null && m_Previous != this ? m_Previous : m_DefaultToolSystem;
            m_Previous = null;
        }

        [Preserve]
        protected override void OnStopRunning()
        {
            if (IsBusy && m_ToolSystem.activeTool != this)
                Finish(BridgeResponse.Error(409, "surface operation interrupted; check cs2_list_surfaces before retrying"));
            base.OnStopRunning();
        }
    }
}
