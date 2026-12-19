using System;
using Colossal.Mathematics;
using Game.Buildings;
using Unity.Mathematics;

namespace CS2MCP
{
    public static class PlatterPlacementTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string name)
            {
                if (!ok) throw new Exception(name);
                checks++;
            }
            var limits = new int4(1, 2, 8, 6);
            var request = new BridgeRequest { Path = "/platter/sizes", Method = "GET" };
            bool Valid() => new RequestHandlers.PlatterLotInput().Parse(request, limits) == null;
            Check(Valid(), "query all Platter sizes");
            request.Query["zone"] = "JP Residential Low";
            Check(Valid(), "zone-aware size query");
            request.Query["zone"] = " ";
            Check(!Valid(), "reject empty zone");
            request.Query.Clear();
            request.Query["width"] = "2";
            Check(!Valid(), "size query cannot place a lot");

            request.Path = "/build/platter/place";
            request.Query["depth"] = "2";
            request.Query["x"] = "-32.5";
            request.Query["z"] = "24";
            Check(!Valid(), "never place by GET");
            request.Method = "POST";
            var input = new RequestHandlers.PlatterLotInput();
            Check(input.Parse(request, limits) == null && input.DryRun && input.Size.Equals(new int2(2, 2))
                && input.Position.x == -32.5f && input.Position.z == 24 && input.Degrees == 0f, "preview by default");
            request.Query["rotation"] = "-450";
            request.Query["dryRun"] = "false";
            input = new RequestHandlers.PlatterLotInput();
            Check(input.Parse(request, limits) == null && !input.DryRun && input.Degrees == -90f, "explicit commit and yaw");
            request.Query["dryRun"] = "0";
            Check(!Valid(), "do not coerce commit flags");
            request.Query.Remove("dryRun");
            request.Query["force"] = "true";
            Check(!Valid(), "no lock bypass");
            request.Query.Remove("force");
            request.Body = "{}";
            Check(!Valid(), "no second argument source");
            request.Body = null;

            foreach (var size in new[] { "0,2", "1,1", "9,6", "8,7", "abc,3", "3,2.1" })
            {
                request.Query["width"] = size.Split(',')[0];
                request.Query["depth"] = size.Split(',')[1];
                Check(!Valid(), "reject invalid size " + size);
            }
            request.Query["width"] = "8";
            request.Query["depth"] = "2";
            request.Query["x"] = "7150";
            request.Query["rotation"] = "0";
            Check(!Valid(), "center in map but unrotated lot outside");
            request.Query["rotation"] = "90";
            Check(Valid(), "rotated lot fits");
            request.Query["x"] = "0";
            request.Query["depth"] = "6";
            Check(Valid() && new RequestHandlers.PlatterLotInput().Parse(request, new int4(1, 2, 5, 6)) != null,
                "installed size range applies");
            request.Query["x"] = "NaN";
            Check(!Valid(), "reject non-finite coordinates");
            request.Query["x"] = "0";
            request.Query["rotation"] = "Infinity";
            Check(!Valid(), "reject non-finite rotation");

            var lot = BuildingUtils.CalculateCorners(float3.zero, quaternion.identity, new float2(7.99f)).xz;
            var adjacent = BuildingUtils.CalculateCorners(new float3(16f, 0, 0), quaternion.identity, new float2(8)).xz;
            var crossed = BuildingUtils.CalculateCorners(new float3(16f, 0, 0), quaternion.RotateY(math.radians(45)), new float2(8)).xz;
            Check(!MathUtils.Intersect(lot, adjacent), "adjacent lots may share an edge");
            Check(MathUtils.Intersect(lot, crossed), "rotated overlap is detected");
            return checks;
        }
    }
}
