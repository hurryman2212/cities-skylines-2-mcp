import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemakerPolish } from "../dist/placemaker-polish.js";

async function session(t) {
  const client = new Client({ name: "test", version: "1" });
  const server = new McpServer({ name: "test", version: "1" });
  const calls = [];
  const registered = registerPlacemakerPolish(server, async (path, _, body) => {
    calls.push({ path, data: body ? JSON.parse(body) : null });
    return {};
  }, value => ({ content: [{ type: "text", text: JSON.stringify(value) }] }),
    err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  const [a, b] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(a);
  await client.connect(b);
  const run = (args, read = false) => client.callTool({
    name: read ? "cs2_placemaker_polish" : "cs2_placemaker_edit_polish", arguments: args,
  });
  return { run, calls, registered };
}

test("Outgrow registers two tools and preserves look IDs, false switches and numeric controls", async t => {
  const { run, calls, registered } = await session(t);
  assert.equal(registered.length, 2);
  assert.ok(!(await run({ look: "garden & park" }, true)).isError);
  assert.deepEqual(calls.shift(), { path: "/placemaker/polish?look=garden%20%26%20park", data: null });
  for (const args of [
    { action: "city", flags: { frozen: false, newHouses: true, levelUps: true, gameChanges: false, gameRemovals: false } },
    { action: "options", options: { painted: 0, rocks: false } },
    { action: "setting", look: "houses", setting: "mix", value: "20,30,50" },
    { action: "copy", look: "houses", name: "도쿄 정원" },
    { action: "brush", brush: "paint", look: "zone", pick: "street", width: 7.5 },
    { action: "lens", cityOpen: true, lensMode: "types", on: false },
  ]) {
    assert.ok(!(await run(args)).isError);
    assert.deepEqual(calls.shift(), { path: "/build/placemaker/polish", data: { ...args, dryRun: true } });
  }
  for (const tool of registered) tool.disable();
  assert.ok((await run({}, true)).isError);
  assert.ok((await run({ action: "mode", mode: "off" })).isError);
  assert.equal(calls.length, 0);
});

test("Outgrow previews typed polygons and requires explicit confirmation for broad submissions", async t => {
  const { run, calls } = await session(t);
  const points = [{ x: 0, z: 0 }, { x: 12, z: 0 }, { x: 12, z: 10 }];
  const area = { action: "apply", scope: "area", points, changes: { lawns: 0 }, look: "houses" };
  assert.ok(!(await run(area)).isError);
  assert.deepEqual(calls.shift().data, { ...area, dryRun: true, points: "0,0;12,0;12,10" });
  for (const args of [
    { action: "apply", scope: "city" },
    { action: "remove", scope: "kind", kind: "shop" },
    { action: "apply", scope: "zone", zone: "EU Residential" },
  ]) {
    assert.ok(!(await run(args)).isError);
    assert.equal(calls.shift().data.dryRun, true);
    assert.ok((await run({ ...args, dryRun: false })).isError);
    const confirmed = { ...args, dryRun: false, confirmMass: true };
    assert.ok(!(await run(confirmed)).isError);
    assert.deepEqual(calls.shift().data, confirmed);
  }
  for (const args of [
    { action: "remove" }, { action: "apply", scope: "zone" }, { action: "remove", scope: "city", points },
    { action: "delete", look: "houses" }, { action: "city", flags: { arbitrary: true } },
    { action: "brush", width: 1 }, { action: "options", options: { painted: -1 } },
    { action: "apply", scope: "area", points: points.slice(1) }, { action: "arbitrary" },
  ]) assert.ok((await run(args)).isError, JSON.stringify(args));
  assert.equal(calls.length, 0);
});
