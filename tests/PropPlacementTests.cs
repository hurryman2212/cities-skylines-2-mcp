using System;

namespace CS2MCP
{
    public static class PropPlacementTests
    {
        public static int Run()
        {
            var request = new BridgeRequest();
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }
            Check(!RequestHandlers.ReadPropPose(request, out _, out _), "position required");
            request.Query["x"] = "-12.25";
            request.Query["z"] = "64.5";
            Check(RequestHandlers.ReadPropPose(request, out var position, out float angle) &&
                position.x == -12.25f && position.z == 64.5f && angle == 0, "terrain position and default rotation");
            request.Query["rotation"] = "-450";
            Check(RequestHandlers.ReadPropPose(request, out _, out angle) && angle == -90f, "signed rotation");
            foreach (string bad in new[] { "NaN", "Infinity", "north", "" })
            {
                request.Query["rotation"] = bad;
                Check(!RequestHandlers.ReadPropPose(request, out _, out _), "invalid rotation rejected");
            }
            request.Query["rotation"] = "0";
            request.Query["x"] = "7169";
            Check(!RequestHandlers.ReadPropPose(request, out _, out _), "out of world");
            Check(RequestHandlers.IsPropCategory("PropsParkActivity"), "garden benches");
            Check(RequestHandlers.IsPropCategory("PropsPlantpots"), "flower pots");
            Check(!RequestHandlers.IsPropCategory(null) && !RequestHandlers.IsPropCategory("Residential"),
                "exclude unlisted and non-decoration assets");
            return count;
        }
    }
}
