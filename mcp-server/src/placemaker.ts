import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const coord = z.number().finite().min(-7168).max(7168);
const polygon = z.array(z.object({ x: coord, z: coord })).min(3).max(64)
  .describe("Polygon in world metres, without repeating the first corner.");
const ref = z.string().regex(/^[1-9]\d{0,9}:[1-9]\d{0,9}$/);
const lots = z.array(ref).min(1).max(64).describe("Building IDs as index:version, including the current version.");
const id = z.string().trim().min(1).max(128);
const group = z.number().int().positive().max(2147483647);
const seed = z.number().int().min(0).max(4294967295);
const settings = z.record(id, z.union([z.number().finite(), z.string().max(1024), z.boolean(), z.array(id).max(64)]));
const dryRun = z.boolean().optional().describe("Defaults to true. Set false to submit after reviewing the preview.");
const page = { offset: z.number().int().min(0).optional(), limit: z.number().int().min(1).max(200).optional() };
const outline = (points?: z.infer<typeof polygon>) => points?.map(p => p.x + "," + p.z).join(";");

export function registerPlacemaker(...[server, bridgeJson, json, error]: Parameters<Extension>) {
  const tools: RegisteredTool[] = [];
  async function call(route: string, args: Record<string, unknown> = {}) {
    const params = new URLSearchParams();
    for (const [key, value] of Object.entries(args)) {
      if (value !== undefined) params.set(key, typeof value === "object" ? JSON.stringify(value) : String(value));
    }
    const query = params.size ? "?" + params.toString().replace(/\+/g, "%20") : "";
    try {
      return json(await bridgeJson(route + query, 20_000));
    } catch (err) {
      return error(err);
    }
  }

  const read = { readOnlyHint: true };
  tools.push(server.registerTool("cs2_placemaker_assets", {
    description: "List Placemaker asset categories and counts. Supply a category to search its available IDs and tags.",
    inputSchema: { category: id.optional(), query: id.optional(), ...page }, annotations: read,
  }, args => call("/placemaker/assets", args)));

  tools.push(server.registerTool("cs2_placemaker_recipes", {
    description: "List installed Placemaker recipes or get the settings and layer tree of one recipe.",
    inputSchema: { recipe: id.optional() }, annotations: read,
  }, args => call("/placemaker/recipes", args)));

  tools.push(server.registerTool("cs2_placemaker_lots", {
    description: "Inspect Outgrow status and looks. Optionally inspect lots by exact IDs or polygon. " +
      "Check planned, garden area, paving and objects after a stamp. Paused means hidden in this city.",
    inputSchema: { lots: lots.optional(), points: polygon.optional(),
      controls: z.boolean().optional().describe("Include supported Outgrow override IDs, ranges and choices.") }, annotations: read,
  }, ({ lots, points, controls }) => {
    if (lots && points) return error(new Error("Use lots or points separately"));
    return call("/placemaker/outgrow", { lots: lots?.join(","), points: outline(points), controls });
  }));

  tools.push(server.registerTool("cs2_placemaker_outgrow", {
    description: "Apply or remove Placemaker Outgrow on explicit lots. Apply replaces the previous look and overrides. " +
      "Enable or disable changes city-wide visibility. autoOn and autoOff control Outgrow for new buildings. " +
      "Poll cs2_placemaker_lots after submission.",
    inputSchema: {
      action: z.enum(["apply", "remove", "enable", "disable", "autoOn", "autoOff"]), lots: lots.optional(), dryRun,
      look: id.optional().describe("Look ID from cs2_placemaker_lots, or zone for the zone default."),
      changes: z.record(id, z.number().finite()).optional().describe(
        "Per-lot overrides from cs2_placemaker_lots with controls=true."),
    },
  }, ({ lots, dryRun = true, ...args }) => {
    const stamp = args.action === "apply" || args.action === "remove";
    if (stamp !== !!lots || (args.action !== "apply" && (args.look || args.changes)))
      return error(new Error("Only apply/remove accept and require lots. Only apply accepts look and changes."));
    return call("/build/placemaker/outgrow", { ...args, lots: lots?.join(","), dryRun });
  }));

  tools.push(server.registerTool("cs2_placemaker_materials", {
    description: "List Placemaker Studio paints, blends and decals. Check which undo/redo stamp is current.",
    inputSchema: {
      category: z.enum(["paint", "blend", "decal", "all"]).optional(), query: id.optional(),
      offset: page.offset, limit: z.number().int().min(1).max(100).optional(),
    }, annotations: read,
  }, args => call("/placemaker/studio", args)));

  tools.push(server.registerTool("cs2_placemaker_studio", {
    description: "Use Placemaker Studio. Supply paint and points for a polygon or brush stroke. Erase only the specified " +
      "paint along a stroke. Ground span up to 512 m. For roads select exact segment IDs and a plain paint. " +
      "For decals supply decal, x and z. Undo/redo require " +
      "the current corresponding stamp from cs2_placemaker_materials. Decal Maker has separate undoDecal and " +
      "redoDecal actions with makerUndoStamp and makerRedoStamp.",
    inputSchema: {
      action: z.enum(["polygon", "stroke", "erase", "road", "eraseRoad", "decal", "undo", "redo", "undoDecal", "redoDecal"]),
      paint: id.optional(), points: z.array(z.object({ x: coord, z: coord })).min(1).max(64).optional(),
      size: z.number().min(1).max(100).optional(),
      shape: z.enum(["round", "square", "noise", "splatter", "streaks"]).optional(),
      angle: z.number().finite().optional(), softness: z.number().min(0).max(1).optional(),
      strength: z.number().min(0.01).max(1).optional(),
      roads: z.array(ref).min(1).max(32).optional(), part: z.enum(["roadway", "sidewalks"]).optional(),
      decal: id.optional(), x: coord.optional(), z: coord.optional(), rotation: z.number().finite().optional(),
      scale: z.number().min(0.05).max(20).optional(), stamp: z.number().int().positive().optional(), dryRun,
    },
  }, ({ points, roads, dryRun = true, ...args }) => call("/build/placemaker/studio",
    { ...args, points: outline(points), roads: roads?.join(","), dryRun })));


  // The C# gate is authoritative. Keep discovery in sync even when a city is
  // loaded or the game restarts during a long-lived MCP session.
  for (const tool of tools) tool.enabled = false;
  let pending: Promise<boolean> | undefined;
  async function check(inGame: boolean) {
    const status = inGame
      ? await bridgeJson("/placemaker/status", 1200).catch(() => null) as { active?: boolean } | null
      : null;
    const enabled = status?.active === true;
    if (tools[0].enabled !== enabled) {
      for (const tool of tools) tool.enabled = enabled;
      server.sendToolListChanged();
    }
    return enabled;
  }
  return (inGame = true) => pending ??= check(inGame).finally(() => { pending = undefined; });
}
