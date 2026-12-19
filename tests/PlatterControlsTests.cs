using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Input = CS2MCP.RequestHandlers.PlatterControlInput;

namespace CS2MCP
{
    public static class PlatterControlsTests
    {
        private sealed class Controls
        {
            internal bool Spawn;
            internal int[] Modes;
            internal int Calls;
            private void SetAllowSpawning(bool enabled) { Spawn = enabled; Calls++; }
            private void SetSnapModes(int[] values) { Modes = values; Calls++; }
        }

        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }
            var get = new BridgeRequest { Path = "/platter/controls", Method = "GET" };
            var input = new Input();
            Check(input.Parse(get) == null && input.Inspect && input.DryRun, "read-only controls");
            var row = JObject.FromObject(RequestHandlers.PlatterZoneRow(new
            {
                Index = 7, Name = "JP Residential", Thumbnail = "zone.svg", AreaType = "Residential",
                Group = new Entity { Index = 15, Version = 3 },
                AssetPacks = new[] { new Entity { Index = 16, Version = 2 }, new Entity { Index = 17, Version = 1 } },
            }));
            Check((int)row["index"] == 7 && (string)row["name"] == "JP Residential"
                && (string)row["group"] == "15:3" && (string)row["thumbnail"] == "zone.svg"
                && row["assetPacks"].Values<string>().SequenceEqual(new[] { "16:2", "17:1" }),
                "zone metadata links the matching native group and asset packs by versioned ID");
            get.Body = "{}";
            Check(new Input().Parse(get) != null, "no GET body");
            get.Body = null;
            get.Query["dryRun"] = "false";
            Check(new Input().Parse(get) != null, "no query override");
            bool Valid(string json)
            {
                input = new Input();
                return input.Parse(new BridgeRequest { Path = "/build/platter/controls", Method = "POST", Body = json.Replace('\'', '"') }) == null;
            }
            Check(Valid("{'changes':{'allowSpawning':false,'snapModes':[]}}") && input.DryRun && !input.Activate,
                "preview global setting without activating tool");
            Check(Valid("{'changes':{'showZones':true,'showContourLines':false,'renderParcels':true,'enableOverlayForTools':true,"
                + "'snapModes':['ParcelFrontAlign','RoadSide','ZoneSide','ParcelEdge'],'setback':8},'dryRun':false}")
                && !input.DryRun && input.Changes["snapModes"].Values<string>().SequenceEqual(Input.Modes), "canonical snap modes");
            Check(Valid("{'changes':{'width':8,'depth':2,'preZone':'None'}}")
                && (string)input.Changes["preZone"] == "PlatterUnzoned" && input.Selection, "selection preview");
            Check(Valid("{'changes':{'width':1,'depth':6,'preZone':'JP Residential Low'},'activateTool':true,'dryRun':false}")
                && input.Activate && !input.DryRun, "explicit activation");
            Check(Valid("{'releaseTool':true}") && input.Release && input.DryRun, "release only");
            Check(Valid("{'activateTool':true}") && input.Activate && input.DryRun, "activate only");
            foreach (var body in new[] { "{}", "null", "[]", "{", "{'changes':null}", "{'changes':{}}", "{'releaseTool':1}",
                "{'releaseTool':true,'activateTool':true}", "{'releaseTool':true,'changes':{}}", "{'changes':{'width':2},'dryRun':false}",
                "{'changes':{'depth':2},'dryRun':false}", "{'changes':{'preZone':'None'},'dryRun':false}",
                "{'changes':{'allowSpawning':true},'dryRun':true,'dryRun':false}", "{'changes':{'showZones':true},'dryRun':'false'}",
                "{'changes':{'showZones':true,'showZones':false}}", "{'action':'showTutorial','changes':{}}",
                "{'action':'selectParcel'}", "{'action':'selectParcel','parcel':'0:2'}", "{'action':'startRelocate','parcel':'01:2'}",
                "{'action':'selectParcel','parcel':'123:0'}", "{'action':'dismissChangelog','parcel':'1:2'}",
                "{'action':'RemoveIcons'}", "{'action':'OPEN_LINK'}", "{'action':'inspectOrphanIcons','dryRun':false}",
                "{'action':'removeAllParcels','dryRun':false}", "{'action':'removeAllParcels','confirmation':'yes','parcelIds':['1:2'],'dryRun':false}" })
                Check(!Valid(body), "unsafe request accepted " + body);
            foreach (var pair in new[] { "'width':0", "'width':9", "'depth':1", "'depth':7", "'depth':3.5", "'setback':-1",
                "'setback':8.001", "'setback':NaN", "'width':999999999999999999999999", "'showZones':'true'", "'allowSpawning':0",
                "'snapModes':['ParcelEdge','ParcelEdge']", "'snapModes':['Side']", "'snapModes':[1]", "'preZone':' '",
                "'toolMode':'RoadEdge'", "'RemoveParcels':true", "'set_AllowSpawn':true" })
                Check(!Valid("{'changes':{" + pair + "}}"), "unsupported value accepted " + pair);
            foreach (var action in new[] { "dismissTutorial", "showTutorial", "showChangelog", "dismissChangelog", "markChangelogRead", "createFromZone",
                "inspectOrphanIcons", "removeAllParcels" })
                Check(Valid("{'action':'" + action + "'}") && input.DryRun, "preview " + action);
            foreach (var action in new[] { "selectParcel", "startRelocate" })
                Check(Valid("{'action':'" + action + "','parcel':'12:5'}") && input.Parcel.Index == 12 && input.Parcel.Version == 5, action);
            string remove = "{'action':'removeAllParcels','dryRun':false,'confirmation':'" + Input.Confirmation + "','parcelIds':";
            Check(!Valid(remove + "[]}"), "no empty removal");
            Check(!Valid(remove + "['1:2','1:2']}"), "duplicate removal IDs");
            Check(Valid(remove + "['1:2','3:4']}") && input.Expected.SetEquals(new[] { "3:4", "1:2" })
                && !input.Expected.SetEquals(new[] { "1:2", "3:5" }), "entity versions must match");
            Check(Valid("{'action':'removeOrphanIcons'}") && input.DryRun
                && !input.ReviewedIcons(new[] { "1:2" }), "icon cleanup defaults to preview");
            string icons = "{'action':'removeOrphanIcons','dryRun':false,'confirmation':'" + Input.IconConfirmation + "','iconIds':";
            Check(Valid(icons + "['1:2','3:4']}") && input.ReviewedIcons(new[] { "3:4", "1:2" }),
                "reviewed icons match regardless of query order");
            foreach (var changed in new[] { Array.Empty<string>(), new[] { "1:2" }, new[] { "1:2", "3:5" },
                new[] { "1:2", "1:2" }, new[] { "1:2", "3:4", "5:6" } })
                Check(!input.ReviewedIcons(changed), "refuse an empty or changed live icon set");
            foreach (string bad in new[]
            {
                "{'action':'removeOrphanIcons','dryRun':false}",
                icons + "[]}", icons + "['1:2','1:2']}", icons + "['02:5']}", icons + "['1:0']}",
                icons.Replace(Input.IconConfirmation, Input.Confirmation) + "['1:2']}",
                icons.Replace("iconIds", "parcelIds") + "['1:2']}",
                icons.Replace("removeOrphanIcons", "inspectOrphanIcons") + "['1:2']}",
                icons + "['1:2'],'parcelIds':['1:2']}",
                icons + "[" + string.Join(",", Enumerable.Range(1, 129).Select(n => $"'{n}:1'")) + "]}",
            }) Check(!Valid(bad), "unsafe icon request " + bad);
            var ui = new Controls();
            var spawn = RequestHandlers.PlatterSetter(ui, "SetAllowSpawning", true);
            var modes = RequestHandlers.PlatterSetter(ui, "SetSnapModes", new[] { 2, 4 });
            Check(ui.Calls == 0, "resolving native callbacks must have no side effects");
            spawn();
            modes();
            Check(ui.Calls == 2 && ui.Spawn && ui.Modes.SequenceEqual(new[] { 2, 4 }), "typed native callbacks");
            return count;
        }
    }
}
