using System;
using System.Linq;
using Unity.Mathematics;

namespace CS2MCP
{
    public static class PlacemakerIntersectionTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string reason)
            {
                if (!ok) throw new Exception(reason);
                count++;
            }

            var request = new BridgeRequest();
            const string hit = "{\"road\":\"42:7\"}";
            const string pair = "[{\"road\":\"42:7\",\"t\":0},{\"road\":\"56:3\",\"t\":1}]";
            bool Accept(string type = "intersection") =>
                RequestHandlers.PmIntersectionInput(request, type, out _) == null;
            Check(Accept("park"), "normal polygon projects do not need picks");
            Check(!Accept(), "intersection requires explicit roads");
            request.Query["picks"] = "[" + hit + "]";
            Check(!Accept("park"), "do not ignore road IDs on another project type");
            Check(RequestHandlers.PmIntersectionInput(request, "intersection", out var inputs) == null
                && inputs.Count == 1 && inputs[0].road.Index == 42 && inputs[0].road.Version == 7 && inputs[0].t == 0.5f,
                "single junction hit defaults to midpoint");
            Check(!Accept("intersectionProbe"), "probe needs a pair");
            request.Query["picks"] = pair;
            Check(RequestHandlers.PmIntersectionInput(request, "intersectionProbe", out inputs) == null
                && inputs[0].t == 0f && inputs[1].t == 1f, "both exact endpoints supported");
            request.Query["dryRun"] = "false";
            Check(!Accept() && !Accept("intersectionProbe"), "no road changes without consent");
            request.Query["allowChanges"] = "yes";
            Check(!Accept(), "ambiguous consent");
            request.Query["allowChanges"] = "true";
            Check(Accept() && Accept("intersectionProbe"), "explicit opt-in");
            request.Query["dryRun"] = "garbage";
            Check(!Accept(), "invalid preview flag");
            request.Query.Clear();
            request.Query["picks"] = pair;
            foreach (string key in new[] { "points", "markers", "touches" })
            {
                request.Query[key] = "[]";
                Check(!Accept(), "cannot mix roads with " + key);
                request.Query.Remove(key);
            }
            foreach (var bad in new[]
            {
                "garbage", "[]", "[null]", "[{}]", "[{\"road\":4}]", "[{\"road\":\"42:0\"}]",
                "[{\"road\":\"-10:1\"}]", "[{\"road\":\"7:1\",\"road\":\"8:1\"}]",
                "[{\"road\":\"42:7\",\"t\":-0.1}]", "[{\"road\":\"42:7\",\"t\":1.1}]",
                "[{\"road\":\"42:7\",\"t\":NaN}]", "[{\"road\":\"42:7\",\"t\":\"0.5\"}]",
                "[{\"road\":\"42:7\",\"ways\":[]}]", "[" + hit + "," + hit + "]",
                "[" + string.Join(",", Enumerable.Range(1, 7).Select(n => "{\"road\":\"" + n + ":1\"}")) + "]"
            })
            {
                request.Query["picks"] = bad;
                Check(!Accept(), "invalid picks " + bad);
            }

            var points = new[] { new float2(-100, 120), new float2(20, 180) };
            var ring = RequestHandlers.PmIntersectionOutline(points, 300, false);
            Check(ring.Length == 8 && ring[0].y == -180 && ring[2].x == 320
                && ring[4].y == 480 && ring[6].x == -400, "probe footprint surrounds both roads");
            Check(math.abs(ring[0].x + 400 - 300 * 0.4142f) < 0.001f, "native beveled corners");
            var junction = RequestHandlers.PmIntersectionOutline(new[] { float2.zero }, 450, true);
            Check(junction[2].x == 670 && junction[6].x == -670, "extra reach for a four-way junction");
            Check(RequestHandlers.PmIntersectionOutline(new[] { new float2(7050, 0) }, 300, false) == null,
                "refuse incomplete survey at map edge");
            Check(RequestHandlers.PmIntersectionOutline(new[] { new float2(float.NaN, 0) }, 300, false) == null,
                "reject invalid generated positions");
            return count;
        }
    }
}
