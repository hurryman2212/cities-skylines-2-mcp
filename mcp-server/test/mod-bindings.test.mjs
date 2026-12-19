import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerModBindings } from "../dist/mod-bindings.js";

test("keyboard changes stay within one mod and preview by default", async t => {
  const client = new Client({ name: "test-client", version: "1" });
  const server = new McpServer({ name: "test-server", version: "1" });
  const [c, s] = InMemoryTransport.createLinkedPair();
  const requests = [];
  for (const mod of ["platter", "placemaker"]) {
    const tools = registerModBindings(mod, server, async (path, timeout, body) => {
      requests.push({ path, body: body && JSON.parse(body) });
      return {};
    }, () => ({ content: [] }), err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
    assert.equal(tools.length, 2);
  }
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(s);
  await client.connect(c);
  for (const [mod, action, other] of [["platter", "PlatterOpenPanel", "Undo"], ["placemaker", "Undo", "PlatterOpenPanel"]]) {
    await client.callTool({ name: "cs2_" + mod + "_bindings", arguments: {} });
    assert.deepEqual(requests.shift(), { path: "/" + mod + "/bindings", body: undefined });
    const set = args => client.callTool({ name: "cs2_" + mod + "_set_binding", arguments: args });
    const chord = { action, key: "J", modifiers: ["ctrl", "shift"] };
    await set(chord);
    assert.deepEqual(requests.shift(), { path: "/build/" + mod + "/bindings",
      body: { ...chord, reset: false, dryRun: true } });
    await set({ action, key: "UpArrow" });
    assert.deepEqual(requests.shift().body, { action, key: "UpArrow", reset: false, dryRun: true });
    await set({ action, reset: true, dryRun: false });
    assert.deepEqual(requests.shift().body, { action, reset: true, dryRun: false });
    for (const args of [{ action }, { action, key: "Escape" }, { action, key: "<Keyboard>/j" },
      { action: other, key: "J" }, { ...chord, reset: true }, { ...chord, modifiers: ["ctrl", "ctrl"] },
      { ...chord, modifiers: ["meta"] }, { action, key: "F4", modifiers: ["alt"] },
      { action, key: "Delete", modifiers: ["ctrl", "alt"] }, { ...chord, dryRun: "false" }])
      assert.ok((await set(args)).isError);
    assert.equal(requests.length, 0);
  }
});
