import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const dryRun = z.boolean().optional().describe("Defaults to true. Use false only after reviewing the preview.");
const entity = z.string().regex(/^[1-9]\d{0,9}:[1-9]\d{0,9}$/);
const snap = z.enum(["ZoneSide", "RoadSide", "ParcelEdge", "ParcelFrontAlign"]);
const changes = z.object({
  allowSpawning: z.boolean().optional().describe("Changes the global policy and updates ALL Platter parcels."),
  renderParcels: z.boolean().optional(),
  enableOverlayForTools: z.boolean().optional(),
  showContourLines: z.boolean().optional(),
  showZones: z.boolean().optional(),
  snapModes: z.array(snap).max(4).optional().describe("Replace active snaps. An empty array disables all four."),
  setback: z.number().finite().min(0).max(8).optional().describe("Snap setback in metres."),
  width: z.number().int().min(1).max(8).optional(),
  depth: z.number().int().min(2).max(6).optional(),
  preZone: z.string().trim().min(1).max(128).optional().describe("Exact unlocked Platter zone name, or None to clear."),
}).strict();
const parcelConfirmation = "REMOVE ALL EMPTY PLATTER PARCELS";
const iconConfirmation = "REMOVE ALL OWNERLESS ICONS INCLUDING OTHER MODS";

export function registerPlatterControls(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  async function post(data: object) {
    try { return json(await bridgeJson("/build/platter/controls", undefined, JSON.stringify(data))); }
    catch (err) { return error(err); }
  }
  const read = server.registerTool("cs2_platter_controls", {
    description: "Read Platter controls, spawn policy and actual parcel counts, snap and size limits, available zones, " +
      "zone groups and asset packs, current tool, modals, changelog versions and hotkeys. Leaves the active tool unchanged.",
    inputSchema: {}, annotations: { readOnlyHint: true },
  }, async () => {
    try { return json(await bridgeJson("/platter/controls")); }
    catch (err) { return error(err); }
  });
  const set = server.registerTool("cs2_platter_set_controls", {
    description: "Preview or set Platter controls. Spawn, rendering and overlay preferences belong to the mod. " +
      "Changing the selected parcel dimensions or pre-zone activates Platter's object tool. " +
      "These controls select a tool and do not place any parcels.",
    inputSchema: {
      changes: changes.optional(), dryRun,
      activateTool: z.boolean().optional().describe("Explicitly open the Platter tool. Required to apply width, depth or preZone."),
      releaseTool: z.boolean().optional().describe("Use alone to leave an active Platter tool and return to the default tool."),
    },
  }, ({ changes, activateTool = false, releaseTool = false, dryRun = true }) => {
    if (releaseTool ? activateTool || changes !== undefined : !activateTool && !Object.keys(changes ?? {}).length)
      return error(new Error("Supply changes, activateTool, or releaseTool alone"));
    if (changes?.snapModes && new Set(changes.snapModes).size !== changes.snapModes.length)
      return error(new Error("Duplicate snap modes"));
    if (!dryRun && !activateTool && (changes?.width !== undefined || changes?.depth !== undefined || changes?.preZone))
      return error(new Error("Set activateTool=true to apply the parcel selection"));
    return post({ changes, activateTool, releaseTool, dryRun });
  });
  const action = server.registerTool("cs2_platter_action", {
    description: "Preview or invoke one Platter UI action. selectParcel and startRelocate require a current parcel ID. " +
      "Relocation only begins moving an empty lot. Use releaseTool to cancel. " +
      "createFromZone switches the active zoning tool to Platter with the same pre-zone. " +
      "removeAllParcels permanently removes every parcel and its zoning blocks and requires all to be empty and safe. " +
      "inspectOrphanIcons lists ownerless game icons. removeOrphanIcons removes ALL of them, potentially including other mods' icons. " +
      "Preview first. To submit either removal, repeat the complete parcelIds or iconIds and the corresponding confirmation.",
    inputSchema: {
      action: z.enum(["selectParcel", "startRelocate", "createFromZone", "showTutorial", "dismissTutorial", "showChangelog",
        "dismissChangelog", "markChangelogRead", "removeAllParcels", "inspectOrphanIcons", "removeOrphanIcons"]),
      parcel: entity.optional(), confirmation: z.enum([parcelConfirmation, iconConfirmation]).optional(),
      iconIds: z.array(entity).min(1).max(128).optional(),
      parcelIds: z.array(entity).min(1).max(128).optional(), dryRun,
    }, annotations: { destructiveHint: true },
  }, ({ action, parcel, confirmation, parcelIds, iconIds, dryRun = true }) => {
    const icons = action === "removeOrphanIcons";
    const remove = icons || action === "removeAllParcels";
    if (["selectParcel", "startRelocate"].includes(action) !== !!parcel)
      return error(new Error("Only selection and relocation require a parcel"));
    const ids = icons ? iconIds : parcelIds;
    if (remove && !dryRun ? confirmation !== (icons ? iconConfirmation : parcelConfirmation)
      || !ids || new Set(ids).size !== ids.length || (icons ? parcelIds : iconIds)
      : confirmation || parcelIds || iconIds || (!dryRun && action === "inspectOrphanIcons"))
      return error(new Error("Only removal accepts the matching confirmation and all reviewed parcelIds or iconIds."));
    return post({ action, parcel, confirmation, parcelIds, iconIds, dryRun });
  });
  return [read, set, action];
}
