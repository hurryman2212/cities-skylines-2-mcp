import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import type { Extension } from "./extensions.js";
import { z } from "zod";

const ref = z.string().regex(/^[1-9]\d{0,9}:[1-9]\d{0,9}$/);
const coord = z.number().finite().min(-7168).max(7168);
const polygon = z.array(z.object({ x: coord, z: coord })).min(3).max(64);
const width = z.number().int().min(1).max(8);
const depth = z.number().int().min(2).max(6);
const roadWidth = z.number().min(0).max(40);
const zone = z.string().trim().min(1).max(128);
const dryRun = z.boolean().optional().describe("Defaults to true. Set false to submit a reviewed placement.");
const outline = (points?: z.infer<typeof polygon>) => points?.map(p => p.x + "," + p.z).join(";");
const slot = z.object({
  zone: z.enum(["commercialLow", "commercialHigh", "mixed", "residentialLow", "residentialRow",
    "residentialMedium", "residentialHigh", "lowRent", "officeLow", "officeHigh", "industrial"]).optional(),
  zoneAsset: zone.optional().describe("An exact zone asset ID, including an installed region pack."),
  share: z.number().min(0).max(100).describe("Share of street frontage in percent for this zone."),
  widthMin: width.optional(), widthMax: width.optional(), depthMin: depth.optional(), depthMax: depth.optional(),
  roadMin: roadWidth.optional(), roadMax: roadWidth.optional(),
}).strict();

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

  const lots = server.registerTool("cs2_platter_lots", {
    description: "Use Placemaker to fit Platter lots along roads inside a polygon. Review the planned parcel sizes " +
      "and zoning before building. Poll cs2_placemaker_job, then check actual cells with cs2_platter_parcels. " +
      "The lots may remain after group removal.",
    inputSchema: {
      points: polygon, seed: z.number().int().min(0).max(4294967295).optional(),
      preset: z.enum(["standard", "rows", "spaced", "mainStreet"]).optional(),
      zones: z.array(slot).min(1).max(3).optional().describe("Replace the preset mix. Each slot uses zone or zoneAsset. " +
        "Widths and depths are in cells. Road limits are metres, with 40 as an unrestricted maximum."),
      pattern: z.enum(["random", "clumps", "even"]).optional(), grain: z.number().int().min(1).max(12).optional(),
      depth: z.enum(["deep", "mixed", "shallow"]).optional(), gap: z.number().min(0).max(24).optional(),
      setback: z.number().min(0).max(3).optional(), fillGaps: z.boolean().optional(),
      bend: z.number().min(0.5).max(4).optional(), corners: z.enum(["bigRoad", "longSide", "curve", "none"]).optional(),
      junctionClear: roadWidth.optional(), maxSlope: z.number().min(0).max(40).optional(),
      allowChanges: z.boolean().optional().describe("Explicitly allow clearing, terrain adjustments and changes to zoning."),
      dryRun,
    },
  }, ({ points, seed, preset, zones, allowChanges, dryRun = true, ...controls }) => {
    const settings: Record<string, unknown> = { ...controls };
    if (zones) {
      if (!zones.some(s => s.share > 0)) return error(new Error("At least one share must be positive"));
      for (const [i, suffix] of ["A", "B", "C"].entries()) {
        const entry = zones[i];
        if (!entry) { settings["share" + suffix] = 0; continue; }
        if (!!entry.zone === !!entry.zoneAsset) return error(new Error("Choose zone or zoneAsset in each slot"));
        for (const [min, max] of [[entry.widthMin, entry.widthMax], [entry.depthMin, entry.depthMax],
          [entry.roadMin, entry.roadMax]]) {
          if (min !== undefined && max !== undefined && min > max) return error(new Error("Minimum exceeds maximum in slot " + suffix));
        }
        for (const [key, value] of Object.entries(entry)) settings[key + suffix] = value;
      }
    }
    return call("/build/placemaker/project", {
      recipe: "platter", points: outline(points), seed, preset, settings, allowChanges, dryRun,
    });
  });
  return { native, lots };
}
