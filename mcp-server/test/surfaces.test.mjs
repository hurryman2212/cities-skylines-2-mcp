import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerSurfaces } from "../dist/surfaces.js";

async function session(t) {
  const server = new McpServer({ name: "surface-tests", version: "1" });
  const client = new Client({ name: "surface-tests", version: "1" });
  const [a, b] = InMemoryTransport.createLinkedPair();
  const requests = [];
  registerSurfaces(server, async path => {
    requests.push(path);
    if (path.includes("surface=99%3A1")) throw new Error("surface unavailable or stale");
    return { changed: false };
  }, data => ({ content: [{ type: "text", text: JSON.stringify(data) }] }),
  error => ({ isError: true, content: [{ type: "text", text: error.message }] }));
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(a);
  await client.connect(b);
  return { requests, call: (name, args) => client.callTool({ name, arguments: args }) };
}

const surface = { index: 30, version: 2 };
const points = [{ x: 1, z: -2.5 }, { x: 14, z: 6 }, { x: 5, z: 20 }];

test("surface lookups and edits preserve entity versions, material names, geometry and dry run", async t => {
  const { requests, call } = await session(t);
  for (const [name, args] of [
    ["cs2_surface_types", { query: "Red Brick" }],
    ["cs2_list_surfaces", { x: 0, z: 12, owner: surface, points: true }],
    ["cs2_draw_surface", { prefab: "Red Brick+A", points, dryRun: true }],
    ["cs2_replace_surface", { prefab: "Wood", surface, dryRun: true }],
    ["cs2_set_surface_layer", { surface, layer: "above", dryRun: false }],
  ]) {
    const r = await call(name, args);
    assert.ok(!r.isError, JSON.stringify(r));
  }
  const [types, list, draw, replace, layer] = requests.map(path => new URL(path, "http://localhost"));
  assert.deepEqual([types, list, draw, replace, layer].map(u => u.pathname), [
    "/surfaces/types", "/surfaces/list", "/build/surfaces/draw", "/build/surfaces/replace", "/build/surfaces/layer",
  ]);
  assert.equal(types.search, "?query=Red%20Brick");
  assert.deepEqual(Object.fromEntries(list.searchParams), { x: "0", z: "12", owner: "30:2", points: "true" });
  assert.ok(draw.search.includes("Red%20Brick%2BA"));
  assert.deepEqual(Object.fromEntries(draw.searchParams), {
    points: "1,-2.5;14,6;5,20", prefab: "Red Brick+A", layer: "below", dryRun: "true",
  });
  // Omitting layer is essential for building-owned replacements.
  assert.deepEqual(Object.fromEntries(replace.searchParams), { surface: "30:2", prefab: "Wood", dryRun: "true" });
  assert.deepEqual(Object.fromEntries(layer.searchParams), { surface: "30:2", layer: "above", dryRun: "false" });
});

test("invalid surface arguments never reach the bridge and stale IDs are not retried", async t => {
  const { requests, call } = await session(t);
  for (const [name, args] of [
    ["cs2_list_surfaces", { radius: 10 }],
    ["cs2_list_surfaces", { x: 0 }],
    ["cs2_draw_surface", { prefab: "Brick", points: points.slice(1) }],
    ["cs2_draw_surface", { prefab: "Brick", points: [...points, { x: 9000, z: 0 }] }],
    ["cs2_replace_surface", { surface: { index: 2 }, prefab: "Brick" }],
    ["cs2_replace_surface", { surface, prefab: "Brick", dryRun: "false" }],
    ["cs2_set_surface_layer", { surface, layer: "top" }],
  ]) assert.equal((await call(name, args)).isError, true);
  assert.deepEqual(requests, []);
  const stale = await call("cs2_replace_surface", { surface: { index: 99, version: 1 }, prefab: "Sand" });
  assert.equal(stale.isError, true);
  assert.match(stale.content[0].text, /stale/);
  assert.equal(requests.length, 1);
});
