using System;
using Game.Zones;
using Unity.Mathematics;
using Input = CS2MCP.RequestHandlers.PlatterEditInput;
using Mask = CS2MCP.BridgeToolSystem.ZoneBlockChanges;

namespace CS2MCP
{
    public static class PlatterEditTests
    {
        public static int Run()
        {
            int checks = 0;
            void Check(bool ok, string text)
            {
                if (!ok) throw new Exception(text);
                checks++;
            }
            var request = new BridgeRequest { Method = "POST", Path = "/build/platter/edit" };
            var args = request.Query;
            bool Valid() => new Input().Parse(request) == null;
            args["action"] = "remove";
            Check(!Valid(), "cannot remove without an ID");
            foreach (string value in new[] { "2", "0:3", "5:0", "-2:3", "5:4;6:7" })
            {
                args["parcel"] = value;
                Check(!Valid(), "require one exact parcel ID");
            }
            args["parcel"] = "6:7";
            var input = new Input();
            Check(input.Parse(request) == null && input.Remove && input.DryRun && input.Parcel.Version == 7,
                "default is a preview");
            args["dryRun"] = "yes";
            Check(!Valid(), "malformed dry run");
            args["dryRun"] = "false";
            args["zone"] = "None";
            Check(!Valid(), "remove with zone");
            args["action"] = "zone";
            input = new Input();
            Check(input.Parse(request) == null && !input.Remove && !input.DryRun && input.Zone == "PlatterUnzoned",
                "explicitly clear a parcel to the mod's unzoned type");
            args["force"] = "true";
            Check(!Valid(), "no lock override");
            args.Remove("force");
            request.Method = "GET";
            Check(!Valid(), "no mutation using GET");
            request.Method = "POST";
            args.Remove("zone");
            Check(!Valid(), "zone requires an exact name");
            args["action"] = "deleteAll";
            Check(!Valid(), "unknown action");

            ZoneType target = new ZoneType { m_Index = 14 };
            var size = new int2(3, 4);
            var block = new int2(3, 6);
            var valid = new int4(0, 3, 0, 4);
            var cells = new Cell[18];
            for (int i = 0; i < cells.Length; i++)
                cells[i] = new Cell { m_Zone = ZoneType.None, m_State = i < 12 ? CellFlags.Visible : CellFlags.Blocked };
            var mask = new Mask();
            bool Read() => RequestHandlers.PlatterEditMask(size, block, valid, cells.Length, i => cells[i], target, mask);
            Check(Read() && mask.Cells.Count == 12 && !mask.Cells.ContainsKey(12), "exclude all padded rows");
            foreach (var pair in mask.Cells) cells[pair.Key].m_Zone = pair.Value;
            mask = new Mask();
            Check(Read() && mask.Cells.Count == 0, "readback and repeated calls detect no change");
            cells[0].m_Zone = ZoneType.None;
            foreach (var flag in new[] { CellFlags.Occupied, CellFlags.Overridden, CellFlags.Blocked,
                CellFlags.Shared, CellFlags.Updating, CellFlags.Selected })
            {
                cells[11].m_State = CellFlags.Visible | flag;
                Check(!Read() && mask.Cells.Count == 0, "no partial mask on " + flag);
            }
            cells[11].m_State = CellFlags.None;
            Check(!Read(), "invisible cell");
            cells[11].m_State = CellFlags.Visible;
            valid.y = 2;
            Check(!Read(), "incomplete lot");
            valid.y = 3;
            Check(!RequestHandlers.PlatterEditMask(size, block, valid, 17, i => cells[i], target, mask), "truncated block");
            Check(Read() && mask.Cells.Count == 1 && mask.Cells[0].Equals(target), "one changed cell");
            return checks;
        }
    }
}
