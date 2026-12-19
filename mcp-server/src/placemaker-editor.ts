import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const coord = z.number().finite().min(-7168).max(7168);
const id = z.string().trim().min(1).max(128);
const point = z.object({ x: coord, z: coord }).strict();
const actions = [
  "open", "close", "stage", "primary", "buildAndClose", "cancelBuild", "acknowledgePermanent",
  "panel", "guide", "preview", "view", "anarchy", "snapping", "snap", "selectOver", "keepArea", "ungrouped",
  "areaMode", "outline", "selectBlock", "paint", "clearArea", "brush", "brushRules", "resetBrushRules",
  "recipe", "selectPreset", "applyPreset", "focus", "undo", "redo", "refresh", "randomize", "reset", "unlock",
  "addLayer", "feature", "removeStep", "moveStep", "target", "setStepEnabled", "overrideRegion",
  "setValue", "previewValue", "endPreview", "addEntrance", "startMarkers", "markerKind", "endMarkers",
  "clearMarkers", "moveMarker", "removeMarker", "crosswalk", "touchKind", "clearTouches", "endTouches",
  "manageGroup", "editGroup", "locate", "legend", "resetLegend", "hoverLegend", "hoverAudit",
  "parkStats", "parkVanilla", "parkStat", "resetParkStat",
  "studio", "decals", "openRoadPaint", "photo", "block", "intersection", "pickRoads", "perimeterNode",
  "placeMarker", "touch", "housePreview", "requestAssets", "guideOffered", "popupHandled", "dismissAnnouncement",
  "saveRecipeAs", "deleteRecipe", "saveAsDefault", "savePreset", "savePresetAs", "renamePreset", "deletePreset", "exportPresets",
] as const;

export function registerPlacemakerEditor(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const state = server.registerTool("cs2_placemaker_editor", {
    description: "Read live editor state, available history, brush, snapping, current revision and primary action. " +
      "Use selection for the polygon and markers, ui for native hints, and design or summary for the open panel.",
    inputSchema: { panel: z.enum(["state", "selection", "ui", "design", "summary", "managed", "block", "studio",
      "decals", "site", "parking", "announcements", "catalog", "assets", "palettes", "housePreviews", "indicators",
      "intersection"]).optional() }, annotations: { readOnlyHint: true },
  }, async ({ panel }) => {
    try { return json(await bridgeJson("/placemaker/editor" + (panel ? "?panel=" + panel : ""))); }
    catch (err) { return error(err); }
  });

  const edit = server.registerTool("cs2_placemaker_editor_action", {
    description: "Operate the in-game Placemaker editor. Open it first. Supply args for one action. Recipe takes id, " +
      "outline or paint takes points, selectBlock and addEntrance take x,z. Brush takes shape, size and angle. " +
      "Snap and view take id and on. Step edits use path (root 0), setValue uses id and value. Read back the editor " +
      "after planning. Panels, brush and snapping can change saved preferences. Inspect primary before committing. " +
      "Use on to toggle studio or decals. Photo, block and intersection take verb. Photo placement at x,z can " +
      "alter terrain and build. Library writes and photo capture need confirm and the current revision.",
    inputSchema: {
      action: z.enum(actions), dryRun: z.boolean().optional().describe("Defaults to true. Set false to dispatch."),
      revision: z.string().max(128).optional().describe("Revision returned by the editor. Required to build or cancel."),
      confirm: z.boolean().optional().describe("Acknowledge permanent changes after review."),
      args: z.object({
        on: z.boolean().optional(), id: id.optional(), path: z.string().regex(/^0(?:\/\d{1,3}){0,5}$/).optional(),
        stage: z.enum(["area", "design", "review", "manage"]).optional(),
        mode: z.enum(["draw", "block", "paint", "blockPaint", "perimeter", "sketch", "ghost"]).optional(),
        name: z.string().trim().min(1).max(60).optional(), style: id.optional(),
        floors: z.number().int().min(1).max(4).optional(), seed: z.number().int().min(1).max(1000000).optional(),
        design: z.record(id, z.string().regex(/^[a-zA-Z0-9#-]{1,16}$/)).optional(),
        verb: z.enum(["pick","close","taller","lower","redraw","swap","lock","design","reset","move",
          "fitExits","hoverLeg","removeLeg","clear","start","stop","place","lines","aim","shoot","go"]).optional(),
        picks: z.array(z.object({ road: z.string().regex(/^[1-9]\d*:[1-9]\d*$/), t: z.number().min(0).max(1).optional() })
          .strict()).min(1).max(6).optional(),
        shape: z.enum(["square","round"]).optional(), size: z.number().min(1).max(100).optional(),
        angle: z.number().min(-360).max(360).optional(), rules: z.record(z.string(), z.unknown()).optional(),
        points: z.array(point).min(1).max(64).optional(), erase: z.boolean().optional(),
        x: coord.optional(), z: coord.optional(), value: z.union([z.boolean(), z.number().finite(),
          z.string().max(1024), z.array(id).max(64)]).optional(),
        layer: z.string().max(128).optional(), target: z.string().max(128).optional(), region: id.optional(),
        preset: id.optional(), kind: id.optional(), index: z.number().int().nonnegative().optional(),
        delta: z.union([z.literal(-1),z.literal(1)]).optional(), visible: z.boolean().optional(),
        group: z.number().int().positive().optional(), record: z.string().regex(/^[1-9]\d*:[1-9]\d*$/).optional(),
      }).strict().optional(),
    }, annotations: { destructiveHint: true },
  }, async ({dryRun = true, ...args}) => {
    try { return json(await bridgeJson("/build/placemaker/editor", 15_000, JSON.stringify({ ...args, dryRun }))); }
    catch (err) { return error(err); }
  });
  return [state, edit];
}
