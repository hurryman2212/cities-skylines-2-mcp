using System;
using System.Globalization;

namespace CS2MCP
{
    // Keep the planar checks independent of the scene so they are testable offline.
    internal static class SurfacePolygon
    {
        internal readonly struct Point
        {
            public readonly float X;
            public readonly float Z;
            internal Point(float x, float z) { X = x; Z = z; }
        }

        private static double Turn(Point a, Point b, Point c)
        {
            return ((double)b.X - a.X) * ((double)c.Z - a.Z)
                 - ((double)b.Z - a.Z) * ((double)c.X - a.X);
        }

        private static bool Crosses(Point a, Point b, Point c, Point d)
        {
            if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X)
                || Math.Max(a.Z, b.Z) < Math.Min(c.Z, d.Z) || Math.Max(c.Z, d.Z) < Math.Min(a.Z, b.Z))
                return false;
            return Turn(a, b, c) * Turn(a, b, d) <= 0 && Turn(c, d, a) * Turn(c, d, b) <= 0;
        }

        private static bool Coordinate(string raw, out float value)
        {
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && Math.Abs(value) <= 7168f;
        }

        // Accept either an open list or one with its first vertex repeated once.
        // The game expects a closed ring on creation only. Store each corner once.
        internal static string Parse(string raw, float minDistance, out Point[] points)
        {
            points = null;
            string[] pairs = (raw ?? "").Split(';');
            if (pairs.Length < 3 || pairs.Length > 65) return "provide 3 to 64 polygon corners";
            var p = new Point[pairs.Length];
            for (int i = 0; i < pairs.Length; i++)
            {
                string[] pair = pairs[i].Split(',');
                if (pair.Length != 2 || !Coordinate(pair[0], out float x) || !Coordinate(pair[1], out float z))
                    return $"corner {i} must be a finite x,z pair inside the map";
                p[i] = new Point(x, z);
            }
            int n = p.Length;
            if (p[0].X == p[n - 1].X && p[0].Z == p[n - 1].Z) Array.Resize(ref p, --n);
            if (n < 3 || n > 64) return "provide 3 to 64 distinct polygon corners";

            double area2 = 0;
            for (int i = 0; i < n; i++)
            {
                Point a = p[i], b = p[(i + 1) % n];
                double dx = b.X - a.X, dz = b.Z - a.Z;
                if (dx * dx + dz * dz < Math.Max(0.0001, minDistance * minDistance))
                    return $"edge {i} is too short (minimum {Math.Max(0.01f, minDistance)} m)";
                Point c = p[(i + 2) % n];
                if (Turn(a, b, c) == 0 && dx * (c.X - b.X) + dz * (c.Z - b.Z) < 0)
                    return $"edge {i} doubles back on itself";
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1) continue;
                    if (Crosses(a, b, p[j], p[(j + 1) % n]))
                        return $"polygon edges {i} and {j} intersect";
                }
                area2 += Turn(p[0], a, b);
            }
            if (Math.Abs(area2) < 0.0001) return "polygon has no area";
            points = p;
            return null;
        }
    }
}
