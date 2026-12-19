import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { setTimeout as delay } from "node:timers/promises";
import type { Extension } from "./extensions.js";
import { registerPlacemakerDesign } from "./placemaker-design.js";
import { registerPlacemakerMaterials } from "./placemaker-materials.js";
import { registerPlacemakerImages } from "./placemaker-images.js";
import { registerPlacemakerOptions, parkStats } from "./placemaker-options.js";
import { registerPlacemakerPalettes } from "./placemaker-palettes.js";
import { registerPlatter } from "./platter.js";
import { registerModBindings } from "./mod-bindings.js";
import { registerPlacemakerStudioPanel } from "./placemaker-studio-panel.js";
import { registerPlatterControls } from "./platter-controls.js";
import { registerPlacemakerEditor } from "./placemaker-editor.js";
import { registerPlacemakerPolish } from "./placemaker-polish.js";
import { registerPlacemakerSettings } from "./placemaker-settings.js";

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
      // The bridge caps the complete HTTP headers at 16 KiB. Keep the same
      // serialized field values, including dryRun, in a single POST body.
      const useBody = route.startsWith("/build/placemaker/") && route.length + query.length > 8192;
      let result = await bridgeJson(useBody ? route : route + query, 20_000,
        useBody ? JSON.stringify(Object.fromEntries(params)) : undefined);
      if (route === "/build/placemaker/studio" && args.action === "decal" && args.dryRun === false) {
        const deadline = Date.now() + 30_000;
        while (result && typeof result === "object" && "pictureJob" in result) {
          const ticket = result.pictureJob;
          if (typeof ticket !== "string" || !/^[a-f0-9]{32}$/.test(ticket)) throw new Error("Invalid picture ticket");
          if (Date.now() >= deadline) throw new Error("Picture timed out. Check Decal Maker before retrying.");
          await delay(140);
          result = await bridgeJson("/build/placemaker/studio/picture?ticket=" + ticket);
        }
      }
      return json(result);
    } catch (err) {
      return error(err);
    }
  }

  const read = { readOnlyHint: true };
  tools.push(server.registerTool("cs2_placemaker_sync_buildings", {
    description: "After a staged house project, check for new Placemaker buildings whose saved IDs are missing from " +
      "the game's session index. Set dryRun=false before reloading to register only verified IDs. No save file is edited.",
    inputSchema: { dryRun },
  }, ({ dryRun = true }) => call("/build/placemaker/sync", { dryRun })));

  tools.push(server.registerTool("cs2_placemaker_assets", {
    description: "List Placemaker asset categories and counts. Supply a category to search its available IDs and tags.",
    inputSchema: { category: id.optional(), query: id.optional(), ...page }, annotations: read,
  }, args => call("/placemaker/assets", args)));

  tools.push(server.registerTool("cs2_placemaker_recipes", {
    description: "List installed Placemaker recipes or get the settings and layer tree of one recipe.",
    inputSchema: { recipe: id.optional() }, annotations: read,
  }, args => call("/placemaker/recipes", args)));

  tools.push(server.registerTool("cs2_placemaker_types", {
    description: "Find Placemaker generators. Pass a type ID for its supported settings, presets and area limits.",
    inputSchema: { type: id.optional(), query: id.optional() }, annotations: read,
  }, args => call("/placemaker/types", args)));

  tools.push(server.registerTool("cs2_placemaker_project", {
    description: "Plan or build a Placemaker project inside a polygon. Choose one type or recipe. Review the plan " +
      "and plannedLayers before submission. Connections can split roads even after removal. Poll cs2_placemaker_job " +
      "to confirm completion. Run cs2_placemaker_sync_buildings after generating houses and before reloading.",
    inputSchema: {
      type: id.optional(), recipe: id.optional(), points: polygon.optional(), preset: id.optional(),
      parkStats: parkStats.optional(),
      picks: z.array(z.object({ road: ref, t: z.number().min(0).max(1).optional() })).min(1).max(6).optional()
        .describe("For an intersection, select existing roads and optional curve fractions instead of points."),
      layers: z.array(z.object({
        action: z.enum(["add", "configure", "remove", "feature"]), path: id.optional(), layer: id.optional(),
        target: id.optional(), enabled: z.boolean().optional(), preset: id.optional(), settings: settings.optional(),
      }).strict()).min(1).max(24).optional().describe("Ordered edits to a private recipe copy. Root path 0, first child 0/0. " +
        "For feature, pass a supported layer and enabled. For add, choose a child layer and a shared target."),
      seed: seed.optional(), settings: settings.optional(), dryRun,
      markers: z.array(z.object({
        kind: id, x: coord, z: coord, crosswalk: z.boolean().optional(), path: id.optional(),
      })).max(64).optional().describe("Entrances and other markers on the project boundary, using the type's marker kinds."),
      touches: z.array(z.object({
        kind: id, path: id.optional(), x: coord.optional(), z: coord.optional(),
        points: z.array(z.object({ x: coord, z: coord })).min(2).max(32).optional(),
      }).strict()).min(1).max(32).optional().describe("Targets from the preview, or a line sketch with points."),
      allowChanges: z.boolean().optional().describe("Allow staged construction, clearing or lasting changes to buildings, zoning, terrain, paint, water or roads."),
    },
  }, ({ points, dryRun = true, ...args }) => {
    if (!!args.type === !!args.recipe) return error(new Error("Choose one type or recipe"));
    if (!!points === !!args.picks || (args.picks && (args.markers || args.touches)))
      return error(new Error("Choose a polygon with optional markers, or intersection road picks"));
    return call("/build/placemaker/project", { ...args, points: outline(points), dryRun });
  }));

  tools.push(server.registerTool("cs2_placemaker_job", {
    description: "Check the current or last native Placemaker build, progress, group ID and warnings.",
    inputSchema: {}, annotations: read,
  }, () => call("/placemaker/job")));

  tools.push(server.registerTool("cs2_placemaker_groups", {
    description: "List Placemaker groups, or inspect one group's record and members. Use its exact record for edits.",
    inputSchema: { group: group.optional(), ...page }, annotations: read,
  }, args => call("/placemaker/groups", args)));

  tools.push(server.registerTool("cs2_placemaker_group", {
    description: "Preview or change one Placemaker group. Ungroup detaches its contents permanently. Remove deletes " +
      "the group and its contents. Edit regenerates the design and can lose the old group if replacement fails.",
    inputSchema: {
      action: z.enum(["rename", "remove", "ungroup", "stopWater", "edit"]), group, record: ref.optional(),
      name: z.string().trim().min(1).max(120).optional(), seed: seed.optional(), settings: settings.optional(),
      allowChanges: z.boolean().optional().describe("Allow additional permanent changes during regeneration."),
      confirmReplace: z.boolean().optional().describe("Required to commit destructive regeneration with edit."), dryRun,
    }, annotations: { destructiveHint: true },
  }, ({ dryRun = true, ...args }) => {
    if (!dryRun && !args.record) return error(new Error("Provide the current group record from cs2_placemaker_groups"));
    if (!dryRun && args.action === "edit" && !args.confirmReplace) return error(new Error("Confirm replacement first"));
    return call("/build/placemaker/group", { ...args, dryRun });
  }));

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
      "For decals supply decal, x and z. Picture layers flatten to a 512 px PNG for Decal Maker and use its scale steps. " +
      "Undo/redo require " +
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
      makerSettings: z.record(z.string().min(1).max(64), z.union([z.string().max(2048), z.number().finite(), z.boolean()]))
        .optional().describe("For maker:picture/picture pass {image: 'Studio image ID'}. Image masks use maskPicture, " +
          "and maker:centerpiece/kaleidoscope uses kaleidoImage. Keep original files for Decal Maker."),
      scale: z.number().min(0.05).max(20).optional(), stamp: z.number().int().positive().optional(), dryRun,
    },
  }, ({ points, roads, dryRun = true, ...args }) => call("/build/placemaker/studio",
    { ...args, points: outline(points), roads: roads?.join(","), dryRun })));

  tools.push(...registerPlacemakerDesign(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerMaterials(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerImages(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerOptions(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerPalettes(server, bridgeJson, json, error));

  // The C# gate is authoritative. Keep discovery in sync even when a city is
  // loaded or the game restarts during a long-lived MCP session.
  const { native, lots: platterTool } = registerPlatter(server, call, error);
  native.push(...registerModBindings("platter", server, bridgeJson, json, error));
  tools.push(...registerModBindings("placemaker", server, bridgeJson, json, error));
  tools.push(...registerPlacemakerStudioPanel(server, bridgeJson, json, error));
  native.push(...registerPlatterControls(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerEditor(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerPolish(server, bridgeJson, json, error));
  tools.push(...registerPlacemakerSettings(server, bridgeJson, json, error));
  for (const tool of [...tools, ...native, platterTool]) tool.enabled = false;
  let pending: Promise<{ placemaker: boolean; platter: boolean; platterLots: boolean }> | undefined;
  async function check(inGame: boolean) {
    const status = inGame
      ? await bridgeJson("/placemaker/status", 1200).catch(() => null) as
        { active?: boolean; platter?: boolean; platterLots?: boolean } | null
      : null;
    const placemaker = status?.active === true;
    const platter = status?.platter === true;
    const platterLots = placemaker && platter && status?.platterLots === true;
    if (tools[0].enabled !== placemaker || native[0].enabled !== platter || platterTool.enabled !== platterLots) {
      for (const tool of tools) tool.enabled = placemaker;
      for (const tool of native) tool.enabled = platter;
      platterTool.enabled = platterLots;
      server.sendToolListChanged();
    }
    return { placemaker, platter, platterLots };
  }
  return (inGame = true) => pending ??= check(inGame).finally(() => { pending = undefined; });
}
