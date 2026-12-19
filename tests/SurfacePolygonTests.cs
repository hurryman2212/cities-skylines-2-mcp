using System;
using Game.Areas;
using Game.Tools;
using Unity.Entities;

namespace CS2MCP
{
    public static class SurfacePolygonTests
    {
        public static int Run()
        {
            int checks = 0;
            Action<bool, string> check = (condition, message) =>
            {
                if (!condition) throw new Exception(message);
                checks++;
            };

            SurfacePolygon.Point[] p;
            check(SurfacePolygon.Parse("-2.5,0;10,0;10,10;4,4;0,10", 1f, out p) == null
                && p.Length == 5 && p[0].X == -2.5f && p[3].Z == 4, "concave polygon keeps ordered coordinates");
            check(SurfacePolygon.Parse("0,0;0,10;10,10;10,0;0,0", 1f, out p) == null && p.Length == 4,
                "normalize one repeated closing point");
            check(SurfacePolygon.Parse("0,0;3,0;0,3", 3f, out p) == null, "minimum edge inclusive");
            check(SurfacePolygon.Parse("0,0;3,0;0,2", 3f, out p) != null, "validate closing edge");
            check(SurfacePolygon.Parse("0,0;3,0;0,0", 1f, out p) != null, "need three distinct points");
            check(SurfacePolygon.Parse("0,0;10,10;0,10;10,0", 1f, out p) != null, "self-intersection");
            check(SurfacePolygon.Parse("0,0;10,0;10,10;5,0;0,10", 1f, out p) != null, "non-adjacent contact");
            check(SurfacePolygon.Parse("0,0;10,0;5,0;5,10", 1f, out p) != null, "adjacent overlap");
            check(SurfacePolygon.Parse("0,0;10,0;10,0;0,10", 0f, out p) != null, "zero-length edge");
            check(SurfacePolygon.Parse("0,0;10,0;20,0", 1f, out p) != null, "zero area");
            check(SurfacePolygon.Parse("0,0;NaN,0;10,10", 1f, out p) != null, "non-finite coordinate");
            check(SurfacePolygon.Parse("0,0;10,0;7169,10", 1f, out p) != null, "out-of-map coordinate");
            check(SurfacePolygon.Parse("0,0;4,0;2,2,2", 1f, out p) != null, "malformed point");
            check(SurfacePolygon.Parse(new string(';', 65), 1f, out p) != null, "bound polygon size");

            var material = new Entity { Index = 42, Version = 3 };
            var surface = new Entity { Index = 10, Version = 2 };
            var building = new Entity { Index = 12, Version = 6 };
            var plan = new SurfacePlan { Action = SurfaceAction.Draw, Prefab = material };
            check(plan.Definition.m_Flags == 0 && plan.Definition.m_Original == Entity.Null
                && plan.Definition.m_Owner == Entity.Null && plan.Definition.m_Prefab == material, "standalone draw");
            check(plan.SelectLayer(null) == null && plan.Layer == SurfaceLayer.Below, "default display layer");
            check(plan.SelectLayer("above") == null && plan.Layer == SurfaceLayer.Above, "above lot surfaces");
            plan.Action = SurfaceAction.Layer;
            plan.Original = surface;
            check(plan.SelectLayer(null) != null && plan.SelectLayer("none") != null, "explicit layer required");
            check(plan.SelectLayer("below") == null && plan.Layer == SurfaceLayer.Below
                && plan.Definition.m_Flags == CreationFlags.Replace && plan.Definition.m_Original == surface
                && plan.Definition.m_Prefab == material, "layer update keeps the material");
            plan.Action = SurfaceAction.Replace;
            plan.Owner = building;
            plan.Layer = SurfaceLayer.None;
            check(plan.Definition.m_Owner == building && plan.Definition.m_Original == surface
                && plan.Definition.m_Flags == CreationFlags.Replace, "replace retains owner and target");
            check(plan.SelectLayer(null) == null && plan.Layer == SurfaceLayer.None, "preserve attached layer");
            check(plan.SelectLayer("above") != null && plan.Layer == SurfaceLayer.None,
                "refuse layer edits on building-owned surfaces");
            return checks;
        }
    }
}
