using System;
using Game.Prefabs;

namespace CS2MCP
{
    public static class ParkValidationTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool condition, string message)
            {
                if (!condition) throw new Exception(message);
                checks++;
            }

            var request = new BridgeRequest();
            Check(RequestHandlers.TryParkDeletionMode(request, out bool remove) && !remove, "keep buildings by default");
            request.Query["deleteBuildings"] = "false";
            Check(RequestHandlers.TryParkDeletionMode(request, out remove) && !remove, "explicit keep");
            request.Query["deleteBuildings"] = "true";
            Check(RequestHandlers.TryParkDeletionMode(request, out remove) && remove, "explicit demolition");
            foreach (string invalid in new[] { "", "1", "all", "false,true" })
            {
                request.Query["deleteBuildings"] = invalid;
                Check(!RequestHandlers.TryParkDeletionMode(request, out remove) && !remove, "invalid demolition flag " + invalid);
            }

            // Check the installed game's private UI contract without invoking any
            // native action or creating a simulation world.
            var delete = RequestHandlers.ParkDeleteAction();
            Check(delete?.ReturnType == typeof(void), "delete signature");
            Check(delete.GetParameters()[1].Name == "deleteBuildings", "native option is opt-in demolition");
            Check(!typeof(DistrictPrefab).IsAssignableFrom(typeof(LeisureDistrictPrefab)), "distinct district prefab types");

            Check(RequestHandlers.ValidateDistrictCorners(request, out _, out _)?.Status == 400, "missing polygon");
            request.Query["points"] = "-8.5,0;24,0;24,16;-8.5,16";
            Check(RequestHandlers.ValidateDistrictCorners(request, out var points, out var signedArea) == null
                && points.Length == 4 && points[0].x == -8.5f && signedArea == 1040, "valid park outline");
            foreach (string invalid in new[]
            {
                "1,1;2,2", "0,0;20,0;NaN,30", "0,0;20,0;3,Infinity", "0,0;20,0;0,10000",
                "0,0;1,1;2,2", "0,0;20,0;20,20;0,0", "0,0;20,20;20,0;0,20",
            })
            {
                request.Query["points"] = invalid;
                Check(RequestHandlers.ValidateDistrictCorners(request, out _, out _)?.Status == 400, "invalid park outline " + invalid);
            }
            return checks;
        }
    }
}
