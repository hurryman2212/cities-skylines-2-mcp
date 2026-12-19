import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const action = z.enum(["backup", "importEverything", "exportStudio", "restoreShippedPaints", "resetBrushRules", "resetKeys",
  "resetDefaults", "resetStudioPaints", "removeEverything"]);
const flags = {
  dryRun: z.boolean().optional().describe("Defaults to true. Preview before applying."),
  confirmGlobal: z.boolean().optional().describe("Required together with dryRun=false to apply."),
};

export function registerPlacemakerSettings(...[server, bridgeJson, json, error]: Parameters<Extension>): RegisteredTool[] {
  const read = server.registerTool("cs2_placemaker_settings", {
    title: "Inspect global Placemaker settings",
    description: "List values, availability, slider bounds, choices and read-only keys. Export returns portable panel " +
      "options as JSON. Use backups to list native backup filenames up to 8 MiB or exportStatus for the latest Studio folder export.",
    inputSchema: {
      action: z.enum(["list", "export", "backups", "exportStatus"]).optional(),
      section: z.enum(["Main", "AreaTools", "Building", "Keys"]).optional(),
      name: z.string().trim().min(1).max(128).optional().describe("Exact setting name for list."),
    },
    annotations: { readOnlyHint: true },
  }, async ({ action = "list", section, name }) => {
    if (action !== "list" && (name || section)) return error(new Error("Filters apply only to list"));
    const query = new URLSearchParams({ action });
    if (section) query.set("section", section);
    if (name) query.set("name", name);
    try {
      return json(await bridgeJson("/placemaker/settings?" + query.toString().replace(/\+/g, "%20")));
    } catch (err) {
      return error(err);
    }
  });

  async function post(input: { dryRun: boolean; confirmGlobal?: boolean; action: string }) {
    if (!input.dryRun && !input.confirmGlobal) return error(new Error("Applying requires confirmGlobal=true"));
    try {
      const body = JSON.stringify(input);
      if (Buffer.byteLength(body, "utf8") > 1024 * 1024) return error(new Error("Settings exceed 1 MiB"));
      return json(await bridgeJson("/build/placemaker/settings", 20_000, body));
    } catch (err) {
      return error(err);
    }
  }

  const change = server.registerTool("cs2_placemaker_set_settings", {
    title: "Preview or apply global Placemaker settings",
    description: "Set named panel options across all cities. Import accepts the data from settings export or native " +
      "backup JSON. Only visible scalar options are imported. Files, hidden options and city settings are ignored.",
    inputSchema: {
      action: z.enum(["set", "import"]).optional(),
      changes: z.record(z.string().min(1).max(128), z.union([z.boolean(), z.number().finite(), z.string().max(128)])).optional(),
      data: z.object({ kind: z.enum(["placemaker-settings", "placemaker-export"]), format: z.literal(1),
        options: z.record(z.string(), z.unknown()) }).passthrough().optional(),
      ...flags,
    },
    annotations: { destructiveHint: true },
  }, async ({ action = "set", changes, data, dryRun = true, confirmGlobal }) => {
    if (action === "set" ? !changes || !Object.keys(changes).length || data : !data || changes)
      return error(new Error("Set requires only changes. Import requires only data."));
    if (data?.kind === "placemaker-export") {
      // Native backups can include a full library. Never forward embedded files.
      data = { kind: data.kind, format: data.format, options: data.options };
    }
    const input = { action, changes, data, dryRun, confirmGlobal };
    return post(input);
  });

  const maintenance = server.registerTool("cs2_placemaker_maintenance", {
    title: "Preview or confirm Placemaker maintenance",
    description: "Backup and exportStudio write to new native mod locations. restoreShippedPaints adds copies. " +
      "importEverything restores a listed native backup including hidden options and Outgrow city settings, overwrites " +
      "libraries and deletes missing shared library files after a recovery backup. Unlisted recipes remain. " +
      "Reset actions affect global settings or assets. resetDefaults also clears layer defaults. resetStudioPaints " +
      "deletes personal paints and clears undo. removeEverything requests removal of every Placemaker group in " +
      "the current city. Save first. Preview to inspect impact. Applying requires explicit approval, dryRun=false, " +
      "confirmGlobal=true, the latest matching ticket (180s) and exact confirmation text.",
    inputSchema: {
      action, ...flags, ticket: z.string().regex(/^[0-9a-f]{32}$/).optional(),
      file: z.string().max(180).regex(/^(?!\.)[^\u0000-\u001f<>:"/\\|?*]+\.json$/i).optional()
        .describe("Only for importEverything. Exact file from cs2_placemaker_settings with action backups."),
      confirmation: z.string().min(1).max(80).optional(),
    },
    annotations: { destructiveHint: true },
  }, async ({ dryRun = true, ...args }) => {
    if ((args.action === "importEverything") !== !!args.file)
      return error(new Error("Only importEverything requires an exact native backup filename"));
    if (!dryRun && (!args.ticket || !args.confirmation)) return error(new Error("Preview first for ticket and confirmation"));
    return post({ ...args, dryRun });
  });
  return [read, change, maintenance];
}
