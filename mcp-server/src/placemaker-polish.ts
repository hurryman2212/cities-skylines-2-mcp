import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const id = z.string().min(1).max(256).regex(/^[^|\x00-\x1f\x7f]+$/);
const coord = z.number().finite().min(-7168).max(7168);
const toggle = z.boolean().optional();
const flags = z.object({
  on: toggle, frozen: toggle, newHouses: toggle, levelUps: toggle, gameChanges: toggle, gameRemovals: toggle,
}).strict();
const options = z.object({
  painted: z.number().int().min(0).max(100).optional(), lawns: toggle, planting: toggle, features: toggle,
  paths: toggle, rocks: toggle, groundPaint: toggle, shopPaving: toggle,
}).strict();

export function registerPlacemakerPolish(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const inspect = server.registerTool("cs2_placemaker_polish", {
    title: "Read Outgrow city, painter and look settings",
    description: "Get city switches, zone and kind defaults, look IDs and usage, queue counts, selection, brush and lens. " +
      "Pass look to inspect its saved values, editable knobs, type panel settings and mix order.",
    inputSchema: { look: id.optional() }, annotations: { readOnlyHint: true },
  }, async ({ look }) => {
    try { return json(await bridgeJson("/placemaker/polish" + (look ? "?look=" + encodeURIComponent(look) : ""))); }
    catch (err) { return error(err); }
  });

  const edit = server.registerTool("cs2_placemaker_edit_polish", {
    title: "Manage Outgrow looks, city settings, bulk stamps and painter",
    description: "Use city with flags, options for global preferences, zone/kind with look=auto, off or a look ID. " +
      "Apply/remove requires scope. City/kind/zone use zone defaults, including removal where Off. EU/NA zones can share a bulkKey. " +
      "Area takes points and optional apply look/changes. Selection uses the active painter. For individual lots use cs2_placemaker_outgrow. " +
      "Select a look before knobs, save, saveAs, color or revert. Copy, rename, reset, delete and setting target an exact look. " +
      "Saved looks are shared between cities. Live mode automatically stamps the selection. Brush activation switches game tools. " +
      "Use lens with cityOpen=true to show the overlay. Check cs2_placemaker_polish after changes.",
    inputSchema: {
      action: z.enum(["city", "options", "zone", "kind", "apply", "remove", "select", "knobs", "live", "save", "saveAs",
        "copy", "rename", "reset", "revert", "delete", "color", "setting", "brush", "lens", "mode"]),
      dryRun: toggle.describe("Defaults to true. Set false to submit after preview."),
      confirmMass: toggle.describe("Set true on submit if the preview says requiresConfirmation."),
      flags: flags.optional(), options: options.optional(),
      scope: z.enum(["city", "kind", "zone", "area", "selection"]).optional(),
      kind: z.enum(["home", "shop", "office", "industry"]).optional(), zone: id.optional(),
      points: z.array(z.object({ x: coord, z: coord }).strict()).min(3).max(64).optional(),
      look: id.optional().describe("Exact look ID. For area apply, select or brush paint, zone means use zone defaults."),
      changes: z.record(id, z.number().finite()).optional().describe("Numeric knob overrides from the look detail."),
      theme: id.optional(), name: id.max(40).regex(/^[^<>:/\\]+$/).optional(),
      color: z.string().regex(/^#[a-fA-F0-9]{6}$/).optional(),
      setting: id.optional(), value: id.optional().describe("Setting value as text. Use comma-separated weights in mix option order."),
      expectedVersion: z.number().int().min(0).max(2147483647).optional().describe("Deletion requires current looksVersion."),
      on: toggle.describe("Enable live stamping or toggle the lens."),
      mode: z.enum(["outgrow", "painter", "off"]).optional(),
      brush: z.enum(["paint", "erase", "off"]).optional(), width: z.number().min(4).max(300).optional(),
      pick: z.enum(["brush", "building", "street"]).optional(),
      cityOpen: toggle, lensMode: z.enum(["types", "status"]).optional(),
    },
    annotations: { destructiveHint: true },
  }, async ({ dryRun = true, points, ...args }) => {
    const { action, scope, kind, zone, look, changes, confirmMass } = args;
    const bulk = action === "apply" || action === "remove";
    if (bulk && (!scope || (scope === "kind") !== !!kind || (scope === "zone") !== !!zone ||
      (scope === "area") !== !!points || ((scope !== "area" || action !== "apply") && (look || changes))))
      return error(new Error("Provide the exact scope and only the selector and settings for that scope"));
    if (bulk && !dryRun && !confirmMass && (scope === "city" || scope === "kind" || scope === "zone"))
      return error(new Error("Preview the bulk change and submit with confirmMass=true"));
    if ((action === "delete" && (!look || args.expectedVersion === undefined)) ||
        (action === "city" && !Object.keys(args.flags ?? {}).length) ||
        (action === "options" && !Object.keys(args.options ?? {}).length) ||
        (action === "brush" && (args.brush === "paint") !== !!look))
      return error(new Error("Check required fields for the selected Outgrow action"));
    try {
      const body = JSON.stringify({ ...args, dryRun, points: points?.map(p => p.x + "," + p.z).join(";") });
      return json(await bridgeJson("/build/placemaker/polish", 20_000, body));
    } catch (err) { return error(err); }
  });
  return [inspect, edit];
}
