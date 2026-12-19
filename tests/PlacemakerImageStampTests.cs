using System;

namespace CS2MCP
{
    public static class PlacemakerImageStampTests
    {
        public static int Run()
        {
            int passed = 0;
            void Check(bool value)
            {
                if (!value) throw new Exception($"Decal image check {passed}");
                ++passed;
            }
            Check(!RequestHandlers.StampHasAlpha(Array.Empty<byte>()));
            Check(!RequestHandlers.StampHasAlpha(new byte[] { 255, 255, 255, 0 }));
            Check(RequestHandlers.StampHasAlpha(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }));
            var request = new BridgeRequest { Path = "/build/placemaker/studio", Method = "POST" };
            request.Query["x"] = "0";
            request.Query["z"] = "1";
            request.Query["action"] = "decal";
            request.Query["decal"] = "maker:picture/picture";
            request.Query["makerSettings"] = "{\"image\":\"test.png\"}";
            var command = new RequestHandlers.StudioCommand();
            Check(command.Parse(request) == null && command.DryRun && command.MakerSettings == request.Query["makerSettings"]);
            request.Query["decal"] = "d-test";
            Check(new RequestHandlers.StudioCommand().Parse(request) != null);
            request.Query.Remove("makerSettings");
            Check(new RequestHandlers.StudioCommand().Parse(request) == null);
            return passed;
        }
    }
}
