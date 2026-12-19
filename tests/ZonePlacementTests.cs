using System;
using Game.Zones;
using Unity.Mathematics;

namespace CS2MCP
{
    public static class ZonePlacementTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                checks++;
            }

            // JP Residential Low 2x2 facing -Z. Both layouts have all four
            // correctly zoned samples. Only the second has a road on the front.
            ZoneType jp = new ZoneType { m_Index = 47 };
            var origin = new float3(-1228, 0, -3804);
            ZonePlacement NewLot() => new ZonePlacement(default, new int2(2, 2), origin, quaternion.RotateY(math.PI), jp);
            var full = new ValidArea { m_Area = new int4(0, 2, 0, 2) };
            var block = new Block
            {
                m_Position = origin,
                m_Direction = new float2(0.000004359654f, 1),
                m_Size = new int2(2, 2),
            };
            CellFlags occupied = CellFlags.Visible | CellFlags.Occupied;
            Cell JP(CellFlags flags) => new Cell { m_State = flags, m_Zone = jp };
            var lot = NewLot();
            Check(lot.Cells[0].Position.Equals(new float2(-1232, -3808))
                && lot.Cells[3].Position.Equals(new float2(-1224, -3800)), "rotate sample grid around center");
            lot.CheckBlock(block, full, 4, _ => JP(occupied));
            Check(lot.Matched == 4 && !lot.FrontRoadside && !lot.Valid, "matching zones alone do not qualify");
            lot.CheckBlock(block, full, 4, _ => JP(occupied | CellFlags.Roadside));
            Check(!lot.Valid, "road facing away from the building");
            block.m_Position = new float3(-1224.00012f, 0, -3803.99951f);
            block.m_Direction = new float2(0.00000290643175f, -1);
            Cell Fixed(int i) => JP(i < 2 ? occupied | CellFlags.Roadside : occupied);
            lot.CheckBlock(block, full, 4, Fixed);
            Check(lot.Valid && lot.Matched == 4 && lot.Cells[0].FrontRoadside && lot.Cells[1].FrontRoadside,
                "overlapping corrected block supplies frontage without double-counting");
            lot = NewLot();
            lot.CheckBlock(block, full, 4, Fixed);
            Check(lot.Valid, "corrected layout passes on its own");

            block.m_Position = origin;
            block.m_Direction = new float2(0, -1);
            lot = NewLot();
            lot.CheckBlock(block, full, 4, i => JP(i == 3 ? CellFlags.Visible | CellFlags.Roadside : CellFlags.Visible));
            Check(lot.Matched == 4 && !lot.Valid, "rear row is insufficient");
            lot.CheckBlock(block, full, 4, i => JP(i == 1 ? CellFlags.Visible | CellFlags.Roadside : CellFlags.Visible));
            Check(lot.Valid, "one front road cell is sufficient");
            lot = NewLot();
            lot.CheckBlock(block, new ValidArea { m_Area = new int4(0, 2, 1, 2) }, 4, Fixed);
            Check(lot.Matched == 2 && !lot.FrontRoadside, "invalid-area cells cannot supply a road");
            lot = NewLot();
            lot.CheckBlock(block, full, 4, i => i == 2 ? new Cell { m_State = CellFlags.Visible,
                m_Zone = new ZoneType { m_Index = 46 } } : Fixed(i));
            Check(lot.Matched == 3 && lot.FrontRoadside && !lot.Valid, "one mismatched zone invalidates the lot");
            lot = NewLot();
            lot.CheckBlock(block, full, 4, i => i == 3 ? JP(CellFlags.Occupied) : Fixed(i));
            Check(lot.Matched == 3 && !lot.Valid, "hidden cells cannot supply zoning");
            lot = NewLot();
            block.m_Direction = new float2(0, 1);
            lot.CheckBlock(block, full, 4, _ => JP(CellFlags.Visible | CellFlags.RoadBack));
            Check(lot.Valid, "a reversed block's back road faces this building");
            lot = NewLot();
            block.m_Direction = new float2(1, 0);
            lot.CheckBlock(block, full, 4, _ => JP(CellFlags.Visible | CellFlags.RoadRight));
            Check(!lot.Valid, "a perpendicular block must have the correct side road");
            lot.CheckBlock(block, full, 4, _ => JP(CellFlags.Visible | CellFlags.Shared | CellFlags.RoadLeft));
            Check(lot.Valid, "shared visible cells can provide rotated frontage");
            return checks;
        }
    }
}
