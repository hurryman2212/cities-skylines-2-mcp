using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerStudioPanelTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string label)
            {
                if (!ok) throw new Exception(label);
                count++;
            }
            StudioPanelInput Parse(string fields, bool pass = true)
            {
                var input = new StudioPanelInput();
                bool valid = true;
                try { input.Parse("{'dryRun':true," + fields + "}"); }
                catch (Exception e) when (e is ArgumentException || e is JsonException) { valid = false; }
                Check(valid == pass, fields);
                return input;
            }
            const string paint = "'panel':'studio',";
            const string maker = "'panel':'decals',";
            Parse(paint + "'action':'pick','id':'ground','arm':false");
            Parse(paint + "'action':'set','id':'mine','key':'color','value':'#ABCDEF'", false);
            Parse(paint + "'action':'set','id':'mine','key':'color','value':'#ABCDEF','expectedVersion':2");
            Parse(paint + "'action':'saveNew','id':'new:1','value':'test'", false);
            Parse(maker + "'action':'discard','id':'mine:2','confirm':'yes'", false);
            Parse(maker + "'action':'pick','id':'mine:2','arm':'false'", false);
            Parse(maker + "'action':'reset','id':'mine:2'", false);
            Parse(maker + "'action':'set','id':'mine:2','key':'x','value':{'path':'file'}", false);
            foreach (var action in new[] { "pasteCode", "copyCode", "files", "openFile", "image", "clearDecals", "clearPaint", "del", "openFolder", "anarchy" })
                Parse(maker + "'action':'" + action + "'", false);
            var values = JObject.Parse("{'size':1,'sizeMin':1,'sizeMax':100,'lift':0,'lifts':[0,1],'step':0," +
                "'steps':[1,2],'onWalks':false,'edges':'even','strength':0,'ground':'any'}");
            bool Brush(string p, string key, string value) => Parse(p + "'action':'brush','key':'" + key
                + "','value':" + value).Brush(values);
            Check(Brush(paint, "strength", "0.1") && !Brush(paint, "strength", "0"), "studio strength");
            Check(Brush(maker, "step", "1") && !Brush(maker, "step", "2"), "native scale list");
            Check(Brush(maker, "lift", "1") && !Brush(maker, "lift", "0.1"), "native lift list");
            Check(!Brush(maker, "sizeMax", "500") && !Brush(maker, "size", "101"), "immutable bounds");
            Check(Brush(maker, "edges", "'gather'") && !Brush(paint, "edges", "'gather'"), "panel isolation");
            Check(Brush(paint, "onWalks", "false") && !Brush(paint, "onWalks", "'false'"), "typed flag");
            var cut = Parse(maker + "'action':'cut','id':'mine:1','key':'point','value':[0.2,0.5]");
            Check(cut.Text == "0.2,0.5" && cut.Drawing(31) && !cut.Drawing(32), "cut coordinate and cap");
            var shape = Parse(maker + "'action':'shape','id':'mine:1','key':'point','value':[-1,0.5]");
            Check(!shape.Drawing(0), "shape bounds");
            var edit = Parse(maker + "'action':'set','id':'mine:1','key':'image','value':'pm:heart'");
            var spec = JObject.Parse("{'id':'image','widget':'image'}");
            Check(edit.Setting(spec, f => f == "pm:heart") && !edit.Setting(spec, _ => false), "image catalog");
            edit.Value = "../path.png";
            Check(!edit.Setting(spec, _ => true), "image cannot be a path");
            var before = new StudioPanelInput();
            bool blocked = false;
            try { before.Parse("{'panel':'decals','action':'discard','id':'mine:2','dryRun':false}"); }
            catch (ArgumentException) { blocked = true; }
            Check(blocked, "discard confirmation");
            return count;
        }
    }
}
