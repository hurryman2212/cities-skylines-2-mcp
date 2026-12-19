using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private object PlacemakerTool(Assembly mod) =>
            World.GetExistingSystemManaged(mod.GetType("Placemaker.Game.Tool.PlacemakerToolSystem", true));

        private object PlacemakerRecipeStore(Assembly mod)
        {
            object tool = PlacemakerTool(mod);
            object store = tool.GetType().GetProperty("Recipes").GetValue(tool);
            // Placemaker loads recipes lazily when its panel first opens.
            if (store?.GetType().GetProperty("Entries").GetValue(store) is ICollection list && list.Count == 0)
                store.GetType().GetMethod("Reload", Type.EmptyTypes).Invoke(store, null);
            return store;
        }

        private BridgeResponse PlacemakerRecipes(BridgeRequest request, Assembly mod)
        {
            object store = PlacemakerRecipeStore(mod);
            if (store == null) return BridgeResponse.Error(409, "Placemaker recipes are loading");
            var entries = (IEnumerable)store.GetType().GetProperty("Entries").GetValue(store);
            var recipes = new List<object>();
            bool platter = CanUsePlatter(mod);
            request.Query.TryGetValue("recipe", out string id);
            foreach (object entry in entries)
            {
                object recipe = entry.GetType().GetField("Recipe").GetValue(entry);
                Type type = recipe.GetType();
                string key = (string)type.GetField("Id").GetValue(recipe);
                object root = type.GetField("Root").GetValue(recipe);
                if (!platter && PmNeedsPlatter(root)) continue;
                if (id != null)
                {
                    if (key != id) continue;
                    object json = mod.GetType("Placemaker.Core.Tool.RecipeJson", true)
                        .GetMethod("Write", new[] { type, typeof(string), typeof(int?) })
                        .Invoke(null, new[] { recipe, null, null });
                    return BridgeResponse.Json(JObject.Parse(json.ToString()));
                }
                recipes.Add(new
                {
                    id = key,
                    name = type.GetField("Name").GetValue(recipe),
                    type = root.GetType().GetField("Layer").GetValue(root),
                    custom = entry.GetType().GetField("Custom").GetValue(entry),
                });
            }
            if (id != null) return BridgeResponse.Error(404, "unknown Placemaker recipe");
            return BridgeResponse.Json(new { count = recipes.Count, recipes });
        }

        private static BridgeResponse PlacemakerAssets(BridgeRequest request, Assembly mod)
        {
            object assets = mod.GetType("Placemaker.Game.Services", true).GetField("Assets").GetValue(null);
            MethodInfo items = mod.GetType("Placemaker.Game.IAssetCatalog", true).GetMethod("Items");
            if (!request.Query.TryGetValue("category", out string category))
            {
                var categories = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (var field in mod.GetType("Placemaker.Core.AssetCategories", true)
                    .GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    if (field.IsLiteral && field.GetValue(null) is string key &&
                        items.Invoke(assets, new object[] { key }) is ICollection list && list.Count > 0)
                        categories[key] = list.Count;
                }
                return BridgeResponse.Json(new { count = categories.Count, categories });
            }

            int limit = 50, offset = 0;
            if ((request.Query.ContainsKey("limit") && !request.TryGetInt("limit", out limit))
                || (request.Query.ContainsKey("offset") && !request.TryGetInt("offset", out offset))
                || limit < 1 || limit > 200 || offset < 0)
                return BridgeResponse.Error(400, "expected limit 1..200 and non-negative offset");
            request.Query.TryGetValue("query", out string query);
            var matches = new List<object>();
            int total = 0;
            foreach (object item in (IEnumerable)items.Invoke(assets, new object[] { category }))
            {
                Type type = item.GetType();
                string id = (string)type.GetField("Id").GetValue(item);
                string name = (string)type.GetField("DisplayName").GetValue(item);
                if (!string.IsNullOrEmpty(query) && id.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && (name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (total++ < offset || matches.Count == limit) continue;
                matches.Add(new { id, name, tags = type.GetField("Tags").GetValue(item) });
            }
            return BridgeResponse.Json(new { category, total, offset, items = matches });
        }
    }
}
