import { z } from "zod";
import type { Extension } from "./extensions.js";

const park = z.string().regex(/^[1-9]\d*:[1-9]\d*$/).describe("Park index:version from cs2_list_parks");
const coordinate = z.number().finite().min(-7168).max(7168);
const polygon = z.array(z.object({ x: coordinate, z: coordinate })).min(3).max(64);

export const registerParks: Extension = (server, bridgeJson, jsonResult, errorResult) => {
  async function call(path: string, params?: Record<string, string>) {
    const query = params ? "?" + new URLSearchParams(params).toString().replace(/\+/g, "%20") : "";
    try {
      return jsonResult(await bridgeJson(path + query, 15_000));
    } catch (error) {
      return errorResult(error);
    }
  }

  server.registerTool("cs2_list_parks", {
    title: "List park districts",
    description: "List Park Adventures district IDs, names, centers and surface areas, including areas created with " +
      "cs2_create_district and prefab ParkArea.",
    inputSchema: {},
    annotations: { readOnlyHint: true },
  }, async () => call("/parks/list"));

  server.registerTool("cs2_park_detail", {
    title: "Inspect a park district",
    description: "Read a park district's polygon and the buildings subject to optional demolition. Check before deleting.",
    inputSchema: { park },
    annotations: { readOnlyHint: true },
  }, async ({ park }) => call("/parks/detail", { park }));

  server.registerTool("cs2_edit_park", {
    title: "Reshape a park district",
    description: "Replace the entire park boundary with 3 to 64 polygon corners in world meters. Omit the repeated " +
      "closing point. Check cs2_park_detail for the current polygon before editing and verify it afterwards.",
    inputSchema: { park, points: polygon },
  }, async ({ park, points }) => call("/build/parks/edit", {
    park, points: points.map(({ x, z }) => x + "," + z).join(";"),
  }));

  server.registerTool("cs2_delete_park", {
    title: "Delete a park district",
    description: "Remove a Park Adventures district with the native Park Management action. Buildings are preserved " +
      "by default. Only set deleteBuildings=true when the user explicitly requests removal of all assigned buildings. " +
      "Verify the result with cs2_list_parks after the frame.",
    inputSchema: {
      park,
      deleteBuildings: z.boolean().optional().describe("Also demolish all assigned buildings. Default false."),
    },
    annotations: { destructiveHint: true },
  }, async ({ park, deleteBuildings = false }) =>
    call("/build/parks/delete", { park, deleteBuildings: String(deleteBuildings) }));
};
