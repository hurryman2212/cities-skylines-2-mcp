import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const id = z.string().min(1).max(80);
const colors = z.array(z.string().regex(/^#[0-9a-fA-F]{6}$/)).max(24).optional();
const floors = z.number().int().min(1).max(4).optional();
const definition = z.object({
  type: id, look: z.string().max(80).optional(), yard: z.string().max(80).optional(),
  ground: z.record(id, id).optional(),
  houses: z.array(z.object({
    style: id, floorsMin: floors, floorsMax: floors, allow: z.record(id, z.array(id)).optional(),
    walls: colors, roofs: colors, doors: colors, trims: colors, garages: colors, accents: colors,
  }).strict()).min(1).max(40),
}).strict();

export function registerPlacemakerPalettes(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const list = server.registerTool("cs2_placemaker_palettes", {
    description: "List house palettes, styles, part choices and ground paints. Pass an ID to export a palette definition.",
    inputSchema: { id: id.optional() }, annotations: { readOnlyHint: true },
  }, async ({ id }) => {
    try {
      return json(await bridgeJson("/placemaker/palettes" + (id ? "?id=" + encodeURIComponent(id) : "")));
    } catch (err) { return error(err); }
  });

  const create = server.registerTool("cs2_placemaker_save_palette", {
    description: "Create a named house palette by copying an ID or importing an edited definition. " +
      "Use its ID in the houses project's palette setting. Cleanup only removes an unchanged palette created " +
      "in this session. This edits the player's library. Defaults to preview.",
    inputSchema: {
      action: z.enum(["copy", "import", "cleanup"]), name: z.string().trim().min(1).max(40).optional(),
      id: id.optional(), definition: definition.optional(), dryRun: z.boolean().optional(),
    }, annotations: { destructiveHint: true },
  }, async ({ action, id, definition, name, dryRun = true }) => {
    if ((action === "import") !== !!definition || (action !== "import") !== !!id ||
        (action !== "cleanup") !== !!name)
      return error(new Error("Copy needs id and name, import needs definition and name, cleanup needs id only"));
    try {
      return json(await bridgeJson("/build/placemaker/palette", 20_000, JSON.stringify({ action, id, definition, name, dryRun })));
    } catch (err) { return error(err); }
  });
  return [list, create];
}
