import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerParks } from "../dist/parks.js";

async function session(t) {
  const requests = [];
  const server = new McpServer({ name: "park-tests", version: "1" });
  const client = new Client({ name: "park-test-client", version: "1" });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  registerParks(server, async path => {
    requests.push(path);
    if (path.startsWith("/build/parks/delete?park=99")) throw new Error("native action unavailable");
    return { ok: true };
  }, data => ({ content: [{ type: "text", text: JSON.stringify(data) }] }),
  error => ({ isError: true, content: [{ type: "text", text: error.message }] }));
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(serverTransport);
  await client.connect(clientTransport);
  const call = (name, args = {}) => client.callTool({ name, arguments: args });
  return { call, requests };
}

const park = "45:7";
const points = [{ x: -0.5, z: 0 }, { x: 20, z: 0 }, { x: 20, z: 20 }];

test("park tools separate inspection and boundary replacement", async t => {
  const { call, requests } = await session(t);
  for (const [name, args] of [
    ["cs2_list_parks", {}], ["cs2_park_detail", { park }], ["cs2_edit_park", { park, points }],
  ]) {
    const response = await call(name, args);
    assert.ok(!response.isError, JSON.stringify(response));
  }
  const id = encodeURIComponent(park);
  const polygon = encodeURIComponent("-0.5,0;20,0;20,20");
  assert.deepEqual(requests, [
    "/parks/list", "/parks/detail?park=" + id,
    "/build/parks/edit?park=" + id + "&points=" + polygon,
  ]);
});

test("park deletion keeps buildings by default and never falls back on an error", async t => {
  const { call, requests } = await session(t);
  for (const args of [{ park }, { park, deleteBuildings: false }, { park, deleteBuildings: true }]) {
    assert.ok(!(await call("cs2_delete_park", args)).isError);
  }
  assert.equal((await call("cs2_delete_park", { park: "99:7" })).isError, true);
  assert.deepEqual(requests, [
    "/build/parks/delete?park=45%3A7&deleteBuildings=false",
    "/build/parks/delete?park=45%3A7&deleteBuildings=false",
    "/build/parks/delete?park=45%3A7&deleteBuildings=true",
    "/build/parks/delete?park=99%3A7&deleteBuildings=false",
  ]);
});

test("invalid polygons and unsafe deletion arguments do not reach the bridge", async t => {
  const { call, requests } = await session(t);
  for (const [name, args] of [
    ["cs2_edit_park", { park }], ["cs2_edit_park", { park, points: points.slice(1) }],
    ["cs2_edit_park", { park, points: Array(65).fill(points[0]) }],
    ["cs2_edit_park", { park, points: [...points, { x: 9000, z: 0 }] }],
    ["cs2_delete_park", {}], ["cs2_delete_park", { park: "0:0" }],
    ["cs2_delete_park", { park, deleteBuildings: "true" }],
  ]) {
    assert.equal((await call(name, args)).isError, true);
  }
  assert.deepEqual(requests, []);
});
