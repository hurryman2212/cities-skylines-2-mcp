import test from "node:test";
import assert from "node:assert/strict";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemaker } from "../dist/placemaker.js";

async function session(t) {
  const server = new McpServer({ name: "test-server", version: "1" });
  const client = new Client({ name: "test-client", version: "1" });
  const [c, s] = InMemoryTransport.createLinkedPair();
  let state;
  const requests = [];
  const refresh = registerPlacemaker(server, async (path, timeout, body) => {
    if (path === "/placemaker/status") {
      if (state === null) throw new Error("offline");
      return state;
    }
    requests.push({ url: new URL(path, "http://localhost"), body });
    return {};
  }, () => ({ content: [] }), error => ({ isError: true, content: [{ type: "text", text: error.message }] }));
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(s);
  await client.connect(c);
  return {
    requests,
    set: async status => { state = status; await refresh(); return (await client.listTools()).tools.map(t => t.name); },
    run: (name, args) => client.callTool({ name: "cs2_platter_" + name, arguments: args }),
  };
}

const points = [{ x: -10, z: 0 }, { x: 90, z: 0 }, { x: 90, z: 110 }];
const both = { active: true, platter: true, platterLots: true };

test("Platter tools follow the native mod independently of the Placemaker adapter", async t => {
  const { set, run, requests } = await session(t);
  for (const [status, pm, native, lots] of [
    [undefined, false, false, false],
    [{ active: true }, true, false, false],
    [{ active: false, platter: true, platterLots: true }, false, true, false],
    [{ ...both, platterLots: false }, true, true, false],
    [both, true, true, true],
    [{ ...both, platter: false }, true, false, false],
    [{ ...both, platter: "true" }, true, false, false],
    [null, false, false, false],
  ]) {
    const tools = await set(status);
    assert.equal(tools.includes("cs2_placemaker_project"), pm);
    for (const name of ["parcels", "sizes", "place", "edit"])
      assert.equal(tools.includes("cs2_platter_" + name), native);
    assert.equal(tools.includes("cs2_platter_lots"), lots);
    if (!lots) assert.ok((await run("lots", { points, dryRun: false })).isError);
    if (!native) assert.ok((await run("place", { x: 0, z: 0, width: 3, depth: 4, dryRun: false })).isError);
  }
  assert.equal(requests.length, 0);
});

test("parcel lookup and placement preserve rotation, IDs, names and preview defaults", async t => {
  const { set, run, requests } = await session(t);
  await set({ platter: true });
  await run("sizes", { zone: "JP Residential Low" });
  assert.equal(requests[0].url.pathname, "/platter/sizes");
  assert.equal(requests[0].url.searchParams.get("zone"), "JP Residential Low");
  await run("parcels", { points, road: "12:4", offset: 2, limit: 1 });
  assert.equal(requests[1].url.searchParams.get("points"), "-10,0;90,0;90,110");
  assert.equal(requests[1].url.searchParams.get("road"), "12:4");
  const pose = { width: 3, depth: 4, x: -12.5, z: 50, rotation: -36.5 };
  await run("place", pose);
  assert.equal(requests[2].url.pathname, "/build/platter/place");
  assert.equal(requests[2].url.searchParams.get("rotation"), "-36.5");
  assert.equal(requests[2].url.searchParams.get("dryRun"), "true");
  await run("edit", { parcel: "123:7", action: "zone", zone: "None" });
  assert.equal(requests[3].url.searchParams.get("dryRun"), "true");
  await run("edit", { parcel: "123:7", action: "remove", dryRun: false });
  assert.equal(requests[4].url.searchParams.get("dryRun"), "false");
  for (const [name, args] of [
    ["place", { ...pose, width: 9 }], ["place", { ...pose, depth: 1 }],
    ["parcels", { points, x: 1, z: 1 }], ["parcels", { radius: 5 }],
    ["edit", { parcel: "1:0", action: "remove" }], ["edit", { parcel: "2:1", action: "zone" }],
    ["edit", { parcel: "2:1", action: "remove", zone: "None" }],
  ]) assert.ok((await run(name, args)).isError);
  assert.equal(requests.length, 5);
});

test("automatic lot requests specify native zoning slots without enabling leftover preset slots", async t => {
  const { set, run, requests } = await session(t);
  await set(both);
  const zones = [{ zoneAsset: "JP Residential Low", share: 75 }, { zone: "commercialLow", share: 25, widthMin: 2 }];
  await run("lots", { points, preset: "mainStreet", zones, pattern: "even", seed: 3 });
  const { url } = requests[0];
  assert.equal(url.pathname, "/build/placemaker/project");
  assert.equal(url.searchParams.get("recipe"), "platter");
  assert.equal(url.searchParams.get("dryRun"), "true");
  assert.deepEqual(JSON.parse(url.searchParams.get("settings")), {
    pattern: "even", zoneAssetA: "JP Residential Low", shareA: 75, zoneB: "commercialLow", shareB: 25, widthMinB: 2, shareC: 0,
  });
  for (const slot of [{ share: 10 }, { zone: "commercialLow", share: 0 }, { ...zones[0], zone: "mixed" },
    { ...zones[0], depthMin: 5, depthMax: 3 }, { ...zones[1], roadMin: 28, roadMax: 8 }])
    assert.ok((await run("lots", { points, zones: [slot] })).isError);
  assert.equal(requests.length, 1);
});
