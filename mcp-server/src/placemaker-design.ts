import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const id = z.string().trim().min(1).max(128);
const step = z.string().regex(/^0(?:\/\d{1,3}){0,5}$/);
const kind = z.enum(["recipe", "preset"]);
const seed = z.number().int().min(0).max(4294967295);
const settings = z.record(id, z.union([z.number().finite(), z.string().max(1024), z.boolean(), z.array(id).max(64)]));
const layer = z.object({
  action: z.enum(["add", "configure", "remove", "feature"]), path: step.optional(),
  layer: id.optional(), target: id.optional(), enabled: z.boolean().optional(),
  preset: id.optional(), settings: settings.optional(),
}).strict();
const edit = z.discriminatedUnion("action", [
  z.object({ action: z.literal("move"), path: step, delta: z.union([z.literal(-1), z.literal(1)]) }).strict(),
  z.object({ action: z.literal("unlock"), path: step, control: id }).strict(),
  z.object({ action: z.literal("target"), path: step, target: id }).strict(),
  z.object({ action: z.literal("reset"), path: step }).strict(),
  z.object({ action: z.literal("randomize"), path: step, seed }).strict(),
]);

export function registerPlacemakerDesign(...[server, bridgeJson, json, error]: Parameters<Extension>): RegisteredTool[] {
  const read = server.registerTool("cs2_placemaker_design", {
    title: "List or export Placemaker designs",
    description: "List recipes or presets, or export one ID as portable JSON data. Presets require a generator type. " +
      "The returned data can be imported under a new name without file or clipboard access.",
    inputSchema: {
      action: z.enum(["list", "export"]), kind,
      type: id.optional().describe("Generator ID. Required for presets, optional filter for recipes."),
      id: id.optional().describe("Exact ID to export. Omit for list."),
    },
    annotations: { readOnlyHint: true },
  }, async ({ action, kind, type, id }) => {
    if (kind === "preset" && !type) return error(new Error("Presets require a generator type"));
    if ((action === "export") !== !!id) return error(new Error("Only export requires an ID"));
    const query = new URLSearchParams({ action, kind });
    if (type) query.set("type", type);
    if (id) query.set("id", id);
    try {
      return json(await bridgeJson("/placemaker/design?" + query.toString().replace(/\+/g, "%20")));
    } catch (err) {
      return error(err);
    }
  });

  const save = server.registerTool("cs2_placemaker_save_design", {
    title: "Preview or save a new Placemaker design",
    description: "Save a new named copy from a type or recipe. Apply optional preset, root settings, layers and edits in order. " +
      "Presets capture settings and enabled features, recipes keep the layer tree. Import accepts the data object from export. " +
      "Cleanup removes only unchanged copies created by this bridge in the current game session. No city objects are built.",
    inputSchema: {
      action: z.enum(["save", "import", "cleanup"]), kind,
      name: z.string().trim().min(1).max(60).regex(/^[^\u0000-\u001f<>/\\]+$/).optional(),
      type: id.optional(), recipe: id.optional(), preset: id.optional(), seed: seed.optional(),
      settings: settings.optional(),
      layers: z.array(layer).min(1).max(24).optional().describe("Same private layer edits as cs2_placemaker_project."),
      edits: z.array(edit).min(1).max(24).optional().describe("Additional editor operations. Path 0 is root, 0/0 is the first child."),
      data: z.object({ formatVersion: z.literal(1), root: z.record(z.string(), z.unknown()) }).strict().optional(),
      id: id.optional().describe("For cleanup supply the type and ID returned when saving."),
      dryRun: z.boolean().optional().describe("Defaults to true. Set false to persist a copy or confirm cleanup."),
    },
    annotations: { destructiveHint: true },
  }, async ({ dryRun = true, ...args }) => {
    const { action, name, type, recipe, id, data } = args;
    if (action === "cleanup") {
      if (!type || !id || Object.keys(args).some(k => !["kind", "action", "id", "type"].includes(k))) {
        return error(new Error("Cleanup requires just kind, type and saved ID"));
      }
    } else {
      if (!name || id) return error(new Error("Provide a new name without an ID"));
      if (action === "save" && (!!type === !!recipe || data)) {
        return error(new Error("Save requires one source type or recipe"));
      }
      if (action === "import" && (!data || Object.keys(args).some(k => !["kind", "action", "name", "data"].includes(k)))) {
        return error(new Error("Import requires just kind, name and exported data"));
      }
    }
    try {
      const body = JSON.stringify({ ...args, dryRun });
      if (Buffer.byteLength(body, "utf8") > 1024 * 1024) return error(new Error("Design JSON exceeds 1 MiB"));
      return json(await bridgeJson("/build/placemaker/design", 20_000, body));
    } catch (err) {
      return error(err);
    }
  });
  return [read, save];
}
