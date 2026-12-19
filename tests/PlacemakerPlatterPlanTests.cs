using System;
using Unity.Mathematics;
using static CS2MCP.RequestHandlers;

namespace CS2MCP
{
    public static class PlacemakerPlatterPlanTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool pass, string message)
            {
                if (!pass) throw new Exception(message);
                checks++;
            }

            foreach (string invalid in new[] { null, "", "Parcel 2x2", "ParcelPlaceholder 2x1", "ParcelPlaceholder 9x2",
                "ParcelPlaceholder 1x7", "ParcelPlaceholder 0x2", "ParcelPlaceholder 2x3 extra", "ParcelPlaceholder 2-3" })
                Check(!PmParcelCheck.Size(invalid, out _, out _), "reject invalid lot name or size");
            var center = new float3(1950, 102, -2218);
            const float yaw = 0.7f;
            var front = new float2(math.sin(yaw), math.cos(yaw));
            var side = new float2(front.y, -front.x);
            float3 Point(float x, float z)
            {
                float2 p = center.xz + x * side + z * front;
                return new float3(p.x, 105f + x * 0.05f, p.y);
            }
            for (int w = 1; w <= 8; w++)
            {
                for (int d = 2; d <= 6; d++)
                {
                    Check(PmParcelCheck.Size($"ParcelPlaceholder {w}x{d}", out int width, out int depth)
                        && width == w && depth == d, "Platter 1.7 lot dimensions");
                    float x = w * 4 - 0.5f, z = d * 4 - 0.5f;
                    var ring = new[] { Point(-x, z), Point(x, z), Point(x, -z), Point(-x, -z) };
                    Check(PmParcelCheck.Matches(center, yaw, w, d, ring), "oriented inset on uneven terrain");
                    Check(PmParcelCheck.Matches(center, yaw, w, d, new[] { ring[1], ring[0], ring[3], ring[2] }),
                        "opposite winding keeps the same frontage");
                    Check(!PmParcelCheck.Matches(center, yaw + math.PI, w, d, ring), "opposite facing");
                }
            }
            var quad = new[] { Point(-7.5f, 11.5f), Point(7.5f, 11.5f), Point(7.5f, -11.5f), Point(-7.5f, -11.5f) };
            Check(!PmParcelCheck.Matches(center, yaw, 3, 2, quad), "transposed width/depth");
            Check(!PmParcelCheck.Matches(center + new float3(0, 0, 8), yaw, 2, 3, quad), "shifted zoning");
            Check(!PmParcelCheck.Matches(center, float.NaN, 2, 3, quad), "invalid rotation");
            quad[3] = quad[0];
            Check(!PmParcelCheck.Matches(center, yaw, 2, 3, quad), "missing corner");
            quad[3].y = float.PositiveInfinity;
            Check(!PmParcelCheck.Matches(center, yaw, 2, 3, quad), "invalid height");
            return checks;
        }
    }
}
