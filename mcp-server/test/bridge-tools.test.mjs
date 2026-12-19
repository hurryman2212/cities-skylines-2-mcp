import test from "node:test";
import assert from "node:assert/strict";
import http from "node:http";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

async function openBridge(t, reply = () => [200, { zoned: true }], placemaker = () => [404, {}]) {
  const requests = [];
  const server = http.createServer((request, response) => {
    if (request.url === "/placemaker/status") {
      const [status, data] = placemaker();
      response.writeHead(status, { "Content-Type": "application/json" });
      response.end(JSON.stringify(data));
      return;
    }
    requests.push({ method: request.method, url: new URL(request.url, "http://localhost") });
    const [status, data] = reply(requests.at(-1));
    response.writeHead(status, { "Content-Type": "application/json" });
    response.end(JSON.stringify(data));
  });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  t.after(() => new Promise((resolve) => server.close(resolve)));
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [fileURLToPath(new URL("../dist/index.js", import.meta.url))],
    env: { ...process.env, CS2_BRIDGE_URL: `http://127.0.0.1:${server.address().port}` },
    stderr: "pipe",
  });
  const client = new Client({ name: "regression-tests", version: "1.0.0" });
  t.after(() => client.close());
  await client.connect(transport);
  return { client, requests };
}

test("a 0.9 bridge in Other is still loading and must not be queried for ECS state", async t => {
  let mode = "Other";
  const { client, requests } = await openBridge(t, r => [200,
    r.url.pathname === "/ping" ? { gameMode: mode, isLoading: false } : { cityLoaded: true }]);
  const invoke = async name => JSON.parse((await client.callTool({ name, arguments: {} })).content[0].text);
  assert.equal((await invoke("cs2_ping")).isLoading, true);
  assert.equal((await invoke("cs2_game_state")).cityLoaded, false);
  assert.ok(requests.every(r => r.url.pathname === "/ping"));
  mode = "Game";
  assert.equal((await invoke("cs2_game_state")).cityLoaded, true);
  assert.equal(requests.at(-1).url.pathname, "/state");
});

test("district defaults to District Area and keeps an explicit ParkArea", async t => {
  const { client, requests } = await openBridge(t);
  for (const prefab of [undefined, "ParkArea"]) {
    const args = { nodes: "0,0;80,0;80,80", prefab };
    const reply = await client.callTool({ name: "cs2_create_district", arguments: args });
    assert.ok(!reply.isError);
    assert.equal(requests.at(-1).url.searchParams.get("prefab"), prefab ?? "District Area");
  }
});

test("a busy rejection before submission can be retried, but validation and uncertain outcomes cannot", async t => {
  const replies = [
    [409, { error: "another build operation is in progress, retry shortly" }],
    [200, { placed: true }],
    [409, { error: "OverlapExisting" }],
    [503, { error: "outcome unknown" }],
  ];
  const { client, requests } = await openBridge(t, () => replies.shift() ?? [500, {}]);
  const place = () => client.callTool({ name: "cs2_place_prop",
    arguments: { prefab: "GardenBench01", x: 4, z: -3, rotation: -22.5 } });
  assert.ok(!(await place()).isError);
  assert.equal(requests.length, 2);
  assert.equal(requests[0].method, "POST");
  assert.equal(requests[0].url.pathname, "/build/prop");
  assert.equal(requests[0].url.searchParams.get("rotation"), "-22.5");
  assert.equal(requests[1].url.href, requests[0].url.href);
  assert.equal((await place()).isError, true);
  assert.equal((await place()).isError, true);
  assert.equal(requests.length, 4);
});

test("ground props have their own search category and validated placement", async t => {
  const { client, requests } = await openBridge(t);
  await client.callTool({ name: "cs2_find_prefabs", arguments: { category: "prop", query: "Pot" } });
  assert.equal(requests[0].url.searchParams.get("category"), "prop");
  const invalid = await client.callTool({ name: "cs2_place_prop",
    arguments: { prefab: "FlowerPot01", x: 0, z: -8000 } });
  assert.ok(invalid.isError);
  assert.equal(requests.length, 1);
});

