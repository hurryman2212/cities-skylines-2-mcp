using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerMaterialsTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool valid, string label)
            {
                if (!valid) throw new Exception(label);
                count++;
            }

            Check(MaterialInput.Id("starter-asphalt-carpark"), "native starter ID");
            foreach (string invalid in new[] { null, "", "../input", "http://test", "file.json", "bad\nid", new string('a', 65) })
                Check(!MaterialInput.Id(invalid), "reject non-library IDs");
            Check(MaterialInput.Name("벽돌 2"), "localized display name");
            Check(!MaterialInput.Name("external/file") && !MaterialInput.Name("https://example.org"), "no paths or URLs");

            JObject Parse(string raw)
            {
                try { return MaterialInput.Parse(raw); }
                catch (JsonException) { return null; }
            }
            Check(Parse("{\"id\":1,\"id\":2}") == null, "duplicate field");
            Check(Parse("{} {}") == null, "trailing content");
            Check(Parse("{\"a\":" + new string('[', 11) + new string(']', 11) + "}") == null, "nesting limit");
            Check(Parse(new string(' ', 65536) + "{}") == null, "body limit");
            bool Args(string raw) => MaterialArguments(JObject.Parse(raw));
            Check(Args(@"{'action':'create','kind':'brick','name':'Brick'}"), "create by kind");
            Check(!Args(@"{'action':'create','kind':'brick','name':'Brick','file':'x'}"), "unexpected argument");
            Check(!Args(@"{'action':'edit','id':'starter','name':'New'}"), "edit version required");
            Check(Args(@"{'action':'edit','id':'p-123','expectedVersion':4,'values':{'color':'#eeeeff'}}"), "edit guard");
            Check(!Args(@"{'action':'cleanup','id':'p-123'}"), "cleanup version required");
            Check(!Args(@"{'action':'cleanup','id':'p-123','expectedVersion':1,'values':{}}"), "no cleanup extras");
            Check(!Args(@"{'action':'import','definition':{},'id':'existing'}"), "no overwrite during import");
            Check(!Args(@"{'action':'clear'}"), "no global operations");

            var definition = JObject.Parse(@"{'format':3,'kind':'asphalt','name':'Lane','seed':9,'values':{'age':10}}");
            Check(MaterialInput.Header(definition) == null, "paint export");
            definition["id"] = "starter-asphalt-carpark";
            Check(MaterialInput.Header(definition) != null, "ID cannot be imported");
            definition.Remove("id");
            definition["layers"] = JArray.Parse(@"[{'kind':'cracks','values':{}}]");
            Check(MaterialInput.Header(definition) != null, "paint has no decal layers");
            definition["kind"] = "decal";
            Check(MaterialInput.Header(definition) != null, "decal format version");
            definition["format"] = 1;
            Check(MaterialInput.Header(definition) == null, "valid decal layer");
            definition["layers"][0]["visible"] = "false";
            Check(MaterialInput.Header(definition) != null, "visible must be boolean");
            definition["layers"] = new JArray();
            Check(MaterialInput.Header(definition) != null, "empty decal");

            var control = JObject.Parse(@"{'widget':'slider','min':0,'max':10}");
            Check(MaterialInput.Control(control, 4.5) && !MaterialInput.Control(control, "4.5"), "numeric slider");
            Check(!MaterialInput.Control(control, double.PositiveInfinity) && !MaterialInput.Control(control, double.NaN), "finite only");
            Check(!MaterialInput.Control(control, 10.1), "range");
            control["widget"] = "toggle";
            Check(MaterialInput.Control(control, true) && !MaterialInput.Control(control, 1), "boolean toggle");
            control["widget"] = "color";
            Check(MaterialInput.Control(control, "#90aBCD") && !MaterialInput.Control(control, "#fffZZZ"), "literal RGB");
            control["widget"] = "tiles";
            control["options"] = JArray.Parse(@"[{'id':'smooth'}]");
            Check(MaterialInput.Control(control, "smooth") && !MaterialInput.Control(control, "unknown"), "enumerated tile");
            control["widget"] = "image";
            Check(!MaterialInput.Control(control, "smooth"), "image references disabled");

            bool Blend(string raw) => MaterialInput.Blend(JObject.Parse(raw), id => id == "p-ok", a => a == "Bush01") == null;
            Check(Blend(@"{'m1':'p-ok','f1':2,'t1':89,'g1':[{'a':'Bush01','d':1.5,'c':50}]}"), "ground layer with foliage");
            foreach (var bad in new[] { "{}", "{'m1':'p-unknown'}", "{'m1':'p-ok','m3':'p-ok'}", "{'m1':'p-ok','g1':[{'a':'Unknown','d':2,'c':40}]}",
                "{'m1':'p-ok','s1':101}", "{'m1':'p-ok','f1':60,'t1':20}", "{'m1':'p-ok','e1':31}",
                "{'m1':'p-ok','z1':-1}", "{'m1':'p-ok','arbitrary':42}", "{'m1':'p-ok','s1':'10'}" })
                Check(!Blend(bad), "invalid blend: " + bad);
            return count;
        }
    }
}
