import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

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
      return json(await bridgeJson(route + query, 20_000));
    } catch (err) {
      return error(err);
    }
  }

  const read = { readOnlyHint: true };
  tools.push(server.registerTool("cs2_placemaker_assets", {
    description: "List Placemaker asset categories and counts. Supply a category to search its available IDs and tags.",
    inputSchema: { category: id.optional(), query: id.optional(), ...page }, annotations: read,
  }, args => call("/placemaker/assets", args)));

  tools.push(server.registerTool("cs2_placemaker_recipes", {
    description: "List installed Placemaker recipes or get the settings and layer tree of one recipe.",
    inputSchema: { recipe: id.optional() }, annotations: read,
  }, args => call("/placemaker/recipes", args)));


  // The C# gate is authoritative. Keep discovery in sync even when a city is
  // loaded or the game restarts during a long-lived MCP session.
  for (const tool of tools) tool.enabled = false;
  let pending: Promise<boolean> | undefined;
  async function check(inGame: boolean) {
    const status = inGame
      ? await bridgeJson("/placemaker/status", 1200).catch(() => null) as { active?: boolean } | null
      : null;
    const enabled = status?.active === true;
    if (tools[0].enabled !== enabled) {
      for (const tool of tools) tool.enabled = enabled;
      server.sendToolListChanged();
    }
    return enabled;
  }
  return (inGame = true) => pending ??= check(inGame).finally(() => { pending = undefined; });
}
