using System;
using System.Collections;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        private Action EditorRoads(EditorInput input, Assembly mod, object tool)
        {
            if (!(bool)PmProjectApi.Read(tool, "PickLand") || PmProjectApi.Text(tool, "Stage") != "Area" ||
                PmProjectApi.Read(tool, "MovingExit") != null || (int)PmProjectApi.Read(tool, "EditingGroup") != 0)
                throw new InvalidOperationException("select an intersection design in the Area stage and finish any exit drag first");
            if (!(input.Take("picks") is JArray picks)) throw new ArgumentException("expected a road picks array");
            if (((IList)PmProjectApi.Read(tool, "Picks")).Count != 0) input.RequireConfirmation();

            // Resolve live roads against the editor's actual settings. No
            // network build is submitted by a selection operation.
            var request = new BridgeRequest();
            request.Query["picks"] = picks.ToString(Formatting.None);
            object recipe = PmProjectApi.Read(tool, "CurrentRecipe");
            object shape = Activator.CreateInstance(PmProjectApi.TypeOf(mod, "Core.AreaShape"));
            string problem = PlacemakerIntersection(request, mod, recipe, shape);
            if (problem != null) throw new ArgumentException(problem);
            return PmPickCommit(tool, (IList)PmProjectApi.Read(shape, "Picks"), picks.Count);
        }

        internal static Action PmPickCommit(object tool, IList draft, int count)
        {
            // The public Intersection switch only edits existing legs. Match the
            // game's UpdatePicks click path and commit the complete selection as
            // one undo step. Generated exits are rebuilt from these real clicks.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = tool.GetType();
            var field = type.GetField("_picks", flags);
            var changed = type.GetMethod("PicksChanged", flags, null, Type.EmptyTypes, null);
            var commit = type.GetMethod("Commit", flags, null, new[] { typeof(string), typeof(string), typeof(object[]) }, null);
            if (field == null || field.IsInitOnly || field.FieldType != draft?.GetType() || changed == null || commit == null)
                throw new InvalidOperationException("this Placemaker version does not support importing editor road picks");
            var clicks = (IList)Activator.CreateInstance(field.FieldType);
            foreach (var road in draft)
                if (!(bool)PmProjectApi.Read(road, "Ground")) clicks.Add(road);
            if (clicks.Count != count || count < 1 || count > 6)
                throw new InvalidOperationException("resolved intersection changed the requested road selection");

            return () =>
            {
                field.SetValue(tool, clicks);
                changed.Invoke(tool, null);
                commit.Invoke(tool, new object[] { "Placemaker.Intersection.Undo.Pick", null, Array.Empty<object>() });
            };
        }
    }
}