test("cell details include pagination and can request overlapping records", async t => {
  const { client, requests } = await openBridge(t, () => [200, { uniqueVisible: 12, matched: 48, cells: [] }]);
  const args = { x: -1236, z: -3740, radius: 13, includeOverlaps: true, limit: 10, offset: 20 };
  const result = await client.callTool({ name: "cs2_zoning_cells", arguments: args });
  assert.ok(!result.isError);
  assert.equal(requests[0].method, "GET");
  assert.equal(requests[0].url.pathname, "/city/zoning/cells");
  const p = requests[0].url.searchParams;
  assert.equal(p.get("detail"), "true");
  for (const [k, v] of Object.entries(args)) assert.equal(p.get(k), String(v));
  for (const value of [{ limit: 0 }, { radius: 3000 }, { offset: -1 }]) {
    const invalid = await client.callTool({ name: "cs2_zoning_cells", arguments: { ...args, ...value } });
    assert.equal(invalid.isError, true);
  }
  assert.equal(requests.length, 1);
});

test("placement previews never send a real placement to a legacy bridge", async t => {
  const { client, requests } = await openBridge(t, () => [404, { error: "unsupported preview" }]);
  const args = { prefab: "JP_ResidentialLow01_L1_2x2", x: -1212, z: -3804, rotation: 180, dryRun: true };
  const response = await client.callTool({ name: "cs2_place_building", arguments: args });
  assert.equal(response.isError, true);
  assert.equal(requests.length, 1);
  assert.equal(requests[0].url.pathname, "/build/place/preview");
  assert.equal(requests[0].url.searchParams.get("rotation"), "180");
  assert.equal(requests[0].method, "POST");
});

test("save completion, busy queue and IO failures do not trigger duplicate saves", async t => {
  const responses = [
    [200, { saved: true, saving: false, name: "Test City" }],
    [409, { error: "save/load already in progress; no save was started" }],
    [500, { error: "save failed (IOException)" }],
  ];
  const { client, requests } = await openBridge(t, () => responses.shift() ?? [500, {}]);
  const save = () => client.callTool({ name: "cs2_save_game", arguments: { name: "Test City" } });
  const result = JSON.parse((await save()).content[0].text);
  assert.ok(result.saved && !result.saving);
  assert.match((await save()).content[0].text, /no save was started/);
  assert.match((await save()).content[0].text, /IOException/);
  assert.equal(requests.length, 3);
  for (const { url, method } of requests) {
    assert.equal(url.pathname, "/game/save");
    assert.equal(url.searchParams.get("name"), "Test City");
    assert.equal(method, "POST");
  }
});

test("roadside previews forward orientation and preserve a zone rejection reason", async t => {
  const { client, requests } = await openBridge(t, () => [200, {
    dryRun: true, valid: false, reasons: ["no front road"], zoning: { required: true, frontRoadside: false },
  }]);
  const response = await client.callTool({ name: "cs2_place_roadside", arguments: {
    prefab: "JP_ResidentialLow01_L1_2x2", road: { index: 100, version: 1 }, side: "left", t: 0.55, dryRun: true,
  } });
  const preview = JSON.parse(response.content[0].text);
  assert.ok(!response.isError && !preview.valid && !preview.zoning.frontRoadside);
  const params = requests[0].url.searchParams;
  assert.equal(params.get("dryRun"), "true");
  assert.equal(params.get("road"), "100:1");
  assert.equal(params.get("side"), "left");
  assert.equal(params.get("t"), "0.55");
});

test("zoning tools validate and forward rectangle, square and overwrite options", async (t) => {
  const { client, requests } = await openBridge(t);
  const rectangle = await client.callTool({ name: "cs2_zone_area", arguments: {
    zone: "Residential Low", x1: 0, z1: 8, x2: 32, z2: 40, overwrite: false,
  } });
  assert.ok(!rectangle.isError, JSON.stringify(rectangle));
  assert.equal(requests[0].method, "POST");
  assert.equal(requests[0].url.searchParams.get("zone"), "Residential Low");
  assert.equal(requests[0].url.searchParams.get("x1"), "0");
  assert.equal(requests[0].url.searchParams.get("z2"), "40");
  assert.equal(requests[0].url.searchParams.get("overwrite"), "false");
  assert.ok(!requests[0].url.searchParams.has("x"));

  const partial = await client.callTool({ name: "cs2_zone_area", arguments: {
    zone: "Residential Low", x: 0, z: 0, x1: 8,
  } });
  assert.equal(partial.isError, true);
  assert.equal(requests.length, 1);

  const missing = await client.callTool({ name: "cs2_zone_area", arguments: { zone: "None" } });
  assert.equal(missing.isError, true);
  assert.equal(requests.length, 1);

  await client.callTool({ name: "cs2_zone_area", arguments: { zone: "None", x: 0, z: 0, radius: 32 } });
  assert.equal(requests[1].url.searchParams.get("radius"), "32");
  assert.equal(requests[1].url.searchParams.get("zone"), "None");
  const tools = await client.listTools();
  const zoning = tools.tools.find((tool) => tool.name === "cs2_zone_area");
  assert.match(zoning.description, /square/);
  assert.ok(!zoning.inputSchema.required.includes("x"));
});

