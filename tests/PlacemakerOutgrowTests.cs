using System;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerOutgrowTests
    {
        private sealed class Knob
        {
            public string Id, Kind;
            public string Group = "test", Unit = "";
            public double Min = 0, Max = 1, Step = 1;
            public string[] Options = Array.Empty<string>();
        }

        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }
            var controls = OutgrowControl.Discover(new[]
            {
                new Knob { Id = "fill", Kind = "Choice", Options = new[] { "1", "2", "3" } },
                new Knob { Id = "lawns", Kind = "Toggle" },
                new Knob { Id = "gardenDepth", Kind = "Slider", Max = 200 },
                new Knob { Id = "featureChance", Kind = "Slider", Max = 100 },
                new Knob { Id = "pathChance", Kind = "Slider", Max = 100 },
                new Knob { Id = "hugReach", Kind = "Slider", Max = 500 },
                new Knob { Id = "fixture", Kind = "Choice", Options = new[] { "3", "7" } },
                new Knob { Id = "unsupported", Kind = "Choice", Options = new[] { "none" } },
            });
            Check(controls["fill"].min == 1 && controls["fill"].max == 3, "choice bounds derived from options");
            Check(controls["fixture"].Accepts(7) && !controls["fixture"].Accepts(4), "non-contiguous choice");
            Check(!controls.ContainsKey("unsupported"), "unrepresentable options are not exposed");
            var request = new BridgeRequest { Method = "GET", Path = "/placemaker/outgrow" };
            OutgrowCommand Parse(bool valid, string label)
            {
                var command = new OutgrowCommand();
                Check((command.Parse(request, controls) == null) == valid, label);
                return command;
            }
            var status = Parse(true, "read-only status has no required arguments");
            Check(status.DryRun && status.Action == null && status.Lots.Count == 0, "status cannot submit a stamp");
            request.Query["controls"] = "true";
            Check(Parse(true, "control discovery").IncludeControls, "control discovery opt in");
            request.Query.Remove("controls");
            request.Query["points"] = "0,0;10,0;10,10;0,10";
            Check(Parse(true, "area inspection").Outline.Length == 4, "ordered corners");
            request.Query["points"] = "0,0;10,10;0,10;10,0";
            Parse(false, "self-intersecting outline");
            request.Query["points"] = "0,0;10,0;10,10";
            request.Query["lots"] = "9:2";
            Parse(false, "mixed target formats");
            request.Query.Remove("lots");
            request.Query["action"] = "apply";
            Parse(false, "reject a write action on the status path");

            request.Path = "/build/placemaker/outgrow";
            request.Method = "POST";
            Parse(false, "no polygon writes");
            request.Query.Remove("points");
            Parse(false, "no global stamp");
            foreach (string invalid in new[] { "", "0:0", "5", "5:-1", "5:1,5:1", "1:4,", new string(',', 64) })
            {
                request.Query["lots"] = invalid;
                Parse(false, "reject malformed, duplicate, empty or excessive selections");
            }
            request.Query["lots"] = "3:4,5:6";
            var preview = Parse(true, "two selected buildings");
            Check(preview.DryRun && preview.Look == "zone" && preview.Lots.Count == 2
                && preview.Lots[1].Index == 5 && preview.Lots[1].Version == 6, "default preview preserves entity versions");
            request.Query["dryRun"] = "maybe";
            Parse(false, "invalid preview flag");
            request.Query["dryRun"] = "false";
            request.Query["look"] = "off";
            Parse(false, "an apply must not silently remove");
            request.Query["look"] = "houses";
            request.Query["changes"] = "{\"gardenDepth\":15.5,\"fill\":1,\"lawns\":0}";
            var apply = Parse(true, "allow supported numeric changes");
            Check(!apply.DryRun && apply.Changes["gardenDepth"] == 15.5f && apply.Look == "houses", "explicit apply");
            request.Query["changes"] = "{\"fixture\":7}";
            Check(Parse(true, "discovered options").Changes["fixture"] == 7, "dynamic control ID accepted");
            foreach (string bad in new[] { "[]", "{", "{\"unknown\":2}", "{\"fill\":1.5}", "{\"lawns\":2}",
                "{\"featureChance\":101}", "{\"gardenDepth\":-1}", "{\"hugReach\":NaN}",
                "{\"fill\":1,\"fill\":2}", "{\"pathChance\":\"0\"}" })
            {
                request.Query["changes"] = bad;
                Parse(false, "unsupported or malformed override: " + bad);
            }
            request.Query.Remove("changes");
            request.Query["action"] = "remove";
            Parse(false, "no look on removal");
            request.Query.Remove("look");
            Parse(true, "targeted removal");
            request.Query["action"] = "disable";
            Parse(false, "city switch cannot take lot IDs");
            request.Query.Remove("lots");
            request.Query.Remove("dryRun");
            var disable = Parse(true, "explicit city switch");
            Check(disable.CitySwitch && disable.DryRun, "city switch defaults to preview");
            request.Query["action"] = "enable";
            request.Query["dryRun"] = "false";
            Check(!Parse(true, "enable explicitly").DryRun, "explicit activation");
            request.Query["action"] = "PolishEverything";
            Parse(false, "only supported actions can be invoked");
            request.Query.Remove("dryRun");
            request.Query["action"] = "autoOn";
            var auto = Parse(true, "new building switch");
            Check(auto.AutoSwitch && auto.CitySwitch && auto.DryRun, "new buildings default to preview");
            request.Query["action"] = "autoOff";
            request.Query["lots"] = "30:1";
            Parse(false, "automatic switch cannot be disguised as an individual change");
            request.Query.Remove("lots");
            request.Query["dryRun"] = "false";
            Check(!Parse(true, "turn off automatically").DryRun, "explicit automatic switch");
            return count;
        }
    }
}
