using System;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public static class PlacemakerPaletteTests
    {
        public static int Run()
        {
            int count = 0;
            var catalog = JObject.Parse(@"{
                'styles':['us-ranch'], 'palettes':[{'type':'houses','look':'brick'}],
                'choices':{'porch':['yes','no']}, 'yards':[{'id':'yard1'}],
                'groundParts':['lawn','pool'], 'groundPaints':['starter-grass-lawn','starter-tiles-poolwater']
            }");
            var valid = JObject.Parse(@"{
                'type':'houses','look':'brick','yard':'yard1',
                'ground':{'lawn':'starter-grass-lawn','pool':'starter-tiles-poolwater'},
                'houses':[{'style':'us-ranch','floorsMin':1,'floorsMax':2,'doors':['#1324ef'],
                    'allow':{'porch':['yes','no']}}]
            }");
            void Check(Action<JObject> change, bool expected = false)
            {
                var copy = (JObject)valid.DeepClone();
                change(copy);
                string issue = RequestHandlers.PmPaletteValidate(copy, catalog);
                if ((issue == null) != expected) throw new Exception($"Palette check {count} failed: {issue}");
                count++;
            }
            Check(p => { }, true);
            Check(p => p["id"] = "my-1");
            Check(p => p["type"] = "bad");
            Check(p => p["yard"] = "bad");
            Check(p => p["ground"]["lawn"] = "invalid");
            Check(p => p["ground"]["lake"] = "starter-grass-lawn");
            Check(p => p["houses"][0]["floorsMin"] = 3);
            Check(p => p["houses"][0]["floorsMax"] = 5);
            Check(p => p["houses"][0]["style"] = "not-a-style");
            Check(p => p["houses"][0]["doors"] = new JArray("red"));
            Check(p => p["houses"][0]["allow"]["porch"] = new JArray("maybe"));
            Check(p => p["houses"] = new JArray());
            Check(p => p["houses"] = "not an array");
            return count;
        }
    }
}
