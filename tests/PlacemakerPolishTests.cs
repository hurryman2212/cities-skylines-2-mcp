using System;
using System.Collections.Generic;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerPolishTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string why)
            {
                if (!ok) throw new Exception(why);
                count++;
            }
            var knobs = new Dictionary<string, OutgrowControl>
            {
                ["lawns"] = new OutgrowControl { kind = "toggle", min = 0, max = 1 },
                ["fill"] = new OutgrowControl { kind = "choice", min = 1, max = 3, options = new[] { 1d, 3d } },
            };
            PolishInput Parse(string fields, bool pass = true)
            {
                var cmd = new PolishInput();
                string error = cmd.Parse("{\"dryRun\":true," + fields + "}", knobs);
                Check((error == null) == pass, fields + " " + error);
                return cmd;
            }
            Check(new PolishInput().Parse("{\"action\":\"remove\",\"scope\":\"city\"}", knobs) != null,
                "missing dryRun must never write");
            Parse("'action':'city','flags':{'gameChanges':false,'on':true,'frozen':true,'levelUps':false,'gameRemovals':true,'newHouses':false}");
            Parse("'action':'options','options':{'painted':100,'lawns':true,'shopPaving':false}");
            Parse("'action':'city','flags':{'polishAll':true}", false);
            Parse("'action':'city','flags':{'levelUps':1}", false);
            Parse("'action':'options','options':{'painted':0.5}", false);
            Parse("'action':'options','options':{'paths':true,'paths':false}", false);
            Parse("'action':'apply'", false);
            Parse("'action':'remove','scope':'all'", false);
            Parse("'action':'apply','scope':'city','kind':'shop'", false);
            Parse("'action':'apply','scope':'kind','kind':'kind:home'", false);
            Parse("'action':'remove','scope':'kind'", false);
            Parse("'action':'apply','scope':'zone','zone':''", false);
            Parse("'action':'apply','scope':'zone','zone':'EU Homes','look':'zone'", false);
            Parse("'action':'remove','scope':'selection','changes':{'lawns':1}", false);
            Parse("'action':'apply','scope':'area','points':'0,0;10,10;0,10;10,0'", false);
            Parse("'action':'apply','scope':'area','points':[]", false);
            Check(Parse("'action':'apply','scope':'kind','kind':'home'").Mass(0), "kind is a bulk action even with stale zero counts");
            Check(Parse("'action':'remove','scope':'zone','zone':'NA Shops'").Mass(1), "zone may affect aliases");
            Check(Parse("'action':'remove','scope':'city','confirmMass':true").ConfirmMass, "confirmed city change");
            var area = Parse("'action':'apply','scope':'area','points':'0,0;8,0;8,8','changes':{'fill':3}");
            Check(area.Ring.Length == 3 && area.Look == "zone" && !area.Mass(64) && area.Mass(65), "area and batch threshold");
            Parse("'action':'select','look':'houses'");
            Parse("'action':'knobs','look':'houses','changes':{'fill':2}", false);
            Parse("'action':'knobs','look':'houses','theme':'garden','changes':{'lawns':1}");
            Parse("'action':'knobs','look':'houses','changes':{'internal':1}", false);
            Parse("'action':'copy','look':'yard','name':'내 정원'");
            Parse("'action':'rename','look':'a','name':'a|b'", false);
            Parse("'action':'setting','look':'a','setting':'fill','value':'x|off'", false);
            Parse("'action':'delete','look':'a'", false);
            Parse("'action':'delete','look':'a','expectedVersion':0");
            Parse("'action':'color','look':'a','color':'#abc012'");
            Parse("'action':'color','look':'a','color':'#zzzzzz'", false);
            Parse("'action':'brush','brush':'paint','look':'zone','width':300,'pick':'street'");
            Check(PolishInput.Brush("erase", null) == ("paint", "off"), "erasing must remove the look");
            Check(PolishInput.Brush("paint", "zone") == ("paint", "zone"), "restore the zone default");
            Parse("'action':'brush','brush':'paint'", false);
            Parse("'action':'brush','width':3", false);
            Parse("'action':'brush','pick':'x'", false);
            Parse("'action':'lens','on':true,'cityOpen':true,'lensMode':'types'");
            Parse("'action':'lens','lensMode':'arbitrary'", false);
            Parse("'action':'live','on':'false'", false);
            Parse("'action':'mode','mode':'painter'");
            Parse("'action':'mode','mode':'paintEverything'", false);
            Parse("'action':'city','flags':{},'dryRun':false", false);
            Parse("'action':'arbitrary'", false);
            var setting = new PolishSetting { kind = "mix", min = 0, max = 100, options = new[] { "s", "t" } };
            Check(setting.Accepts("15,85") && !setting.Accepts("0,0") && !setting.Accepts("70")
                && !setting.Accepts("-1,50") && !setting.Accepts("NaN,90"), "bounded mix");
            setting.kind = "slider";
            Check(setting.Accepts("0.5") && !setting.Accepts("200") && !setting.Accepts("Infinity"), "bounded slider");
            setting.kind = "choice";
            Check(setting.Accepts("s") && !setting.Accepts("x"), "exact choice");
            return count;
        }
    }
}
