using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Simulation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private const string PmInterchange = "Core.Layers.Roads.Interchange.";

        // Accept only versioned road hits. Placemaker supplies all topology,
        // lane data, twins, approach chains and optional generated exits.
        internal static string PmIntersectionInput(BridgeRequest request, string type,
            out List<(Entity road, float t)> inputs)
        {
            inputs = new List<(Entity road, float t)>();
            bool hasPicks = request.Query.TryGetValue("picks", out string json);
            if (type != "intersection" && type != "intersectionProbe")
                return hasPicks ? "picks require intersection or intersectionProbe" : null;
            if (!hasPicks || string.IsNullOrWhiteSpace(json) || request.Query.ContainsKey("points") || request.Query.ContainsKey("markers")
                || request.Query.ContainsKey("touches"))
                return "intersection projects require road picks without polygon points or markers";
            bool dryRun = true, allow = false;
            if ((request.Query.ContainsKey("dryRun") && !request.TryGetBool("dryRun", out dryRun))
                || (request.Query.ContainsKey("allowChanges") && !request.TryGetBool("allowChanges", out allow)))
                return "dryRun and allowChanges must be booleans";
            if (!dryRun && !allow) return "review the resolved roads in a preview before setting allowChanges=true";

            JArray picks;
            try
            {
                picks = JArray.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            }
            catch (JsonException) { return "picks must be an array of {road:'index:version',t:0.5}"; }
            if (picks.Count < 1 || picks.Count > 6) return "provide 1-6 distinct road picks";
            if (type == "intersectionProbe" && picks.Count != 2) return "intersectionProbe requires exactly two road picks";
            var seen = new HashSet<Entity>();
            foreach (var token in picks)
            {
                if (!(token is JObject hit) || hit.Properties().Any(p => p.Name != "road" && p.Name != "t")
                    || hit["road"]?.Type != JTokenType.String || !TryParseEntityRef((string)hit["road"], out Entity road)
                    || road.Index <= 0 || road.Version <= 0 || !seen.Add(road))
                    return "each pick requires a distinct positive road index:version from cs2_road_graph";
                if (hit["t"] != null && hit["t"].Type != JTokenType.Float && hit["t"].Type != JTokenType.Integer)
                    return "pick t must be a number from 0 to 1";
                double t = (double?)hit["t"] ?? 0.5;
                if (!(t >= 0 && t <= 1)) return "pick t must be a number from 0 to 1";
                inputs.Add((road, (float)t));
            }
            return null;
        }

        private static Entity PmWayEntity(Assembly mod, object way, string field) =>
            (Entity)PmProjectApi.Call(PmProjectApi.TypeOf(mod, "Game.Selection.EntityIds"), "Unpack", PmProjectApi.Read(way, field));

        private bool PmLiveRoad(object picker, Entity road) =>
            road.Index > 0 && road.Version > 0 && EntityManager.Exists(road)
            && !EntityManager.HasComponent<Owner>(road) && (bool)PmProjectApi.Call(picker, "IsRoad", road);

        private string PlacemakerIntersection(BridgeRequest request, Assembly mod, object recipe, object shape)
        {
            object root = PmProjectApi.Read(recipe, "Root");
            string type = PmProjectApi.Text(root, "Layer");
            string problem = PmIntersectionInput(request, type, out var inputs);
            if (problem != null || inputs.Count == 0) return problem;
            bool probe = type == "intersectionProbe";
            object picker = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Game.Selection.RoadPicker"), EntityManager, World);
            var picks = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(PmProjectApi.TypeOf(mod, "Core.RoadPick")));
            int arms = 0;
            foreach (var (road, t) in inputs)
            {
                if (!PmLiveRoad(picker, road))
                    return $"road {road.Index}:{road.Version} is stale, owned, temporary or not a road";
                float3 at = MathUtils.Position(EntityManager.GetComponentData<Curve>(road).m_Bezier, t);
                object[] args = { road, at, t, null, true };
                object pick = PmProjectApi.Call(picker, "Resolve", args);
                if (pick == null) return "Placemaker rejected a road pick: " + args[3];
                var ways = PmProjectApi.Items(pick, "Ways").ToArray();
                string kind = PmProjectApi.Text(pick, "KindId");
                if (kind == "junction" && inputs.Count != 1)
                    return "choose the whole junction alone or select roads farther away from it";
                if (probe && ways.Length != 1)
                    return "intersectionProbe needs two individual carriageways, without a paired road or junction";
                if (!ways.Any(w => PmWayEntity(mod, w, "Edge") == road))
                    return "the picker snapped to a different road. Select the intended segment directly";
                foreach (object way in ways)
                {
                    if (!PmLiveRoad(picker, PmWayEntity(mod, way, "Edge"))
                        || PmProjectApi.Items(way, "Chain").Any(c => !PmLiveRoad(picker, PmWayEntity(mod, c, "Edge"))))
                        return "the resolved approach includes a stale or owned road";
                }
                foreach (object prior in picks)
                    if ((bool)PmProjectApi.Call(PmProjectApi.TypeOf(mod, PmInterchange + "IcPairing"), "SameRoad", prior, pick))
                        return "two picks resolved to the same approach";
                arms += (int)PmProjectApi.Read(pick, "LegCount");
                if (arms > 6) return "Placemaker allows up to six intersection arms";
                picks.Add(pick);
            }

            var terrain = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
            // The draft can propose an exit beyond the map. Reject the resulting
            // outline below without sampling an invalid terrain coordinate.
            float Height(float2 p) => math.all(math.isfinite(p)) && math.cmax(math.abs(p)) <= kWorldHalfSize
                ? TerrainUtils.SampleHeight(ref terrain, new float3(p.x, 0, p.y)) : 0f;
            if (!probe)
            {
                object options = PmProjectApi.Call(PmProjectApi.TypeOf(mod, PmInterchange + "IntersectionLayer"),
                    "OptionsOf", PmProjectApi.Read(root, "Settings"));
                var city = World.GetExistingSystemManaged<Game.City.CityConfigurationSystem>();
                if (city == null) return "city traffic settings are unavailable";
                object draft = PmProjectApi.Call(PmProjectApi.TypeOf(mod, PmInterchange + "IcDraft"), "Create",
                    picks, options, city.leftHandTraffic, (Func<float2, float>)Height);
                picks = (IList)PmProjectApi.Read(draft, "Roads");
                arms = picks.Cast<object>().Sum(p => (int)PmProjectApi.Read(p, "LegCount"));
                if (arms < 3 || arms > 6) return "select roads providing three to six arms or specify an intersection design";
            }

            float reach = (float)PmProjectApi.Read(PmProjectApi.Generator(mod, type), "PickReach");
            bool fourWay = picks.Count == 1 && arms == 4 && PmProjectApi.Text(picks[0], "KindId") == "junction";
            var positions = picks.Cast<object>().SelectMany(p => PmProjectApi.Items(p, "Ways"))
                .Select(way => ((float3)PmProjectApi.Read(way, "Position")).xz).ToArray();
            if (probe && math.distancesq(positions[0], positions[1]) < 0.01f)
                return "the two probe roads resolve to the same location";
            var outline = PmIntersectionOutline(positions, reach, fourWay);
            if (outline == null) return "the intersection survey area extends outside the playable map";
            PmProjectApi.Set(shape, "Ring", outline.Select(p => new float3(p.x, Height(p), p.y)).ToArray());
            PmProjectApi.Set(shape, "Picks", picks);
            return null;
        }

        // Same survey footprint as Placemaker's ShapeFor. Clipping at the map
        // boundary would hide obstacles from the native intersection planner.
        internal static float2[] PmIntersectionOutline(float2[] points, float reach, bool fourWay)
        {
            if (points.Length == 0 || !math.isfinite(reach) || reach <= 0f) return null;
            if (fourWay) reach = math.max(670f, reach);
            float2 min = points[0], max = points[0];
            foreach (float2 p in points)
            {
                if (!math.all(math.isfinite(p))) return null;
                min = math.min(min, p);
                max = math.max(max, p);
            }
            min -= reach;
            max += reach;
            if (math.any(min < -kWorldHalfSize) || math.any(max > kWorldHalfSize)) return null;
            float bevel = reach * 0.4142f;
            return new[]
            {
                new float2(min.x + bevel, min.y), new float2(max.x - bevel, min.y),
                new float2(max.x, min.y + bevel), new float2(max.x, max.y - bevel),
                new float2(max.x - bevel, max.y), new float2(min.x + bevel, max.y),
                new float2(min.x, max.y - bevel), new float2(min.x, min.y + bevel),
            };
        }

        private static object PmIntersectionSummary(Assembly mod, object shape)
        {
            if (!(PmProjectApi.Read(shape, "Picks") is IList picks)) return null;
            string Id(object way, string field)
            {
                if ((long)PmProjectApi.Read(way, field) < 0) return null;
                Entity id = PmWayEntity(mod, way, field);
                return $"{id.Index}:{id.Version}";
            }
            return picks.Cast<object>().Select(p => new
            {
                kind = PmProjectApi.Text(p, "KindId"), branches = PmProjectApi.Read(p, "LegCount"),
                generated = PmProjectApi.Read(p, "Ground"),
                ways = PmProjectApi.Items(p, "Ways").Select(w =>
                {
                    float3 pos = (float3)PmProjectApi.Read(w, "Position");
                    return new { road = Id(w, "Edge"), node = Id(w, "Node"), t = PmProjectApi.Read(w, "T"),
                        prefab = PmProjectApi.Read(w, "Prefab"), x = pos.x, y = pos.y, z = pos.z };
                }).ToArray(),
            }).ToArray();
        }
    }
}
