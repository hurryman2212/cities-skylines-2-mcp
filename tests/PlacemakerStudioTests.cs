using System;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerStudioTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception(label);
                count++;
            }

            StudioCommand Parse(bool valid, string action, params (string, string)[] parameters)
            {
                var request = new BridgeRequest { Method = "POST", Path = "/build/placemaker/studio" };
                request.Query["action"] = action;
                foreach (var (key, value) in parameters) request.Query[key] = value;
                var command = new StudioCommand();
                Check((command.Parse(request) == null) == valid, "unexpected Studio validation for " + action);
                return command;
            }

            var paint = ("paint", "material1");
            var dab = ("points", "0.5,-14");
            var commit = ("dryRun", "false");
            var ring = Parse(true, "polygon", paint, ("points", "0,0;0,8;8,8;8,0;0,0"));
            Check(ring.DryRun && ring.Points.Length == 4 && ring.Points[1].x == 8, "preview with normalized CCW ring");
            Parse(false, "polygon", paint, ("points", "0,0;8,8;8,0;0,8"));
            Parse(false, "polygon", paint, ("points", "0,0;0,10;600,10"));
            Parse(false, "polygon", paint, dab);
            Parse(false, "polygon", ("points", "0,0;0,10;10,10"));
            var stroke = Parse(true, "stroke", paint, dab, commit);
            Check(!stroke.DryRun && stroke.Size == 8 && stroke.Shape == "round" && stroke.Strength == 1, "brush defaults");
            Parse(true, "erase", paint, ("points", "1,1;2,2"), ("shape", "streaks"), ("strength", "0.25"));
            Parse(false, "erase", dab);
            Parse(false, "erase", paint, dab, ("eraseAll", "true"));
            Parse(false, "clear");
            Parse(false, "stroke", paint, ("points", "NaN,0"));
            Parse(false, "stroke", paint, dab, ("shape", "99"));
            Parse(false, "stroke", paint, dab, ("angle", "Infinity"));
            Parse(false, "stroke", paint, dab, ("size", "0"));
            Parse(false, "stroke", paint, dab, ("dryRun", "no"));
            Parse(false, "stroke", paint, dab, ("softness", "1.1"));
            Parse(false, "stroke", paint, dab, ("strength", "0"));
            var roads = Parse(true, "road", paint, ("roads", "17:2,18:3"), ("part", "sidewalks"));
            Check(roads.Roads.Count == 2 && roads.Roads[1].Version == 3 && roads.DryRun, "versioned selection");
            Parse(false, "road", paint, ("roads", "17:2,17:2"));
            Parse(false, "road", paint, ("roads", "0:0"));
            Parse(false, "road", paint, ("roads", "1:2"), ("part", "all"));
            Parse(false, "eraseRoad");
            Parse(false, "eraseRoad", ("roads", "1:2"), paint);
            Parse(true, "eraseRoad", ("roads", "1:2"));
            Parse(true, "decal", ("decal", "stain"), ("x", "0"), ("z", "12"), ("scale", "0.25"), ("rotation", "180"));
            Parse(false, "decal", ("decal", "stain"), ("x", "0"), ("z", "8000"));
            Parse(false, "decal", ("decal", "stain"), ("x", "0"), ("z", "12"), ("scale", "30"));
            Parse(false, "undo");
            Parse(false, "redo", ("stamp", "0"));
            Parse(false, "undo", ("stamp", "1"), dab);
            Check(Parse(true, "undo", ("stamp", "3000000000")).Stamp == 3000000000L, "64-bit history stamp");
            Parse(true, "redo", ("stamp", "5"), commit);
            Check(ProceduralKind("cracks/hairline") && ProceduralKind("plantBits/leaves"), "built-in procedural families");
            foreach (string bad in new[] { "picture/picture", "text/own", "external/file", "mud/", "cracks/../file", "mud/{}" })
                Check(!ProceduralKind(bad), "unsupported Decal Maker key " + bad);
            var maker = Parse(true, "decal", ("decal", "maker:puddle/one"), ("x", "0"), ("z", "-8"));
            Check(maker.Scale == 1 && maker.DryRun, "procedural decal preview uses the native 1x step");
            Parse(false, "decal", ("decal", "maker:puddle/one"), ("x", "0"), ("z", "8"), ("settings", "{}"));
            Parse(false, "undoDecal");
            Parse(false, "redoDecal", ("stamp", "0"));
            Parse(true, "undoDecal", ("stamp", "5"), commit);
            Parse(true, "redoDecal", ("stamp", "6"), commit);
            Check(MakerStamp(5, 5, false, false) == 5, "latest bridge edit can be undone");
            Check(MakerStamp(5, 6, false, false) == 0, "an intervening native edit invalidates bridge undo");
            Check(MakerStamp(5, 5, false, true) == 0, "no redo before undo");
            Check(MakerStamp(6, 6, true, true) == 6, "redo of the bridge edit");
            Check(MakerStamp(6, 6, true, false) == 0, "cannot undo twice");
            return count;
        }
    }
}
