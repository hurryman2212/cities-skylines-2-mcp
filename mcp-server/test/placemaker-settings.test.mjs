import test from "node:test";
import assert from "node:assert/strict";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemakerSettings } from "../dist/placemaker-settings.js";

test("Placemaker options and maintenance require explicit, scoped requests", async t => {
  const seen = [];
  const server = new McpServer({ name: "settings-test", version: "1" });
  const client = new Client({ name: "settings-test", version: "1" });
  const tools = registerPlacemakerSettings(server, async (route, timeout, body) => {
    seen.push({ route, body: body && JSON.parse(body) });
    return {};
  }, () => ({ content: [] }), err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  assert.equal(tools.length, 3);
  const [ct, st] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(st);
  await client.connect(ct);
  async function run(name, args, valid = true) {
    const before = seen.length;
    const reply = await client.callTool({ name: "cs2_placemaker_" + name, arguments: args });
    assert.equal(!reply.isError, valid, JSON.stringify(reply));
    assert.equal(seen.length, before + Number(valid));
    return seen.at(-1);
  }
  assert.equal((await run("settings", { section: "Main", name: "PanelSize" })).route,
    "/placemaker/settings?action=list&section=Main&name=PanelSize");
  assert.equal((await run("settings", { action: "exportStatus" })).route, "/placemaker/settings?action=exportStatus");
  assert.equal((await run("settings", { action: "backups" })).route, "/placemaker/settings?action=backups");
  await run("settings", { action: "export", name: "PanelSize" }, false);
  const changes = { PanelSize: 105, FreeMode: false, PreviewDetail: "Detailed" };
  const preview = await run("set_settings", { changes });
  assert.equal(preview.route, "/build/placemaker/settings");
  assert.deepEqual(preview.body, { action: "set", changes, dryRun: true });
  await run("set_settings", { changes, dryRun: false }, false);
  await run("set_settings", { changes, confirmGlobal: true, dryRun: false });
  const data = { format: 1, kind: "placemaker-export", options: changes, files: { private: "no" }, city: "city" };
  const imported = await run("set_settings", { action: "import", data });
  assert.deepEqual(imported.body.data, { format: 1, kind: "placemaker-export", options: changes });
  await run("set_settings", { action: "import", changes, data }, false);
  await run("set_settings", { changes: {} }, false);
  for (const action of ["backup", "exportStudio", "restoreShippedPaints", "resetBrushRules", "resetKeys",
      "resetDefaults", "resetStudioPaints", "removeEverything"]) {
    assert.deepEqual((await run("maintenance", { action })).body, { action, dryRun: true });
    await run("maintenance", { action, dryRun: false, confirmGlobal: true }, false);
  }
  const reset = { action: "resetKeys", dryRun: false, ticket: "f".repeat(32), confirmation: "RESET PLACEMAKER KEYS" };
  await run("maintenance", reset, false);
  const commit = { ...reset, confirmGlobal: true };
  assert.deepEqual((await run("maintenance", commit)).body, commit);
  await run("maintenance", { action: "openExportsFolder" }, false);
  const restore = { action: "importEverything", file: "서울 2026.json" };
  assert.deepEqual((await run("maintenance", restore)).body, { ...restore, dryRun: true });
  await run("maintenance", { action: "importEverything" }, false);
  await run("maintenance", { action: "backup", file: restore.file }, false);
  await run("maintenance", { ...restore, dryRun: false, confirmGlobal: true }, false);
  for (const file of ["../escape.json", "folder\\escaped.json", "C:outside.json", "wrong.ini"])
    await run("maintenance", { ...restore, file }, false);
});
