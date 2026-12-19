import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemakerStudioPanel } from "../dist/placemaker-studio-panel.js";

async function session(t) {
  const client = new Client({ name: "test", version: "1" });
  const server = new McpServer({ name: "test", version: "1" });
  const calls = [];
  const registered = registerPlacemakerStudioPanel(server, async (path, _, body) => {
    calls.push({ path, data: body ? JSON.parse(body) : null });
    return {};
  }, value => ({ content: [{ type: "text", text: JSON.stringify(value) }] }),
    err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  const [a, b] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(a);
  await client.connect(b);
  const run = (args, read = false) => client.callTool({
    name: read ? "cs2_placemaker_studio_panel" : "cs2_placemaker_edit_studio_panel", arguments: args,
  });
  return { run, calls, registered };
}

test("Studio and Decal Maker pass only typed panel requests and preview by default", async t => {
  const { run, calls, registered } = await session(t);
  assert.equal(registered.length, 2);
  assert.ok(!(await run({ type: "picture" }, true)).isError);
  assert.deepEqual(calls.shift(), { path: "/placemaker/studio-panel?type=picture", data: null });
  for (const args of [
    { panel: "studio", action: "pick", id: "ground", arm: false },
    { panel: "studio", action: "brush", key: "onWalks", value: false },
    { panel: "studio", action: "set", id: "private-paint", key: "size", value: 4, expectedVersion: 2 },
    { panel: "decals", action: "new", id: "picture", value: "서울.png" },
    { panel: "decals", action: "new", id: "text" },
    { panel: "decals", action: "cut", id: "new:1", key: "point", value: [0, 0.5] },
    { panel: "decals", action: "shape", id: "new:1", key: "undo" },
  ]) {
    assert.ok(!(await run(args)).isError, JSON.stringify(args));
    assert.deepEqual(calls.shift(), { path: "/build/placemaker/studio-panel", data: { ...args, dryRun: true } });
  }
  const discard = { panel: "decals", action: "discard", id: "mine:2", confirm: true, dryRun: false };
  assert.ok(!(await run(discard)).isError);
  assert.deepEqual(calls.shift().data, discard);
});

test("Studio panels reject unsupported dispatches, missing versions and accidental discard", async t => {
  const { run, calls } = await session(t);
  for (const args of [
    { action: "discard", id: "new:1", dryRun: false }, { action: "arm", value: "false" },
    { action: "openFile" }, { action: "pasteCode" }, { action: "clearPaint" },
    { action: "pick" }, { action: "new", id: "picture", value: { path: "input.png" } },
    { panel: "studio", action: "set", id: "test", key: "x", value: 2 },
    { panel: "studio", action: "new", id: "picture" },
  ]) assert.ok((await run({ panel: "decals", ...args })).isError, JSON.stringify(args));
  assert.equal(calls.length, 0);
});
