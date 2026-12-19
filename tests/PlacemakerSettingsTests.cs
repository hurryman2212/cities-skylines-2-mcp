using System;
using Game.Settings;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class PlacemakerSettingsTests
    {
        private enum Detail { Simple, Normal, Detailed }
        private sealed class Panel
        {
            [SettingsUISection("Main", "Panel"), SettingsUISlider(min = 60, max = 120, step = 1)]
            public int PanelSize { get; set; } = 100;
            [SettingsUISection("Main", "Layout"), SettingsUISlider(min = 0, max = 10, step = 0.5f)]
            public float EdgeMargin { get; set; } = 2;
            [SettingsUISection("Main", "Preview")]
            public Detail PreviewDetail { get; set; } = Detail.Normal;
            [SettingsUISection("Building", "Build")]
            public bool FreeMode { get; set; }
            [SettingsUISection("Building", "Build")]
            public bool ServiceFees { get; set; } = true;
            [SettingsUISection("AreaTools", "Brush")]
            public bool BrushStopZoned { get; set; } = true;
            [SettingsUISection("AreaTools", "Brush")]
            public bool BrushStopAllZoned { get; set; } = true;
            [SettingsUISection("AreaTools", "Brush")]
            public bool BlockPaintAvoidEmptyZones { get; set; } = true;
            [SettingsUISection("Main", "Panel"), SettingsUIHidden]
            public bool Hidden { get; set; }
            [SettingsUISection("AreaTools", "Brush"), SettingsUIButton]
            public bool Reset { get => throw new Exception(); set => throw new Exception(); }
            [SettingsUISection("Developer", "Popups")]
            public bool Debug { get; set; }
        }

        public static int Run()
        {
            int checks = 0;
            void Check(bool valid, string message)
            {
                if (!valid) throw new Exception(message);
                checks++;
            }
            bool Valid(string data) => RequestHandlers.PmSettingsRequest(data, out _) == null;
            Check(Valid("{'action':'set','changes':{'PanelSize':110}}"), "preview");
            Check(!Valid("{'action':'set','changes':{},'dryRun':false}"), "explicit global confirmation");
            Check(!Valid("{'action':'backup','dryRun':'false'}"), "no flag coercion");
            Check(!Valid("{'action':'backup','path':'file'}"), "no file access");
            Check(!Valid("{'action':'resetKeys','action':'backup'}"), "duplicate fields");
            Check(!Valid("{'action':'backup'}{}"), "trailing data");
            Check(!Valid("{'action':'prepareUninstall'}"), "hidden button");
            Check(!Valid("{'action':'set','data':{}}"), "no accidental import");
            var preview = new RequestHandlers.PmMaintenancePreview { Action = "removeEverything", Generation = 7, Snapshot = "city" };
            var commit = new JObject { ["action"] = preview.Action, ["ticket"] = preview.Ticket,
                ["confirmation"] = "REMOVE ALL PLACEMAKER GROUPS", ["confirmGlobal"] = true, ["dryRun"] = false };
            Check(Valid(commit.ToString()) && preview.Matches(commit, 7, "city"), "matching confirmation");
            Check(!preview.Matches(commit, 8, "city") && !preview.Matches(commit, 7, "new"), "changed city or impact");
            commit["confirmation"] = "yes";
            Check(!preview.Matches(commit, 7, "city"), "literal confirmation");
            commit["confirmation"] = RequestHandlers.PmConfirmation(preview.Action);
            commit["ticket"] = "stale";
            Check(!preview.Matches(commit, 7, "city"), "ticket mismatch");

            var values = new Panel();
            var panel = new RequestHandlers.PmSettingsPanel(values);
            int applies = 0;
            int Change(string patch, bool dry = false) => panel.Change(JObject.Parse(patch), false, dry, () => applies++).Status;
            Check(panel.Snapshot().Count == 8 && panel.List("PanelSize", "Main").Status == 200, "visible controls");
            Check(panel.List("Debug", null).Status == 404, "no developer controls");
            foreach (string patch in new[] { "{'Reset':true}", "{'Hidden':true}", "{'PanelSize':121}", "{'PanelSize':60.5}",
                "{'EdgeMargin':2.2}", "{'PreviewDetail':'0'}", "{'FreeMode':'true'}", "{'PanelSize':110,'Debug':true}" })
                Check(Change(patch) == 400, "invalid update " + patch);
            const string change = "{'PanelSize':110,'EdgeMargin':0.5,'PreviewDetail':'Detailed','BrushStopZoned':false}";
            Check(Change(change, true) == 200 && values.PanelSize == 100 && applies == 0, "preview only");
            Check(Change(change) == 200 && values.PanelSize == 110 && values.EdgeMargin == 0.5f &&
                values.PreviewDetail == Detail.Detailed && applies == 1, "apply batch once");
            Check(!values.BrushStopAllZoned && !values.BlockPaintAvoidEmptyZones, "clear dependent zoning flags");
            Check(Change(change) == 200 && applies == 1, "no-op");
            Check(Change("{'FreeMode':true,'ServiceFees':false}") == 409 && !values.FreeMode, "disabled setting");
            Check(Change("{'BrushStopAllZoned':true}") == 400, "conflicting settings");
            int attempts = 0;
            Check(panel.Change(JObject.Parse("{'PanelSize':90}"), false, false, () =>
                { if (++attempts == 1) throw new Exception(); }).Status == 500 && values.PanelSize == 110, "rollback");
            var data = JObject.Parse("{'kind':'placemaker-export','format':1,'options':{'PanelSize':90,'Hidden':true},'files':{'x':'y'}}");
            Check(RequestHandlers.PmSettingsImport(data, panel.Snapshot(), out var imported) == null &&
                imported.Count == 1 && (int)imported["PanelSize"] == 90, "only known scalar options");
            data["kind"] = "placemaker-settings";
            Check(RequestHandlers.PmSettingsImport(data, panel.Snapshot(), out _) != null, "no extra sections in portable export");
            Check(Valid("{'action':'importEverything','file':'광장 2026.json'}"), "native backup filename");
            Check(!Valid("{'action':'importEverything','data':{}}") && !Valid("{'action':'importEverything','file':'../x.json'}"),
                "native restore only from the backup folder");
            foreach (string name in new[] { "../x.json", "C:x.json", @"..\x.json", "nul.json", "x.json:ads.json", "COM1.file.json", "x.txt" })
                Check(!RequestHandlers.PmBackupName(name), "unsafe filename " + name);
            var files = new JObject
            {
                ["presets.json"] = "{\"presets\":[]}",
                ["polish-looks.json"] = "{\"looks\":[]}",
                ["defaults.json"] = "{\"layers\":{}}",
                ["Recipes/동네.json"] = "{\"root\":{\"layer\":\"plaza\"}}"
            };
            var backup = new JObject
            {
                ["kind"] = "placemaker-export", ["format"] = 1, ["made"] = "2026", ["mod"] = "2.0",
                ["options"] = panel.Snapshot(), ["files"] = files,
                ["citySettings"] = JObject.Parse("{'newBuildings':true,'zoneTypes':{'homes':'auto'}}")
            };
            bool Restore() => RequestHandlers.PmBackupManifest(backup.ToString(), panel, out _) == null;
            Check(Restore(), "valid native backup");
            foreach (string member in new[] { "Recipes/../x.json", @"Recipes\x.json", "Other/test.json", "Recipes/동네.JSON",
                "Recipes/NUL.json", "Recipes/X/b.json", "Recipes/.json", "Presets.json" })
            {
                files[member] = "{\"layer\":\"trees\"}";
                Check(!Restore(), "unsafe, ambiguous or out-of-scope member " + member);
                files.Remove(member);
            }
            files["presets.json"] = "{\"presets\":{},\"presets\":[]}";
            Check(!Restore(), "duplicate nested keys");
            files.Remove("presets.json");
            Check(Restore(), "native backups may intentionally omit a shared library");
            backup["options"]["PanelSize"] = 500;
            Check(!Restore(), "invalid visible setting");
            backup["options"]["PanelSize"] = 100;
            backup["options"]["Reset"] = true;
            Check(!Restore(), "disallow embedded actions");
            ((JObject)backup["options"]).Remove("Reset");
            backup["citySettings"]["newBuildings"] = "yes";
            Check(!Restore() && applies == 1, "invalid city toggle and no actual writes");
            return checks;
        }
    }
}
