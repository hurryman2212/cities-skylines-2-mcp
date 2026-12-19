import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const slider = (min: number, max: number, step: number) =>
  z.number().finite().min(min).max(max).multipleOf(step).optional();

export const parkStats = z.object({
  enabled: z.boolean().optional().describe("Enable park effects for this project, or disable them for decoration only."),
  keepVanilla: z.boolean().optional().describe("Keep overrides within the mod's range for comparable vanilla parks."),
  reset: z.boolean().optional().describe("Clear existing numeric overrides and restore the vanilla range before applying edits."),
  overrides: z.object({
    attractiveness: slider(0, 175, 1),
    leisure: slider(0, 125, 1),
    coverageRange: slider(250, 10000, 50),
    coverageCapacity: slider(100, 20000, 50),
    entertainment: slider(1, 20, 0.5),
    upkeep: slider(0, 100000, 50),
  }).strict().optional(),
}).strict().describe("Optional statistics for eligible parks, plazas and leisure projects. Preview to check clamping. " +
  "Only this project's recipe copy is affected. Most effects require access to a road and a valid park building site.");

const zone = z.string().min(1).max(125).describe("Exact zone prefab ID from cs2_placemaker_options.");

export function registerPlacemakerOptions(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const read = server.registerTool("cs2_placemaker_options", {
    title: "Inspect Placemaker zone styles and park options",
    description: "List current Outgrow defaults and overrides per zone type, available looks and park statistic controls. " +
      "Optionally filter to one zone. Use previousOverride or inherit to restore a zone after testing.",
    inputSchema: { zone: zone.optional() }, annotations: { readOnlyHint: true },
  }, async ({ zone }) => {
    try {
      return json(await bridgeJson("/placemaker/options" + (zone === undefined ? "" : "?zone=" + encodeURIComponent(zone))));
    } catch (err) { return error(err); }
  });

  const change = server.registerTool("cs2_placemaker_zone_style", {
    title: "Set an Outgrow default for one zone type",
    description: "Affects this city only. Choose a look ID, off to opt this zone out, or inherit to remove its override. " +
      "Does not stamp existing lots, toggle Outgrow, or change global preferences.",
    inputSchema: {
      zone,
      look: z.string().min(1).max(61).describe("Exact available look ID, off or inherit."),
      dryRun: z.boolean().optional().describe("Defaults to true. Set false to change this city's default."),
    },
  }, async ({ zone, look, dryRun = true }) => {
    const query = new URLSearchParams({ zone, look, dryRun: String(dryRun) });
    try {
      return json(await bridgeJson("/build/placemaker/options?" + query.toString().replace(/\+/g, "%20")));
    } catch (err) { return error(err); }
  });
  return [read, change];
}
