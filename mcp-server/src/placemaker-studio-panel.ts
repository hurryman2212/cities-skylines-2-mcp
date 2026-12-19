import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const id = z.string().min(1).max(160).regex(/^[^\x00-\x1f\x7f]+$/);
const value = z.union([z.boolean(), z.number().finite(), z.string().max(256),
  z.tuple([z.number().finite(), z.number().finite()])]);

export function registerPlacemakerStudioPanel(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const inspect = server.registerTool("cs2_placemaker_studio_panel", {
    title: "Inspect the Studio and Decal Maker panels",
    description: "Read tools, brush values, selections, Decal Maker saved IDs, unsaved draft, types and controls. " +
      "Optional type returns the native control definitions for that Decal Maker type. Open the tab to load saved IDs.",
    inputSchema: { type: id.optional() }, annotations: { readOnlyHint: true },
  }, async ({ type }) => {
    try { return json(await bridgeJson("/placemaker/studio-panel" + (type ? "?type=" + encodeURIComponent(type) : ""))); }
    catch (err) { return error(err); }
  });

  const edit = server.registerTool("cs2_placemaker_edit_studio_panel", {
    title: "Control Studio brushes and the Decal Maker editor",
    description: "Open the corresponding Placemaker panel first. Pick an exact saved ID, optionally arm, or pick ground " +
      "in Studio to erase. Tool values are brush, points, fill, none in Studio and stamp, scatter, area, line, eraser in decals. " +
      "Use brush with key and value. Studio paint edits need a custom paint ID and its material version. " +
      "For a new decal pass the type as id and an existing Studio image ID as value when required. " +
      "Draft edits require the current draft ID. SaveNew saves a shared decal and arms it. " +
      "For map placement without opening a panel use cs2_placemaker_studio.",
    inputSchema: {
      panel: z.enum(["studio", "decals"]),
      action: z.enum(["pick", "tool", "arm", "brush", "view", "previewView", "previewBg", "set", "reset", "seed",
        "new", "saveNew", "duplicate", "rename", "discard", "shape", "cut", "drawn"]),
      id: id.optional().describe("Exact saved, draft or paint ID. For new, use a Decal Maker type ID."),
      key: id.optional().describe("Control or brush field. For shape/cut use point, undo, clear, shape mode/smooth/mirror or cut remove/tol/soft."),
      value: value.optional().describe("Typed value, new name, image ID, normalized [x,y] or [cut index,percent]. Drawn takes back or clear."),
      arm: z.boolean().optional().describe("For pick only. Defaults to selection without arming."),
      expectedVersion: z.number().int().min(0).max(2147483647).optional().describe("Studio set/reset/seed require the version from cs2_placemaker_material."),
      confirm: z.boolean().optional().describe("Required on commit to discard a draft or clear the current map drawing."),
      dryRun: z.boolean().optional().describe("Defaults to true. Use false to dispatch the panel action."),
    },
    annotations: { destructiveHint: true },
  }, async ({ dryRun = true, ...args }) => {
    const { action, panel, id, key, value, expectedVersion, confirm } = args;
    const decals = panel === "decals";
    const edit = action === "set" || action === "reset" || action === "seed";
    const drawing = action === "shape" || action === "cut";
    const makerOnly = ["new", "saveNew", "duplicate", "rename", "discard", "shape", "cut", "drawn"];
    const needId = edit || action === "pick" || (makerOnly.includes(action) && action !== "drawn");
    const needKey = action === "brush" || drawing || (edit && action !== "seed");
    const noValue = ["pick", "duplicate", "discard", "reset", "seed"].includes(action) ||
      (drawing && (key === "clear" || key === "undo"));
    if ((!decals && makerOnly.includes(action)) || (decals && action === "previewBg") ||
        needId !== !!id || needKey !== !!key || (action !== "new" && noValue !== (value === undefined)) ||
        (args.arm !== undefined && action !== "pick") || (action === "arm" && typeof value !== "boolean") ||
        (edit && !decals) !== (expectedVersion !== undefined))
      return error(new Error("Check panel, action and required fields"));
    if (!dryRun && !confirm && (action === "discard" || (action === "drawn" && value === "clear")))
      return error(new Error("Preview and confirm before discarding edits"));
    try {
      return json(await bridgeJson("/build/placemaker/studio-panel", 20_000, JSON.stringify({ ...args, dryRun })));
    } catch (err) { return error(err); }
  });
  return [inspect, edit];
}
