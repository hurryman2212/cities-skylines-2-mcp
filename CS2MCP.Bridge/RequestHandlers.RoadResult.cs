using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        // A collinear extension may consume its old junction. Keep the physical
        // edge for readback and use only its requested portion when matching.
        internal sealed class RoadPart
        {
            public Entity Id, From, To;
            public Edge Edge;
            public Curve Curve;
            public bool First, Last;

            internal static RoadPart Match(Bezier4x3 course, Entity id, Edge edge, Curve curve)
            {
                Bezier4x3 line = curve.m_Bezier;
                MathUtils.Distance(course.xz, line.a.xz, out float from);
                MathUtils.Distance(course.xz, line.d.xz, out float to);
                bool reverse = from > to;
                if (reverse) line = MathUtils.Invert(line);

                bool first = MathUtils.Distance(line.xz, course.a.xz, out float lo) < 1f;
                bool last = MathUtils.Distance(line.xz, course.d.xz, out float hi) < 1f;
                if (!first) lo = 0f;
                if (!last) hi = 1f;
                // Discard adjacent continuations which touch only one endpoint.
                if (lo >= hi || math.distance(MathUtils.Position(line, lo).xz, MathUtils.Position(line, hi).xz) < 0.1f)
                    return null;

                float previous = -1f;
                for (int i = 0; i <= 4; i++)
                {
                    float3 p = MathUtils.Position(line, math.lerp(lo, hi, i * 0.25f));
                    if (MathUtils.Distance(course.xz, p.xz, out float t) > 2f || t < previous
                        || math.abs(MathUtils.Position(course, t).y - p.y) > 3f)
                        return null;
                    previous = t;
                }
                return new RoadPart
                {
                    Id = id, Edge = edge, Curve = curve, First = first, Last = last,
                    From = first && math.distance(line.a.xz, course.a.xz) >= 1f ? Entity.Null
                        : reverse ? edge.m_End : edge.m_Start,
                    To = last && math.distance(line.d.xz, course.d.xz) >= 1f ? Entity.Null
                        : reverse ? edge.m_Start : edge.m_End,
                };
            }

            // Traverse by actual versioned node identity. A branch, overpass or
            // two coincident but disconnected ends cannot complete the path.
            internal static List<RoadPart> FindPath(List<RoadPart> candidates)
            {
                var queue = new Queue<RoadPart>();
                var parent = new Dictionary<RoadPart, RoadPart>();
                foreach (RoadPart part in candidates)
                {
                    if (!part.First) continue;
                    parent[part] = null;
                    queue.Enqueue(part);
                }
                while (queue.Count != 0)
                {
                    RoadPart part = queue.Dequeue();
                    if (part.Last)
                    {
                        var result = new List<RoadPart>();
                        for (; part != null; part = parent[part]) result.Add(part);
                        result.Reverse();
                        return result;
                    }
                    foreach (RoadPart next in candidates)
                    {
                        if (next.From == Entity.Null || next.From != part.To || parent.ContainsKey(next)) continue;
                        parent[next] = part;
                        queue.Enqueue(next);
                    }
                }
                return null;
            }
        }

        private BridgeResponse ReadRoadResult(Entity prefab, string name, Bezier4x3 course,
            BridgeRoadToolSystem.BuildEnd start, BridgeRoadToolSystem.BuildEnd end)
        {
            float2 min = math.min(math.min(course.a.xz, course.b.xz), math.min(course.c.xz, course.d.xz)) - 2f;
            float2 max = math.max(math.max(course.a.xz, course.b.xz), math.max(course.c.xz, course.d.xz)) + 2f;
            var candidates = new List<RoadPart>();
            // PlacedRoadQuery excludes temporary, deleted and building-owned
            // networks. Compare prefab IDs in bulk before touching geometry.
            using (var edges = PlacedRoadQuery.ToEntityArray(Allocator.Temp))
            using (var prefabs = PlacedRoadQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                for (int i = 0; i < edges.Length; i++)
                {
                    if (prefabs[i].m_Prefab != prefab) continue;
                    Entity id = edges[i];
                    Curve curve = EntityManager.GetComponentData<Curve>(id);
                    Bezier4x3 b = curve.m_Bezier;
                    if (math.any(math.max(math.max(b.a.xz, b.b.xz), math.max(b.c.xz, b.d.xz)) < min)
                        || math.any(math.min(math.min(b.a.xz, b.b.xz), math.min(b.c.xz, b.d.xz)) > max)) continue;
                    var part = RoadPart.Match(course, id, EntityManager.GetComponentData<Edge>(id), curve);
                    if (part != null) candidates.Add(part);
                }
            }

            // A junction removed during a merge is allowed to become an interior
            // point. If it survived, only an actual connection to that node counts.
            if (SurvivingJunction(start))
                candidates.RemoveAll(part => part.First && part.From != start.Entity);
            if (SurvivingJunction(end))
                candidates.RemoveAll(part => part.Last && part.To != end.Entity);
            var path = RoadPart.FindPath(candidates);
            if (path == null)
                return BridgeResponse.Error(500, "Road apply requested but no continuous path was verified. " +
                    "Outcome unknown. Inspect cs2_road_graph with allNets=true before retrying.");

            var segments = new List<object>();
            foreach (var part in path)
            {
                segments.Add(new
                {
                    road = RoadEntityId(part.Id),
                    startNode = part.Edge.m_Start.Index,
                    endNode = part.Edge.m_End.Index,
                    start = RoadPosition(part.Curve.m_Bezier.a),
                    end = RoadPosition(part.Curve.m_Bezier.d),
                    length = part.Curve.m_Length,
                });
            }
            RoadPart first = path[0], last = path[path.Count - 1];
            return BridgeResponse.Json(new
            {
                built = true, prefab = name, segments,
                start = RoadEndResult(start, first.From, first.Id),
                end = RoadEndResult(end, last.To, last.Id),
                note = "Verified the connected path. Segments show complete live edges, which may extend beyond the requested endpoints."
            });
        }

        private bool SurvivingJunction(BridgeRoadToolSystem.BuildEnd endpoint)
        {
            Entity id = endpoint.Entity;
            return id != Entity.Null && endpoint.Split == 0f && EntityManager.Exists(id)
                && EntityManager.HasComponent<Node>(id) && !EntityManager.HasComponent<Game.Tools.Temp>(id)
                && !EntityManager.HasComponent<Game.Common.Deleted>(id);
        }

        private static object RoadPosition(float3 p) => new { x = p.x, y = p.y, z = p.z };
        private static object RoadEntityId(Entity id) => id == Entity.Null ? null : new { index = id.Index, version = id.Version };

        private object RoadEndResult(BridgeRoadToolSystem.BuildEnd end, Entity node, Entity edge)
        {
            bool interior = node == Entity.Null;
            return new
            {
                snappedTo = interior ? "segment (merged)" : end.Entity == Entity.Null ? "free point"
                    : end.Split > 0f ? "segment (split)" : "junction",
                position = RoadPosition(end.Position),
                junction = RoadEntityId(node),
                insideSegment = interior ? RoadEntityId(edge) : null,
                segmentsAtJunction = !interior && EntityManager.HasBuffer<ConnectedEdge>(node)
                    ? EntityManager.GetBuffer<ConnectedEdge>(node, true).Length : 0,
            };
        }
    }
}
