import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const id = z.string().min(1).max(64).regex(/^[\p{L}\p{Nd}_-]+$/u);
const name = z.string().trim().min(1).max(48).regex(/^[^<>:/\\\x00-\x1f\x7f]+$/);
const scalar = z.union([z.string().max(160), z.number().finite(), z.boolean()]);
const foliage = z.object({
  a: z.string().min(1).max(160), d: z.number().min(0.1).max(100), c: z.number().int().min(0).max(100),
}).strict();
const values = z.record(id, z.union([scalar, z.array(foliage).max(6)]));
const layers = z.array(z.object({
  kind: id, visible: z.boolean().optional(), values: z.record(id, scalar),
}).strict()).min(1).max(8);
const definition = z.object({
  format: z.union([z.literal(1), z.literal(3)]), kind: id, name,
  seed: z.number().int().min(-2147483648).max(2147483647), values, layers: layers.optional(),
}).strict();

export function registerPlacemakerMaterials(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const inspect = server.registerTool("cs2_placemaker_material", {
    title: "Read Studio material definitions and controls",
    description: "Omit inputs to discover paint kinds and decal layers. Pass kind or layer to get the native controls, " +
      "or id from cs2_placemaker_materials to export a portable definition, version and editability. " +
      "Blend definitions reference paint IDs. Use kind=picture or layer=picture for controls on imported images.",
    inputSchema: { id: id.optional(), kind: id.optional(), layer: id.optional() },
    annotations: { readOnlyHint: true },
  }, async args => {
    const query = new URLSearchParams();
    for (const [key, value] of Object.entries(args)) if (value !== undefined) query.set(key, value);
    if (query.size > 1) return error(new Error("Choose one of id, kind or layer"));
    try {
      return json(await bridgeJson("/placemaker/material" + (query.size ? "?" + query.toString().replace(/\+/g, "%20") : "")));
    } catch (err) { return error(err); }
  });

  const edit = server.registerTool("cs2_placemaker_edit_material", {
    title: "Create or edit a custom Studio material",
    description: "Create with kind and name, clone by id, or import a definition from cs2_placemaker_material. " +
      "For image paint use kind=picture with values.image from cs2_placemaker_images. For image decals use " +
      "kind=decal with layers containing {kind:'picture',values:{image:'ID'}}. Portable definitions reference " +
      "separately imported images. Edit custom materials only with id and expectedVersion. Layers replace the " +
      "entire decal layer list. Cleanup removes only unused materials created in this session, with matching version. " +
      "Library changes can affect other cities. Preview first. Keep an exported copy of custom decals for reuse after restarts.",
    inputSchema: {
      action: z.enum(["create", "clone", "edit", "import", "cleanup"]),
      id: id.optional(), kind: id.optional(), name: name.optional(), values: values.optional(),
      layers: layers.optional(), definition: definition.optional(),
      expectedVersion: z.number().int().nonnegative().max(2147483647).optional(),
      dryRun: z.boolean().optional().describe("Defaults to true. Use false to change the library."),
    },
    annotations: { destructiveHint: true },
  }, async ({ dryRun = true, ...args }) => {
    const { action, id, expectedVersion, kind, name, layers, values, definition } = args;
    const byId = action === "clone" || action === "edit" || action === "cleanup";
    const versioned = action === "edit" || action === "cleanup";
    if (byId !== !!id || versioned !== (expectedVersion !== undefined) || (action === "create") !== !!kind ||
      (action === "import") !== !!definition || (action === "create" && !name) ||
      ((action === "import" || action === "cleanup") && (name || layers || values)) ||
      (action === "edit" && !name && !layers && !values))
      return error(new Error("Check required fields for the selected material action"));
    try {
      return json(await bridgeJson("/build/placemaker/material", 20_000, JSON.stringify({ ...args, dryRun })));
    } catch (err) { return error(err); }
  });
  return [inspect, edit];
}
