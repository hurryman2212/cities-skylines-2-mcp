using System;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class PlacemakerBuildTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool valid, string message)
            {
                if (!valid) throw new Exception(message);
                checks++;
            }
            var request = new BridgeRequest();
            var args = request.Query;
            string Parse() => new RequestHandlers.PmProjectInput().Parse(request);
            args["points"] = "-20,-20;30,-20;30,20;-20,20";
            Check(Parse() != null, "a type or recipe is required");
            args["type"] = "park";
            var park = new RequestHandlers.PmProjectInput();
            Check(park.Parse(request) == null && park.DryRun && !park.AllowChanges && park.Seed == 1,
                "dry run and clearing protection are default");
            args["setting"] = "{}";
            Check(Parse() != null, "reject misspelled options rather than building defaults");
            args.Remove("setting");
            args["recipe"] = "park";
            Check(Parse() != null, "ambiguous root");
            args.Remove("type");
            args["seed"] = "4294967295";
            args["dryRun"] = "false";
            var recipe = new RequestHandlers.PmProjectInput();
            Check(recipe.Parse(request) == null && !recipe.DryRun && !recipe.AllowChanges && recipe.Seed == uint.MaxValue,
                "explicit recipe and deterministic seed");
            args["allowChanges"] = "yes";
            Check(Parse() != null, "reject mistyped clearing option");
            args["allowChanges"] = "true";
            args["dryRun"] = "0";
            Check(Parse() != null, "reject malformed commit");
            args["dryRun"] = "true";
            args["seed"] = "4294967296";
            Check(Parse() != null, "seed overflow");
            args.Remove("seed");
            args["points"] = "0,0;20,20;20,0;0,20";
            Check(Parse() != null, "reject self-intersection");
            args["points"] = "0,0;20,0;9999,100";
            Check(Parse() != null, "reject out-of-map boundary");
            args["picks"] = "[]";
            Check(Parse() != null, "a polygon and road picks cannot be combined");
            args.Remove("points");
            Check(Parse() == null, "pass picks to the native intersection validator");
            args["touches"] = "[]";
            Check(Parse() != null, "unsupported edits cannot accompany picks");
            Check(RequestHandlers.PmTouchPoint(new JObject { ["x"] = 4.5, ["z"] = -7 }, out var touch)
                && touch.x == 4.5f && touch.y == -7, "finite sketch point");
            Check(!RequestHandlers.PmTouchPoint(new JObject { ["x"] = 0, ["z"] = "7" }, out _), "reject text coordinates");

            var marker = new JObject { ["kind"] = "entrance", ["x"] = 12, ["z"] = -4 };
            Check(RequestHandlers.PmMarkerInput(marker, out var kind, out var path, out var point, out var crossing)
                && kind == "entrance" && path == "0" && point.x == 12 && point.y == -4 && !crossing, "default root marker");
            marker["path"] = "0/1";
            marker["crosswalk"] = true;
            Check(RequestHandlers.PmMarkerInput(marker, out _, out path, out _, out crossing)
                && path == "0/1" && crossing, "child layer marker");
            marker["crosswalk"] = "false";
            Check(!RequestHandlers.PmMarkerInput(marker, out _, out _, out _, out _), "reject ambiguous crossing");
            marker.Remove("crosswalk");
            marker["x"] = double.NaN;
            Check(!RequestHandlers.PmMarkerInput(marker, out _, out _, out _, out _), "reject invalid marker coordinates");
            marker["x"] = 5;
            marker["target"] = "0";
            Check(!RequestHandlers.PmMarkerInput(marker, out _, out _, out _, out _), "reject mistyped marker field");

            object Value(string kind, JToken value) => RequestHandlers.PmProjectValue(kind, value, 1, 10, new[] { "small" });
            Check((double)Value("Slider", 7.5) == 7.5, "preserve numeric slider");
            Check(Value("Slider", 20) == null && Value("Slider", "4") == null &&
                Value("Slider", double.NaN) == null, "reject out-of-range and nonnumeric slider inputs");
            Check((bool)Value("Toggle", true) && Value("Toggle", 1) == null, "real booleans");
            Check((string)Value("Choice", "small") == "small" && Value("Choice", "invalid") == null, "choice IDs");
            Check(Value("AssetMulti", new JArray("a", "b")) is string[] items && items.Length == 2 &&
                Value("AssetMulti", new JArray("a", 2)) == null, "asset list types");
            Check(Value("Unknown", "x") == null && Value("Text", new string('a', 1025)) == null, "unsupported inputs");

            Check(RequestHandlers.PmProjectBlocker(false, false, true, false, false, false) == null, "ready project");
            Check(RequestHandlers.PmProjectBlocker(false, false, true, false, true, false) != null, "require clearing approval");
            Check(RequestHandlers.PmProjectBlocker(false, false, true, false, true, true) == null, "explicitly approved changes");
            Check(RequestHandlers.PmProjectBlocker(true, false, true, false, true, true) != null, "never override planner errors");
            Check(RequestHandlers.PmProjectBlocker(false, true, true, false, true, true) != null, "never build empty plans");
            Check(RequestHandlers.PmProjectBlocker(false, false, false, false, true, true) != null, "never ignore cost");
            Check(RequestHandlers.PmProjectBlocker(false, false, true, true, true, true) != null, "never replace staged group");
            return checks;
        }
    }
}
