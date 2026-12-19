using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class PlacemakerPictureDecalTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception(label);
                checks++;
            }
            // Small native-shaped controls fixture. No installed mod or live city needed.
            var doc = JObject.Parse(@"{
                'groups':[{'types':[
                    {'id':'picture','settings':[
                        {'id':'image','widget':'image'},
                        {'id':'cutPicks','widget':'image','action':'Cut out'},
                        {'id':'cutEverywhere','widget':'toggle'},
                        {'id':'contrast','widget':'slider','min':0,'max':100,'step':1}]},
                    {'id':'centerpiece','settings':[
                        {'id':'pattern','widget':'seg','options':[{'id':'picture'}],'only':{'kind':['kaleidoscope']}},
                        {'id':'kaleidoImage','widget':'image'},
                        {'id':'outer','widget':'toggle','only':{'kind':['medallion']}}]},
                    {'id':'puddle','outlined':true,'sets':['wet']},
                    {'id':'tracks','outlined':false}
                ]}],
                'shape':[
                    {'id':'shape','widget':'tiles','options':[{'id':'picture'},{'id':'own'}]},
                    {'id':'maskPicture','widget':'image'},
                    {'id':'ownShape','widget':'image','action':'Draw'},
                    {'id':'width','widget':'slider','min':0.05,'max':60,'step':0.01}
                ],
                'sets':{'wet':{'settings':[{'id':'frozen','widget':'toggle'}]}},
                'shared':{'color':[{'id':'color','widget':'color'}],
                          'finish':[{'id':'fade','widget':'slider','min':0,'max':100,'step':1}]}
            }");
            const string picture = "picture/picture";
            const string kaleido = "centerpiece/kaleidoscope";
            const string puddle = "puddle/one";
            bool Available(string file) => file == "Test A+B.png" || file == "pm:heart";
            string Input(string key, string raw, bool valid)
            {
                string error = RequestHandlers.MakerPictureInput(doc, key, raw, Available, out string result);
                Check((error == null) == valid && (result != null) == valid, "unexpected validation for " + key + ": " + raw);
                return result;
            }
            Input(picture, null, false);
            string simple = Input(puddle, null, true);
            Check(simple == "{\"kind\":\"one\",\"seed\":1}", "existing procedural settings unchanged");
            string first = Input(picture, "{'image':'Test A+B.png','contrast':58,'seed':12,'fade':5,'color':'#123abc'}", true);
            string second = Input(picture, "{'seed':12,'color':'#123abc','image':'Test A+B.png','fade':5,'contrast':58}", true);
            Check(first == second, "stable settings order regardless of input key order");
            var actual = JObject.Parse(first);
            Check((string)actual["kind"] == "picture" && (string)actual["image"] == "Test A+B.png"
                && (int)actual["seed"] == 12 && actual.Properties().Last().Name == "seed", "explicit picture and seed");
            Input(picture, "{'image':'pm:heart','cutPicks':'0,1;0.5,0.01,20,95','cutEverywhere':true}", true);
            var pattern = JObject.Parse(Input(kaleido, "{'kaleidoImage':'pm:heart'}", true));
            Check((string)pattern["pattern"] == "picture" && (string)pattern["kind"] == "kaleidoscope",
                "activate the kaleidoscope image");
            var mask = JObject.Parse(Input(puddle, "{'maskPicture':'pm:heart','width':0.05,'frozen':true}", true));
            Check((string)mask["shape"] == "picture" && (bool)mask["frozen"], "mask and inherited controls");
            Input(puddle, "{'maskPicture':'pm:heart','shape':'own'}", false);
            Input(puddle, "{'maskPicture':'pm:heart','ownShape':'pm:heart'}", false);
            Input("tracks/car", "{'maskPicture':'pm:heart'}", false);
            Input("centerpiece/medallion", "{'kaleidoImage':'pm:heart'}", false);
            Input(kaleido, "{'kaleidoImage':'pm:heart','outer':true}", false);
            Input("text/own", "{'image':'pm:heart'}", false);
            foreach (string invalid in new[]
            {
                "", "[]", "{}", "not JSON", "{'image':'unknown.png'}", "{'image':'pm:heart','image':'pm:heart'}",
                "{'image':'pm:heart','kind':'other'}", "{'image':'pm:heart','seed':2147483648}",
                "{'image':'pm:heart','seed':true}", "{'image':'pm:heart','cutPicks':'-1,1'}",
                "{'image':'pm:heart','cutPicks':'0.2,0.7,200,1'}", "{'image':'pm:heart','cutPicks':'NaN,1'}",
                "{'image':'pm:heart','cutPicks':'" + string.Join(";", Enumerable.Repeat("0,1", 33)) + "'}",
                "{'image':'pm:heart','contrast':50.5}", "{'image':'pm:heart','contrast':101}",
                "{'image':'pm:heart','contrast':NaN}", "{'image':'pm:heart','cutEverywhere':1}",
                "{'image':'pm:heart','unexpected':{}}", "{'image':'pm:heart','maskPicture':'pm:heart'}",
            }) Input(picture, invalid, false);
            foreach (string bad in new[] { "/tmp/test.png", "../test.png", "C:\\folder\\file.png", "file:test.png", "pm:../test", ".." })
            {
                var raw = new JObject { ["image"] = bad }.ToString();
                Check(RequestHandlers.MakerPictureInput(doc, picture, raw, _ => true, out _) != null,
                    "reject paths even before looking up the image");
            }
            return checks;
        }
    }
}
