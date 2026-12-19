import { test } from "node:test";
import assert from "node:assert/strict";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemaker } from "../dist/placemaker.js";

async function session(t) {
  const server = new McpServer({ name: "library-test", version: "1" });
  const client = new Client({ name: "library-test", version: "1" });
  const calls = [];
  let active = true;
  const refresh = registerPlacemaker(server, async (path, timeout, body) => {
    if (path === "/placemaker/status") return { active };
    calls.push({ path, data: body === undefined ? null : JSON.parse(body) });
    return {};
  }, () => ({ content: [] }), error => ({ isError: true, content: [{ type: "text", text: error.message }] }));
  await refresh();
  const [c, s] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(s);
  await client.connect(c);
  return {
    calls, client,
    run: (name, args) => client.callTool({ name: "cs2_placemaker_" + name, arguments: args }),
    disable: async () => { active = false; await refresh(); },
  };
}

test("library changes default to previews and vanish together when the mod unloads", async t => {
  const { calls, run, client, disable } = await session(t);
  const actions = [
    ["save_design", "design", { action: "save", kind: "recipe", recipe: "park", name: "공원" }],
    ["save_design", "design", { action: "import", kind: "preset", name: "Plaza",
      data: { formatVersion: 1, root: { layer: "plaza", settings: { lighting: "feature" } } } }],
    ["save_palette", "palette", { action: "copy", id: "p-victorian-red", name: "Test palette" }],
    ["edit_material", "material", { action: "edit", id: "p-test", expectedVersion: 4, values: { age: 10 } }],
  ];
  for (const [name, route, args] of actions) {
    assert.ok(!(await run(name, args)).isError);
    assert.deepEqual(calls.at(-1), { path: "/build/placemaker/" + route, data: { ...args, dryRun: true } });
    assert.ok(!(await run(name, { ...args, dryRun: false })).isError);
    assert.equal(calls.at(-1).data.dryRun, false);
  }
  const names = async () => (await client.listTools()).tools.map(t => t.name);
  assert.ok((await names()).includes("cs2_placemaker_sync_buildings"));
  await disable();
  assert.deepEqual(await names(), []);
  for (const [name, , args] of actions)
    assert.ok((await run(name, { ...args, dryRun: false })).isError);
  assert.equal(calls.length, 2 * actions.length);
});

test("malformed designs, invalid park ranges and unversioned edits stay on the client", async t => {
  const { calls, run } = await session(t);
  const invalid = [
    ["save_design", { action: "cleanup", kind: "recipe", id: "x" }],
    ["save_design", { action: "save", kind: "preset", type: "plaza", recipe: "park", name: "x" }],
    ["edit_material", { action: "cleanup", id: "p-test" }],
    ["save_palette", { action: "cleanup", name: "no ID" }],
    ["project", { recipe: "park", points: [{ x: 1, z: 1 }, { x: 1, z: 30 }, { x: 30, z: 1 }],
      parkStats: { overrides: { coverageRange: -10 } } }],
  ];
  for (const [name, args] of invalid) assert.ok((await run(name, args)).isError);
  assert.equal(calls.length, 0);
});
