import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemakerEditor } from "../dist/placemaker-editor.js";

async function session(t) {
  const client = new Client({ name: "test", version: "1" });
  const server = new McpServer({ name: "test", version: "1" });
  const calls = [];
  const registered = registerPlacemakerEditor(server, async (path, _, body) => {
    calls.push({ path, data: body ? JSON.parse(body) : null });
    return {};
  }, value => ({ content: [{ type: "text", text: JSON.stringify(value) }] }),
    err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  const [a, b] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(a);
  await client.connect(b);
  const run = (args, read = false) => client.callTool({
    name: read ? "cs2_placemaker_editor" : "cs2_placemaker_editor_action", arguments: args,
  });
  return { run, calls, registered };
}

test("Editor transports explicit actions, preserves false values and defaults to a preview", async t => {
  const { run, calls, registered } = await session(t);
  assert.equal(registered.length, 2);
  assert.ok(!(await run({ panel: "indicators" }, true)).isError);
  assert.deepEqual(calls.shift(), { path: "/placemaker/editor?panel=indicators", data: null });
  for (const params of [
    { action: "brushRules", args: { rules: { walls: { water: false }, smoothing: 0 } } },
    { action: "studio", args: { on: false } },
    { action: "pickRoads", args: { picks: [{ road: "12:2", t: 0 }] } },
    { action: "block", args: { verb: "design", design: { roof: "gable" } } },
    { action: "setValue", args: { path: "0/1", id: "enabled", value: false } },
    { action: "editGroup", args: { group: 3, record: "42:3" } },
    { action: "primary", revision: "4/1/0/8", confirm: true, dryRun: false },
  ]) {
    assert.ok(!(await run(params)).isError);
    assert.deepEqual(calls.shift(), { path: "/build/placemaker/editor", data: { dryRun: true, ...params } });
  }
});

test("Editor rejects unknown verbs, invalid references and unbounded geometry before dispatch", async t => {
  const { run, calls } = await session(t);
  for (const args of [
    { action: "internal" }, { action: "block", args: { verb: "execute" } },
    { action: "primary", args: { bypass: true } }, { action: "preview", dryRun: 0 },
    { action: "focus", args: { path: "../2" } }, { action: "touch", args: { x: 7169, z: 0 } },
    { action: "manageGroup", args: { group: 1, record: "1:0" } },
    { action: "paint", args: { points: Array(65).fill({ x: 1, z: -2 }) } },
  ]) assert.equal((await run(args)).isError, true);
  assert.equal(calls.length, 0);
});
