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
            Check(!MaterialInput.Control(control, "smooth"), "image lookup fails closed without a library");
            bool Known(string file) => file == "강변 포장.png" || file == "pm:checker";
            Check(MaterialInput.Control(control, "강변 포장.png", Known), "library file name");
            Check(MaterialInput.Control(control, "pm:checker", Known), "registered built-in");
            Check(!MaterialInput.Control(control, "pm:missing", Known), "unknown built-in");
            Check(!MaterialInput.Control(control, "absent.png", Known), "missing library key");
            Check(!MaterialInput.Control(control, "강변 포장.PNG", Known), "no key normalization");
            Check(!MaterialInput.Control(control, 7, _ => true), "reject non-string reference");
            foreach (string path in new[] { "", "..", ".", "../a.png", @"..\a.png", @"C:\a.png", "https://host/a.png",
                "C:relative.png", "pm:../a.png", "file:foo", "a.png:stream", "a\n.png", new string('a', 256) })
                Check(!MaterialInput.Control(control, path, _ => true), "reject paths before resolving the library");

            var picture = JArray.Parse(@"[{'id':'image','widget':'image'},{'id':'sizeM','widget':'slider','min':0.25,'max':50}]");
            string Picture(string raw) => MaterialInput.CheckValues("picture", JObject.Parse(raw), picture, Known);
            Check(Picture(@"{'image':'강변 포장.png','sizeM':6}") == null, "picture paint");
            Check(Picture(@"{'image':'pm:checker'}") == null, "picture decal layer");
            Check(Picture("{}") != null, "image control must have a value");
            Check(Picture(@"{'file':'강변 포장.png'}") != null, "file is not an image key");
            Check(Picture(@"{'image':'pm:checker','file':'../unsafe.png'}") != null, "reject hidden aliases");
            Check(Picture(@"{'image':'pm:checker','sizeM':90}") != null, "validate other controls");
            Check(Picture(@"{'image':{'path':'강변 포장.png'}}") != null, "no nested object reference");
            Check(MaterialInput.CheckValues("soil", JObject.Parse(@"{'image':'../x'}"), new JArray(), Known, true) != null,
                "reject the legacy image fallback on a non-image material");
            var dynamicImage = JArray.Parse(@"[{'id':'mapped','widget':'image'}]");
            Check(MaterialInput.CheckValues("other", JObject.Parse(@"{'mapped':'pm:checker'}"), dynamicImage, Known) == null,
                "resolve dynamic image widget IDs");
            Check(MaterialInput.CheckValues("other", JObject.Parse(@"{'mapped':'bad.png'}"), dynamicImage, Known, true) != null,
                "missing dynamic reference on an existing material");
            var decal = JObject.Parse(@"{'format':1,'kind':'decal','name':'Logo','seed':1,'values':{},'layers':[
                {'kind':'picture','visible':false,'values':{'image':'pm:checker'}}]}");
            Check(MaterialInput.Header(decal) == null && Picture(decal["layers"][0]["values"].ToString()) == null,
                "image references survive decal definition round-trip");
            decal["layers"][0]["values"]["image"] = "missing.png";
            Check(Picture(decal["layers"][0]["values"].ToString()) != null, "hidden layer still requires an image");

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
