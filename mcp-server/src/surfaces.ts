import { z } from "zod";
import type { Extension } from "./extensions.js";

const integer = z.number().int().positive().max(2147483647);
const entity = z.object({ index: integer, version: integer });
type Entity = z.infer<typeof entity>;
const id = ({ index, version }: Entity) => index + ":" + version;
const coordinate = z.number().finite().min(-7168).max(7168);
const prefab = z.string().trim().min(1).describe("Exact unlocked name from cs2_surface_types");
const surface = entity.describe("Current surface ID from cs2_list_surfaces");
const layer = z.enum(["below", "above"]).describe("Rendering order relative to lot and building surfaces");
const dryRun = z.boolean().optional().describe("Validate the native preview and clear it without applying");
const query = z.string().optional().describe("Match part of the surface prefab name");
const replacementId = " A successful change returns a new surface ID. Refresh the list before retrying an uncertain result.";

export const registerSurfaces: Extension = (server, bridgeJson, jsonResult, errorResult) => {
  async function call(path: string, values: Record<string, string | boolean | number | undefined>) {
    const params = new URLSearchParams();
    for (const [key, value] of Object.entries(values)) {
      if (value !== undefined) params.set(key, String(value));
    }
    const encoded = params.toString().replace(/\+/g, "%20");
    try {
      return jsonResult(await bridgeJson(encoded ? path + "?" + encoded : path, 15_000));
    } catch (error) {
      return errorResult(error);
    }
  }

  server.registerTool("cs2_surface_types", {
    title: "List decorative surface types",
    description: "List visible rendered ground materials with their prefab names, unlock state and minimum edge length.",
    inputSchema: { query },
    annotations: { readOnlyHint: true },
  }, async (args) => call("/surfaces/types", args));

  server.registerTool("cs2_list_surfaces", {
    title: "Inspect surface polygons",
    description: "Find standalone and building-owned surfaces by ID, owner, material or distance to polygon bounds. " +
      "Returns surface IDs, layers, ownership, area and edit options. Specify a surface ID or points=true for corners.",
    inputSchema: {
      surface: surface.optional(),
      owner: entity.optional().describe("Direct owner or root building ID"),
      query,
      x: coordinate.optional(),
      z: coordinate.optional(),
      radius: z.number().finite().positive().max(2000).optional().describe("Meters around x,z (default 100)"),
      points: z.boolean().optional(),
      limit: z.number().int().min(1).max(200).optional(),
      offset: z.number().int().min(0).max(2147483647).optional(),
    },
    annotations: { readOnlyHint: true },
  }, async ({ surface, owner, ...args }) => {
    if ((args.x === undefined) !== (args.z === undefined) || (args.radius !== undefined && args.x === undefined))
      return errorResult(new Error("Provide both x and z for a spatial filter"));
    return call("/surfaces/list", { ...args, surface: surface && id(surface), owner: owner && id(owner) });
  });

  server.registerTool("cs2_draw_surface", {
    title: "Draw a decorative surface",
    description: "Draw a terrain-following polygon of 3 to 64 corners in world meters. Supply the boundary in order " +
      "without repeating the first point. Concave shapes are allowed. Edges must not cross. Default layer is below.",
    inputSchema: {
      prefab,
      points: z.array(z.object({ x: coordinate, z: coordinate })).min(3).max(64),
      layer: layer.optional(),
      dryRun,
    },
  }, async ({ points, layer = "below", ...args }) =>
    call("/build/surfaces/draw", { ...args, layer, points: points.map(p => p.x + "," + p.z).join(";") }));

  server.registerTool("cs2_replace_surface", {
    title: "Replace a surface material",
    description: "Swap the material while keeping the polygon and owner. Omit layer to retain it. " +
      "Building-owned surfaces always keep their layer. A building level-up can reset lot surface edits." + replacementId,
    inputSchema: { surface, prefab, layer: layer.optional(), dryRun },
  }, async ({ surface, ...args }) => call("/build/surfaces/replace", { ...args, surface: id(surface) }));

  server.registerTool("cs2_set_surface_layer", {
    title: "Change surface layer",
    description: "Move a standalone surface above or below lot and building materials without changing its shape or material." +
      replacementId,
    inputSchema: { surface, layer, dryRun },
  }, async ({ surface, ...args }) => call("/build/surfaces/layer", { ...args, surface: id(surface) }));
};
