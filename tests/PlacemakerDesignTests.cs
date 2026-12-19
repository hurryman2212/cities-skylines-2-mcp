using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class PlacemakerDesignTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool valid, string message)
            {
                if (!valid) throw new Exception(message);
                checks++;
            }
            bool Valid(JObject request) => RequestHandlers.PmDesignReadBody(request.ToString(Formatting.None), out _) == null;
            var save = new JObject { ["action"] = "save", ["kind"] = "recipe", ["type"] = "plaza", ["name"] = "동네 광장" };
            Check(Valid(save), "new recipe from type");
            save["recipe"] = "plaza";
            Check(!Valid(save), "reject two sources");
            save.Remove("type");
            save["kind"] = "preset";
            save["seed"] = uint.MaxValue;
            Check(Valid(save), "new preset from recipe");
            save["id"] = "existing";
            Check(!Valid(save), "cannot overwrite by ID");
            save.Remove("id");
            save["dryRun"] = "false";
            Check(!Valid(save), "do not coerce commit flags");
            save["dryRun"] = true;
            save["file"] = "design.json";
            Check(!Valid(save), "reject file options");
            save.Remove("file");
            foreach (string name in new[] { "", "  ", "path/name", "path\\name", "<img>", "ab\r\nc", new string('x', 61) })
            {
                save["name"] = name;
                Check(!Valid(save), "invalid name");
            }
            var root = new JObject { ["layer"] = "plaza", ["settings"] = new JObject
                { ["size"] = 3, ["trees"] = true, ["assets"] = new JArray("bench", "lamp") } };
            var data = new JObject { ["formatVersion"] = 1, ["root"] = root };
            var import = new JObject { ["action"] = "import", ["kind"] = "recipe", ["name"] = "Plaza 2", ["data"] = data };
            Check(Valid(import), "portable data structure");
            data["formatVersion"] = 2;
            Check(!Valid(import), "unsupported version");
            data["formatVersion"] = 1;
            foreach (string key in new[] { "markers", "touches", "regionOverrides", "$type", "file", "id" })
            {
                root[key] = new JArray();
                Check(!Valid(import), "reject site-specific or unexpected fields");
                root.Remove(key);
            }
            root["settings"]["size"] = new JObject { ["$type"] = "foo" };
            Check(!Valid(import), "no type-enabled deserialization");
            root["settings"]["size"] = 4.5;
            root["locked"] = new JArray("size");
            root["children"] = new JArray(new JObject { ["layer"] = "garden", ["target"] = "plots" });
            Check(Valid(import), "children, locks and fractional values");
            root["children"][0]["enabled"] = 1;
            Check(!Valid(import), "invalid child enable flag");
            root["children"][0]["enabled"] = true;
            for (int i = 0; i < 6; i++) data["root"] = new JObject { ["layer"] = "plaza", ["children"] = new JArray(data["root"]) };
            Check(!Valid(import), "depth limit");
            Check(RequestHandlers.PmDesignReadBody("{\"kind\":\"preset\",\"kind\":\"recipe\"}", out _) != null, "duplicate fields");
            Check(RequestHandlers.PmDesignReadBody("{}{}", out _) != null, "trailing data");
            Check(RequestHandlers.PmDesignReadBody(new string('한', 350000), out _) != null, "UTF-8 body limit");
            var cleanup = new JObject { ["action"] = "cleanup", ["kind"] = "preset", ["id"] = "mine" };
            Check(!Valid(cleanup), "cleanup requires type");
            cleanup["type"] = "park";
            Check(Valid(cleanup), "scoped cleanup");
            cleanup["name"] = "other";
            Check(!Valid(cleanup), "cleanup cannot name a replacement");
            Check(!RequestHandlers.PmOwnsDesign(null, null), "missing receipt");
            Check(!RequestHandlers.PmOwnsDesign("", ""), "empty receipt");
            Check(!RequestHandlers.PmOwnsDesign("old", "new"), "player edited after save");
            Check(RequestHandlers.PmOwnsDesign("original", "original"), "unchanged copy with receipt");
            return checks;
        }
    }
}
