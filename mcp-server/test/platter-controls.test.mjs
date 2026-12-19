import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlatterControls } from "../dist/platter-controls.js";

async function session(t) {
  const server = new McpServer({ name: "test", version: "1" });
  const client = new Client({ name: "test", version: "1" });
  const [c, s] = InMemoryTransport.createLinkedPair();
  const requests = [];
  const tools = registerPlatterControls(server, async (path, timeout, body) => {
    requests.push({ path, body: body && JSON.parse(body) });
    return {};
  }, () => ({ content: [] }), err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  assert.equal(tools.length, 3);
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(s);
  await client.connect(c);
  return {
    requests,
    run: (name, args = {}) => client.callTool({ name: "cs2_platter_" + name, arguments: args }),
  };
}

test("Platter read, preview, explicit activation and release stay separate", async t => {
  const { run, requests } = await session(t);
  await run("controls");
  assert.deepEqual(requests.shift(), { path: "/platter/controls", body: undefined });
  const changes = { allowSpawning: false, renderParcels: true, showContourLines: false, showZones: true,
    enableOverlayForTools: true, snapModes: ["ParcelEdge", "ZoneSide", "RoadSide", "ParcelFrontAlign"],
    setback: 0.5, width: 8, depth: 2, preZone: "JP Residential Low" };
  await run("set_controls", { changes });
  assert.deepEqual(requests.shift(), { path: "/build/platter/controls",
    body: { changes, activateTool: false, releaseTool: false, dryRun: true } });
  await run("set_controls", { changes, activateTool: true, dryRun: false });
  assert.deepEqual(requests.shift().body, { changes, activateTool: true, releaseTool: false, dryRun: false });
  await run("set_controls", { releaseTool: true });
  assert.deepEqual(requests.shift().body, { activateTool: false, releaseTool: true, dryRun: true });
  await run("set_controls", { changes: { snapModes: [], allowSpawning: false }, dryRun: false });
  assert.equal(requests.shift().body.activateTool, false);
  for (const args of [{}, { changes: {} }, { changes, releaseTool: true }, { changes, dryRun: false },
    { activateTool: true, releaseTool: true }, { changes: { snapModes: ["RoadSide", "RoadSide"] } },
    { changes: { snapModes: ["Other"] } }, { changes: { preZone: "  " } }, { changes: { setback: 8.1 } },
    { changes: { depth: 1 } }, { changes: { width: 2.2 } }, { changes: { allowSpawning: "false" } },
    { changes: { allowSpawning: true, RemoveIcons: true } }, { changes: { toolMode: "RoadEdge" } }])
    assert.ok((await run("set_controls", args)).isError);
  assert.equal(requests.length, 0);
});

test("Platter actions validate target IDs and require reviewed parcel IDs for removal", async t => {
  const { run, requests } = await session(t);
  const parcel = "82:9";
  for (const action of ["showChangelog", "dismissChangelog", "markChangelogRead", "showTutorial", "dismissTutorial",
    "inspectOrphanIcons", "removeAllParcels", "selectParcel", "startRelocate", "createFromZone"]) {
    const args = ["selectParcel", "startRelocate"].includes(action) ? { action, parcel } : { action };
    await run("action", args);
    assert.deepEqual(requests.shift(), { path: "/build/platter/controls", body: { ...args, dryRun: true } });
  }
  const removal = { action: "removeAllParcels", dryRun: false, confirmation: "REMOVE ALL EMPTY PLATTER PARCELS", parcelIds: [parcel] };
  await run("action", removal);
  assert.deepEqual(requests.shift().body, removal);
  for (const args of [{ action: "startRelocate" }, { action: "selectParcel", parcel: "1:0" },
    { action: "showTutorial", parcel }, { action: "openLink" }, { action: "removeIcons" },
    { action: "inspectOrphanIcons", dryRun: false }, { action: "removeAllParcels", dryRun: false },
    { ...removal, confirmation: "yes" }, { ...removal, parcelIds: [] }, { ...removal, parcelIds: [parcel, parcel] },
    { ...removal, action: "dismissTutorial" }]) assert.ok((await run("action", args)).isError);
  assert.equal(requests.length, 0);
});

test("Ownerless icons require all reviewed IDs and specific acknowledgement of other mods", async t => {
  const { run, requests } = await session(t);
  const action = "removeOrphanIcons";
  assert.ok(!(await run("action", { action })).isError);
  assert.deepEqual(requests.shift().body, { action, dryRun: true });
  const removal = { action, dryRun: false, iconIds: ["87:2", "81:7"],
    confirmation: "REMOVE ALL OWNERLESS ICONS INCLUDING OTHER MODS" };
  assert.ok(!(await run("action", removal)).isError);
  assert.deepEqual(requests.shift().body, removal);
  for (const args of [{ action, dryRun: false }, { ...removal, iconIds: [] }, { ...removal, iconIds: ["1:1", "1:1"] },
    { ...removal, iconIds: ["81:0"] }, { ...removal, confirmation: "REMOVE ALL EMPTY PLATTER PARCELS" },
    { ...removal, parcelIds: ["81:7"] }, { ...removal, dryRun: true }, { ...removal, action: "inspectOrphanIcons" },
    { ...removal, action: "removeAllParcels" }, { ...removal, iconIds: Array.from({ length: 129 }, (_, i) => (i + 1) + ":1") }])
    assert.ok((await run("action", args)).isError);
  assert.equal(requests.length, 0);
});
