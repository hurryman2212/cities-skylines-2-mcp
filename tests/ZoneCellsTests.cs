using System;
using Game.Zones;

namespace CS2MCP
{
    public static class ZoneCellsTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool value, string label)
            {
                if (!value) throw new Exception(label);
                count++;
            }

            // A physical cell can be visible from each road that borders the
            // block. Assignment to a primary block is independent of Roadside.
            var copies = new[]
            {
                CellFlags.Shared | CellFlags.Visible | CellFlags.Occupied | CellFlags.Roadside,
                CellFlags.Shared | CellFlags.Visible | CellFlags.Occupied | CellFlags.RoadRight,
                CellFlags.Visible | CellFlags.Occupied | CellFlags.RoadLeft,
                CellFlags.Shared | CellFlags.Visible | CellFlags.Occupied | CellFlags.RoadBack,
            };
            foreach (var expected in new[] { 12, 16, 8 })
            {
                int seen = 0;
                int copiesPerCell = expected == 8 ? 3 : 4;
                for (int i = 0; i < expected; i++)
                    for (int j = 0; j < copiesPerCell; j++)
                        if (RequestHandlers.IsPrimaryZoneCell(copies[j])) seen++;
                Check(seen == expected, "shared copies multiplied the total");
            }
            Check(RequestHandlers.IsPrimaryZoneCell(CellFlags.Visible), "unpainted visible");
            Check(!RequestHandlers.IsPrimaryZoneCell(CellFlags.None), "hidden");
            Check(!RequestHandlers.IsPrimaryZoneCell(CellFlags.Blocked | CellFlags.Occupied), "hidden occupied");
            Check(!RequestHandlers.IsPrimaryZoneCell(CellFlags.Shared | CellFlags.Visible), "shared visible");
            return count;
        }
    }
}
