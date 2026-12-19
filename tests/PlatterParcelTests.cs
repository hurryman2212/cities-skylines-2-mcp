using System;
using Game.Zones;
using Unity.Mathematics;
using Filter = CS2MCP.RequestHandlers.PlatterParcelFilter;
using Counts = CS2MCP.RequestHandlers.PlatterZoneCounts;

namespace CS2MCP
{
    public static class PlatterParcelTests
    {
        public static int Run()
        {
            int count = 0;
            void Check(bool ok, string message)
            {
                if (!ok) throw new Exception(message);
                count++;
            }

            var request = new BridgeRequest();
            var filter = new Filter();
            Check(filter.Parse(request) == null && filter.Limit == 50 && filter.Offset == 0
                && filter.Contains(new float2(3000, 500)), "default whole-city query");
            request.Query["parcel"] = "800:4";
            request.Query["road"] = "332:7";
            request.Query["x"] = "-25";
            request.Query["z"] = "0";
            filter = new Filter();
            Check(filter.Parse(request) == null && filter.Parcel.Index == 800 && filter.Parcel.Version == 4
                && filter.Road.Index == 332 && filter.Road.Version == 7, "versioned parcel and road references");
            Check(filter.Contains(new float2(-225, 0)) && !filter.Contains(new float2(-226, 0)), "default radius");
            request.Query["radius"] = "5";
            request.Query["limit"] = "200";
            request.Query["offset"] = "2147483647";
            filter = new Filter();
            Check(filter.Parse(request) == null && filter.Contains(new float2(-22, 4))
                && !filter.Contains(new float2(-21, 4)), "circle includes its boundary");
            request.Query["points"] = "0,0;10,0;10,10";
            Check(new Filter().Parse(request) != null, "reject ambiguous spatial filters");
            request.Query.Clear();
            request.Query["points"] = "0,0;8,0;8,3;3,3;3,8;0,8";
            request.Query["road"] = "12:1";
            filter = new Filter();
            Check(filter.Parse(request) == null && filter.Contains(new float2(1, 6))
                && !filter.Contains(new float2(5, 5)), "concave zone filtered by road");
            Check(filter.Contains(new float2(3, 5)) && filter.Contains(float2.zero), "polygon edge and vertex");
            Check(!filter.Contains(new float2(float.NaN)), "invalid parcel center");
            foreach (var (key, value) in new[]
            {
                ("parcel", "15"), ("parcel", "3:0"), ("road", "-4:1"), ("road", "1:2:3"),
                ("offset", "-1"), ("limit", "0"), ("limit", "201"), ("limit", "1.5"),
                ("x", "12"), ("z", "15"), ("radius", "50"), ("points", "0,0;10,10;0,10;10,0"),
                ("unknown", "test"),
            })
            {
                request.Query.Clear();
                request.Query[key] = value;
                Check(new Filter().Parse(request) != null, "reject " + key + "=" + value);
            }
            foreach (string raw in new[] { "0", "2001", "NaN", "Infinity" })
            {
                request.Query.Clear();
                request.Query["x"] = request.Query["z"] = "0";
                request.Query["radius"] = raw;
                Check(new Filter().Parse(request) != null, "reject radius " + raw);
            }

            // Two columns by two rows inside a three-column, six-row backing block.
            const ushort empty = 123;
            var cells = new Cell[18];
            cells[0] = new Cell { m_Zone = new ZoneType { m_Index = 4 }, m_State = CellFlags.Visible | CellFlags.Occupied };
            cells[1] = new Cell { m_Zone = ZoneType.None, m_State = CellFlags.Visible };
            cells[2] = new Cell { m_Zone = new ZoneType { m_Index = 9 }, m_State = CellFlags.Blocked };
            cells[3] = new Cell { m_Zone = new ZoneType { m_Index = empty }, m_State = CellFlags.Blocked };
            cells[4] = new Cell { m_Zone = new ZoneType { m_Index = 4 }, m_State = CellFlags.Visible | CellFlags.Shared };
            var zones = new Counts();
            zones.Read(new int2(2, 2), new int2(3, 6), cells.Length, empty, i => cells[i]);
            Check(zones.Total == 4 && !zones.Counts.ContainsKey(9), "padding excluded with original row stride");
            Check(zones.Counts[empty] == 2 && zones.Counts[4] == 2, "normalize unzoned flags and preserve mixed zones");
            Check(zones.Occupied == 1 && zones.Blocked == 1 && zones.Visible == 3, "independent cell flags");
            zones = new Counts();
            zones.Read(new int2(2, 2), new int2(3, 6), 2, empty, i => cells[i]);
            Check(zones.Total == 2, "truncated buffers report partial data only");
            zones = new Counts();
            zones.Read(new int2(1, 2), new int2(1, 6), 6, empty, _ => cells[0]);
            Check(zones.Counts.Count == 1 && zones.Total == 2, "smallest Platter lot");
            return count;
        }
    }
}