test("PR 4 tools preserve POST mutations, GET diagnostics, encoding and dry runs", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };
  let request = await call("cs2_resource_tax", { resource: "Minerals", rate: -10 });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("rate"), "-10");
  const count = requests.length;
  const invalid = await client.callTool({ name: "cs2_resource_tax", arguments: { rate: -10 } });
  assert.equal(invalid.isError, true);
  assert.equal(requests.length, count);

  request = await call("cs2_create_route", { type: "airplane", cargo: true,
    stops: [{ index: 1, version: 2 }, { index: 3, version: 4 }], name: "Airport + Cargo" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("name"), "Airport + Cargo");
  assert.equal(request.url.searchParams.get("stops"), "1:2;3:4");

  request = await call("cs2_connect_road", { prefab: "Small Road", x1: 0, z1: 0, x2: 80, z2: 0, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("dryRun"), "true");

  request = await call("cs2_build_grid", { x0: 0, z0: 0, x1: 80, z1: 80, dx: 40, dz: 40,
    minor: "Small Road", force: true, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("dryRun"), "true");
  assert.equal(request.url.searchParams.get("force"), "true");
  assert.equal((await call("cs2_grid_status", {})).method, "GET");
  assert.equal((await call("cs2_tool_status", {})).method, "GET");
  assert.equal((await call("cs2_specialized_area", { list: true })).method, "GET");

  const tools = await client.listTools();
  for (const name of ["cs2_popups", "cs2_wait_simulation", "cs2_zone_area", "cs2_build_grid",
    "cs2_district_detail", "cs2_replace_net", "cs2_specialized_area", "cs2_create_route", "cs2_tool_status"]) {
    assert.ok(tools.tools.some((tool) => tool.name === name), `Missing tool: ${name}`);
  }
});

test("Placemaker discovery follows the current city and fails closed on legacy or malformed replies", async t => {
  let state = [404, {}];
  let gameMode = "Game";
  const { client, requests } = await openBridge(t, () => [200, { gameMode, isLoading: false }], () => state);
  const invoke = (name, args = {}) => client.callTool({ name: "cs2_" + name, arguments: args });
  const available = async () => {
    const { tools } = await client.listTools();
    assert.ok(tools.some(t => t.name === "cs2_ping"));
    return tools.filter(t => t.name.startsWith("cs2_placemaker_")).map(t => t.name);
  };
  assert.deepEqual(await available(), []);
  state = [200, { active: true }];
  await invoke("ping");
  assert.ok((await available()).includes("cs2_placemaker_outgrow"));
  gameMode = "MainMenu";
  await invoke("ping");
  assert.deepEqual(await available(), []);
  gameMode = "Game";
  for (state of [[200, { active: false }], [200, { active: "true" }], [503, { active: true }]]) {
    await invoke("ping");
    assert.deepEqual(await available(), []);
    const r = await invoke("placemaker_outgrow", { action: "enable", dryRun: false });
    assert.ok(r.isError);
  }
  assert.ok(requests.every(r => r.url.pathname === "/ping"));
});

test("Each mod exposes its controls only in a ready city with its own systems active", async t => {
  let status = {};
  let gameMode = "Game";
  const { client, requests } = await openBridge(t, () => [200, { gameMode, isLoading: false }], () => [200, status]);
  const controls = {
    placemaker: ["editor", "editor_action", "polish", "edit_polish", "studio_panel", "edit_studio_panel",
      "settings", "set_settings", "maintenance", "bindings", "set_binding"],
    platter: ["controls", "set_controls", "action", "bindings", "set_binding"],
  };
  for (const [active, platter, mode] of [[false, true, "Game"], [true, false, "Game"],
    [true, true, "Game"], [true, true, "MainMenu"], [false, false, "Game"]]) {
    status = { active, platter, platterLots: true };
    gameMode = mode;
    await client.callTool({ name: "cs2_ping", arguments: {} });
    const names = new Set((await client.listTools()).tools.map(tool => tool.name));
    for (const [mod, list] of Object.entries(controls)) {
      const expected = mode === "Game" && (mod === "platter" ? platter : active);
      for (const suffix of list) {
        const name = "cs2_" + mod + "_" + suffix;
        assert.equal(names.has(name), expected, name);
      }
    }
    assert.equal(names.has("cs2_platter_lots"), mode === "Game" && active && platter);
  }
  assert.ok(requests.every(r => r.url.pathname === "/ping"));
});

test("Placemaker project geometry, settings, features and markers use a single preview POST", async t => {
  const { client, requests } = await openBridge(t, undefined, () => [200, { active: true }]);
  const project = args => client.callTool({ name: "cs2_placemaker_project", arguments: args });
  const args = {
    recipe: "park", points: [{ x: -5, z: 0 }, { x: 90, z: 0 }, { x: 80, z: 90 }],
    seed: 9, markers: [{ kind: "main", x: 5, z: 0 }], settings: { lighting: "feature", benches: true },
    layers: [{ action: "feature", layer: "kiosk", enabled: true }],
  };
  assert.ok(!(await project(args)).isError);
  assert.equal(requests[0].method, "POST");
  assert.equal(requests[0].url.pathname, "/build/placemaker/project");
  const p = requests[0].url.searchParams;
  assert.equal(p.get("dryRun"), "true");
  assert.equal(p.get("points"), "-5,0;90,0;80,90");
  for (const key of ["settings", "markers", "layers"]) assert.deepEqual(JSON.parse(p.get(key)), args[key]);
  for (const extra of [{ seed: -1 }, { points: [] }, { type: "park" }, { picks: [{ road: "20:1" }] }])
    assert.ok((await project({ ...args, ...extra })).isError);
  assert.equal(requests.length, 1);
  const picks = [{ road: "32:5", t: 1 }];
  await project({ recipe: "intersection", picks });
  assert.deepEqual(JSON.parse(requests[1].url.searchParams.get("picks")), picks);
  assert.equal(requests[1].url.searchParams.has("points"), false);
});

test("Placemaker uses versioned targets and never replays a rejected change", async t => {
  const { client, requests } = await openBridge(t, r => r.method === "POST" && r.url.searchParams.get("dryRun") === "false"
    ? [409, { error: "Placemaker is inactive or not ready in this city" }] : [200, {}], () => [200, { active: true }]);
  const run = (name, args) => client.callTool({ name: "cs2_placemaker_" + name, arguments: args });
  const lots = ["123:1", "200:9"];
  await run("lots", { lots, controls: true });
  assert.equal(requests[0].method, "GET");
  assert.equal(requests[0].url.searchParams.get("lots"), lots.join(","));
  assert.ok((await run("outgrow", { action: "apply" })).isError);
  assert.ok((await run("group", { group: 1, action: "remove", dryRun: false })).isError);
  assert.ok((await run("outgrow", { action: "autoOn", lots })).isError);
  assert.ok((await run("group", { group: 1, record: "1:9", action: "edit", seed: 1, dryRun: false })).isError);
  assert.equal(requests.length, 1);
  for (const [name, args] of [
    ["outgrow", { lots, action: "apply", look: "plaza" }],
    ["group", { group: 1, record: "123:1", action: "rename", name: "Test Plaza" }],
    ["studio", { action: "road", paint: "starter-asphalt", roads: lots }],
  ]) {
    assert.ok(!(await run(name, args)).isError);
    assert.equal(requests.at(-1).url.searchParams.get("dryRun"), "true");
    assert.ok((await run(name, { ...args, dryRun: false })).isError);
    assert.equal(requests.at(-1).method, "POST");
    assert.equal(requests.at(-1).url.pathname, "/build/placemaker/" + name);
  }
  assert.equal(requests.length, 7);
});
