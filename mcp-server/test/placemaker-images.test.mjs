import test from "node:test";
import assert from "node:assert/strict";
import { mkdtemp, mkdir, rm, symlink, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { registerPlacemaker } from "../dist/placemaker.js";

const png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAFUlEQVQI12P8//8/AwMDEwMDA4ICADkbAwPRhX8nAAAAAElFTkSuQmCC";
async function session(t, reply) {
  let active = true;
  const calls = [];
  const server = new McpServer({ name: "test", version: "1" });
  const client = new Client({ name: "test", version: "1" });
  const refresh = registerPlacemaker(server, async (path, timeout, body) => {
    if (path === "/placemaker/status") return { active };
    const packet = body ? JSON.parse(body) : undefined;
    calls.push({ path, packet });
    return reply?.(path, packet) ?? {};
  }, value => ({ content: [{ type: "text", text: JSON.stringify(value) }] }),
    err => ({ isError: true, content: [{ type: "text", text: err.message }] }));
  await refresh();
  const [a, b] = InMemoryTransport.createLinkedPair();
  t.after(async () => { await client.close(); await server.close(); });
  await server.connect(a);
  await client.connect(b);
  return {
    run: (name, args) => client.callTool({ name: "cs2_placemaker_" + name, arguments: args }),
    disable: async () => { active = false; await refresh(); },
    calls,
  };
}

test("image transfer preserves bytes and mode, handles asynchronous validation and hides with Placemaker", async t => {
  const chunks = [];
  let offset = 0;
  const { run, calls, disable } = await session(t, (path, p) => {
    assert.equal(path, "/build/placemaker/image");
    assert.equal(p.offset, offset);
    assert.equal(p.dryRun, false);
    assert.equal(p.upload, offset === 0 ? undefined : "test-transfer");
    if (!p.data) return { pending: false, dryRun: false, imported: true, image: "ready.png" };
    assert.ok(Buffer.byteLength(JSON.stringify(p)) < 1024 * 1024);
    const bytes = Buffer.from(p.data, "base64");
    chunks.push(bytes);
    offset += bytes.length;
    return { pending: true, upload: "test-transfer", offset };
  });
  // Transport fixture only. Actual PNG validation is covered by the managed suite.
  const input = Buffer.concat([Buffer.from(png, "base64"), Buffer.alloc(1200 * 1024, 3)]);
  const r = await run("import_image", { base64: "data:image/png;base64," + input.toString("base64"), dryRun: false });
  assert.ok(!r.isError);
  assert.equal(JSON.parse(r.content[0].text).image, "ready.png");
  assert.deepEqual(Buffer.concat(chunks), input);
  assert.equal(calls.length, 4);
  await disable();
  assert.ok((await run("images", {})).isError);
  assert.ok((await run("import_image", { base64: png })).isError);
  assert.equal(calls.length, 4);
});

test("local imports stay within the configured directory, including symlinks, and default to preview", async t => {
  const parent = await mkdtemp(join(tmpdir(), "cs2-pictures-"));
  const dir = join(parent, "input");
  const old = process.env.CS2_MCP_IMAGE_DIR;
  t.after(async () => {
    if (old === undefined) delete process.env.CS2_MCP_IMAGE_DIR; else process.env.CS2_MCP_IMAGE_DIR = old;
    await rm(parent, { recursive: true, force: true });
  });
  await mkdir(dir);
  process.env.CS2_MCP_IMAGE_DIR = dir;
  await writeFile(join(dir, "그림 1.png"), Buffer.from(png, "base64"));
  await writeFile(join(parent, "other.png"), Buffer.from(png, "base64"));
  await writeFile(join(dir, "fake.jpg"), "text");
  const { run, calls } = await session(t, () => ({ pending: false, dryRun: true, imported: false }));
  assert.ok(!(await run("import_image", { path: "그림 1.png" })).isError);
  assert.equal(calls[0].packet.dryRun, true);
  assert.equal(calls[0].packet.data, png);
  assert.ok(!("path" in calls[0].packet));
  for (const args of [{}, { path: "fake.jpg" }, { base64: "invalid!" }, { path: "https://example.org/p.png" },
    { path: "../other.png" }, { path: join(parent, "other.png") }, { path: "그림 1.png", base64: png }])
    assert.ok((await run("import_image", args)).isError);
  if (process.platform !== "win32") {
    await symlink(join(parent, "other.png"), join(dir, "link.png"));
    assert.ok((await run("import_image", { path: "link.png" })).isError);
  }
  assert.equal(calls.length, 1);
});

test("invalid transfer acknowledgement does not replay an image or leak a filename", async t => {
  const { run, calls } = await session(t, () => ({ pending: true, offset: 1, upload: "bad" }));
  assert.ok((await run("import_image", { base64: png })).isError);
  assert.equal(calls.length, 1);
  await run("images", { image: "가 나+1.jpg", offset: 2, limit: 3 });
  assert.equal(new URL(calls[1].path, "http://localhost").searchParams.get("image"), "가 나+1.jpg");
});

test("image paints, layers and Decal Maker retain the exact library reference", async t => {
  const { run, calls } = await session(t);
  const image = "구름 1+2.jpg";
  const paint = { action: "create", name: "Clouds", kind: "picture", values: { image, sizeM: 4 } };
  const decal = { action: "create", name: "Cloud decal", kind: "decal",
    layers: [{ kind: "picture", values: { image, opacity: 75 } }] };
  for (const args of [paint, decal]) {
    assert.ok(!(await run("edit_material", args)).isError);
    assert.deepEqual(calls.at(-1).packet, { ...args, dryRun: true });
  }
  const makerSettings = { image, contrast: 50, cutPicks: "0.1,0.2" };
  await run("studio", { action: "decal", decal: "maker:picture/picture", x: -10, z: 50, makerSettings });
  const params = new URL(calls.at(-1).path, "http://localhost").searchParams;
  assert.equal(params.get("dryRun"), "true");
  assert.deepEqual(JSON.parse(params.get("makerSettings")), makerSettings);
});

test("a rendered picture is submitted once and only its ticket is polled", async t => {
  const ticket = "1".repeat(32);
  const { run, calls } = await session(t, path => path.includes("ticket=")
    ? { accepted: true, source: "d-demo" } : { pictureJob: ticket });
  const args = { action: "decal", decal: "d-demo", x: 5, z: 7 };
  await run("studio", args);
  assert.equal(calls.length, 1);
  const reply = await run("studio", { ...args, dryRun: false });
  assert.equal(JSON.parse(reply.content[0].text).accepted, true);
  assert.equal(calls.length, 3);
  assert.equal(calls.at(-1).path, "/build/placemaker/studio/picture?ticket=" + ticket);
});
