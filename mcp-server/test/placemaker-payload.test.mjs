import test from "node:test";
import assert from "node:assert/strict";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemaker } from "../dist/placemaker.js";

test("large Placemaker arguments use one complete body, preserving preview and commit flags", async t => {
  const seen = [];
  const server = new McpServer({ name: "payload-test", version: "1" });
  const client = new Client({ name: "payload-test", version: "1" });
  const refresh = registerPlacemaker(server, async (route, timeout, body) => {
    if (route === "/placemaker/status") return { active: true };
    seen.push({ route, body });
    return {};
  }, () => ({ content: [] }), err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  await refresh();
  const [ct, st] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(st);
  await client.connect(ct);
  async function run(name, args) {
    const before = seen.length;
    const reply = await client.callTool({ name: "cs2_placemaker_" + name, arguments: args });
    assert.ok(!reply.isError, JSON.stringify(reply));
    assert.equal(seen.length, before + 1);
    return seen.at(-1);
  }

  const points = [{ x: 0, z: 0 }, { x: 400, z: 0 }, { x: 400, z: 400 }];
  const tiny = await run("project", { type: "roads", points });
  assert.match(tiny.route, /^\/build\/placemaker\/project\?/);
  assert.equal(tiny.body, undefined);

  const touches = Array.from({ length: 16 }, (_, j) => ({
    kind: "line.road", points: Array.from({ length: 32 }, (_, i) => ({ x: 30 + j * 20, z: 10 + i * 10 })),
  }));
  const large = await run("project", { type: "roads", points, touches });
  assert.equal(large.route, "/build/placemaker/project");
  const body = JSON.parse(large.body);
  assert.equal(body.dryRun, "true");
  assert.equal(body.type, "roads");
  assert.equal(body.points, "0,0;400,0;400,400");
  assert.deepEqual(JSON.parse(body.touches), touches);
  const settings = { label: "도시 + & = % ".repeat(90), description: "가".repeat(950) };
  const group = await run("group", {
    action: "edit", group: 7, record: "3:5", settings, dryRun: false, confirmReplace: true,
  });
  assert.equal(group.route, "/build/placemaker/group");
  assert.deepEqual(JSON.parse(group.body), {
    action: "edit", group: "7", record: "3:5", settings: JSON.stringify(settings), dryRun: "false", confirmReplace: "true",
  });
});
