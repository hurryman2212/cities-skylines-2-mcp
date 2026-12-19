import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import type { Extension } from "./extensions.js";
import { z } from "zod";

const ref = z.string().regex(/^[1-9]\d{0,9}:[1-9]\d{0,9}$/);
const coord = z.number().finite().min(-7168).max(7168);
const polygon = z.array(z.object({ x: coord, z: coord })).min(3).max(64);
const width = z.number().int().min(1).max(8);
const depth = z.number().int().min(2).max(6);
const zone = z.string().trim().min(1).max(128);
const dryRun = z.boolean().optional().describe("Defaults to true. Set false to submit a reviewed placement.");
const outline = (points?: z.infer<typeof polygon>) => points?.map(p => p.x + "," + p.z).join(";");
type BridgeCall = (path: string, args?: Record<string, unknown>) => Promise<CallToolResult>;

export function registerPlatter(server: Parameters<Extension>[0], call: BridgeCall, error: Parameters<Extension>[3]) {
  const native: RegisteredTool[] = [];
  native.push(server.registerTool("cs2_platter_parcels", {
    description: "Inspect Platter parcels and actual zone cells, size, road and building associations. " +
      "Filter by parcel or road index:version, a radius around x,z, or a polygon containing parcel centers.",
    inputSchema: {
      parcel: ref.optional(), road: ref.optional(), x: coord.optional(), z: coord.optional(),
      radius: z.number().min(1).max(2000).optional(), points: polygon.optional(),
      offset: z.number().int().nonnegative().optional(), limit: z.number().int().min(1).max(200).optional(),
    }, annotations: { readOnlyHint: true },
  }, ({ points, ...args }) => {
    if ((args.x === undefined) !== (args.z === undefined) || (args.radius !== undefined && args.x === undefined)
        || (points && args.x !== undefined)) return error(new Error("Provide either points or an x,z center with optional radius"));
    return call("/platter/parcels", { ...args, points: outline(points) });
  }));

  native.push(server.registerTool("cs2_platter_sizes", {
    description: "List Platter parcel widths and depths in cells and the current pre-zone selection. " +
      "Pass a zone name to check compatible building counts for each size.",
    inputSchema: { zone: zone.optional() }, annotations: { readOnlyHint: true },
  }, args => call("/platter/sizes", args)));

  native.push(server.registerTool("cs2_platter_place", {
    description: "Place a single Platter parcel at world coordinates with a rotation in degrees. Width and depth " +
      "are in cells. The optional zone must match Platter's current pre-zone. Verify the result with cs2_platter_parcels.",
    inputSchema: { x: coord, z: coord, width, depth, rotation: z.number().finite().optional(), zone: zone.optional(), dryRun },
  }, ({ dryRun = true, ...args }) => call("/build/platter/place", { ...args, dryRun })));

  native.push(server.registerTool("cs2_platter_edit", {
    description: "Change one empty parcel's zone or remove the parcel. Use a current parcel ID from cs2_platter_parcels. " +
      "Set zone to None to clear zoning and keep the parcel. Refuses occupied parcels.",
    inputSchema: { action: z.enum(["zone", "remove"]), parcel: ref, zone: zone.optional(), dryRun },
    annotations: { destructiveHint: true },
  }, ({ dryRun = true, ...args }) => {
    if ((args.action === "zone") !== !!args.zone) return error(new Error("Only zone requires a zone name"));
    return call("/build/platter/edit", { ...args, dryRun });
  }));
  return { native };
}
