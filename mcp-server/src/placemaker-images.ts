import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { constants } from "node:fs";
import { open, realpath, stat } from "node:fs/promises";
import { homedir } from "node:os";
import { isAbsolute, join, relative, resolve, sep } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const maxBytes = 16 * 1024 * 1024;
const chunkBytes = 512 * 1024;
const signature = Buffer.from("89504e470d0a1a0a", "hex");

async function readImage(path: string) {
  // Only the stdio worker can read the local import directory. Never send a
  // client-supplied path to the game, which may be in a different filesystem.
  if (!/\.(png|jpe?g)$/i.test(path) || /[\x00-\x1f]/.test(path) || path.startsWith("\\\\") ||
      path.startsWith("//") || path.includes("://")) throw new Error("Expected a local PNG or JPEG file");
  const root = await realpath(process.env.CS2_MCP_IMAGE_DIR || join(homedir(), "Pictures"));
  function within(file: string) {
    const sub = relative(root, file);
    return !!sub && !isAbsolute(sub) && sub !== ".." && !sub.startsWith(".." + sep);
  }
  const file = resolve(root, path);
  if (!within(file)) throw new Error("Image must be inside the configured import directory");
  const canonical = await realpath(file);
  if (!within(canonical) || !/\.(png|jpe?g)$/i.test(canonical)) throw new Error("Invalid image path");
  const info = await stat(canonical);
  if (!info.isFile() || info.size <= 0 || info.size > maxBytes) throw new Error("Expected a regular image file up to 16 MiB");
  const handle = await open(canonical, constants.O_RDONLY | (constants.O_NOFOLLOW ?? 0) | (constants.O_NONBLOCK ?? 0));
  try {
    const opened = await handle.stat();
    if (!opened.isFile() || opened.ino !== info.ino || opened.dev !== info.dev || opened.size !== info.size)
      throw new Error("Image changed before opening");
    const result = Buffer.alloc(info.size);
    let offset = 0;
    while (offset < result.length) {
      const { bytesRead } = await handle.read(result, offset, result.length - offset, offset);
      if (bytesRead === 0) throw new Error("Truncated image");
      offset += bytesRead;
    }
    return result;
  } finally {
    await handle.close();
  }
}

function decodeImage(data: string) {
  const raw = data.replace(/^data:image\/(?:png|jpeg|jpg);base64,/i, "");
  if (raw.length % 4 !== 0 || raw.length > 4 * Math.ceil(maxBytes / 3) || !/^[A-Za-z0-9+/]+={0,2}$/.test(raw))
    throw new Error("Expected PNG or JPEG as standard base64 up to 16 MiB");
  const bytes = Buffer.from(raw, "base64");
  if (bytes.length > maxBytes || bytes.toString("base64") !== raw) throw new Error("Invalid or oversized image");
  return bytes;
}

export function registerPlacemakerImages(
  ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const list = server.registerTool("cs2_placemaker_images", {
    title: "List Placemaker Studio images",
    description: "List available local and built-in image IDs. Inspect a file's dimensions, readiness and reduced " +
      "city copy size. Use a ready image in cs2_placemaker_edit_material. No original image bytes are returned.",
    inputSchema: {
      image: z.string().min(1).max(160).optional(),
      limit: z.number().int().min(1).max(100).optional(), offset: z.number().int().nonnegative().optional(),
    },
    annotations: { readOnlyHint: true },
  }, async args => {
    const query = new URLSearchParams();
    for (const [key, value] of Object.entries(args)) if (value !== undefined) query.set(key, String(value));
    try {
      return json(await bridgeJson("/placemaker/images" + (query.size ? "?" + query.toString().replace(/\+/g, "%20") : "")));
    } catch (err) { return error(err); }
  });

  const upload = server.registerTool("cs2_placemaker_import_image", {
    title: "Import PNG or JPEG into Placemaker Studio",
    description: "Validate an image or import it to the shared library. Choose path or base64. " +
      "Maximum 16 MiB, 8192 pixels per side and 25 million pixels. Preview by default. " +
      "With dryRun=false use the returned image ID for picture paint or a picture decal layer. Keep the original file.",
    inputSchema: {
      path: z.string().min(1).max(4096).optional().describe("A file within CS2_MCP_IMAGE_DIR on the MCP host, default ~/Pictures."),
      base64: z.string().min(1).max(4 * Math.ceil(maxBytes / 3) + 32).optional().describe("Base64 bytes or a PNG/JPEG data URI."),
      dryRun: z.boolean().optional().describe("Defaults to true. Set false to copy a validated image into Placemaker."),
    },
  }, async ({ path, base64, dryRun = true }) => {
    try {
      if (!!path === !!base64) throw new Error("Specify exactly one of path or base64");
      const bytes = path ? await readImage(path) : decodeImage(base64!);
      if (!bytes.subarray(0, 8).equals(signature) && bytes.subarray(0, 3).toString("hex") !== "ffd8ff")
        throw new Error("Expected PNG or JPEG image data");
      const deadline = Date.now() + 35_000;
      let upload: string | undefined, offset = 0;
      for (;;) {
        const left = deadline - Date.now();
        if (left <= 0) throw new Error("Image import timed out. Check cs2_placemaker_images before retrying");
        const part = bytes.subarray(offset, offset + chunkBytes);
        const body = JSON.stringify({ upload, offset, length: bytes.length, dryRun,
          data: part.length ? part.toString("base64") : undefined });
        const result = await bridgeJson("/build/placemaker/image", Math.min(left, 12_000), body) as
          { pending?: boolean; upload?: string; offset?: number; dryRun?: boolean; imported?: boolean; image?: string };
        offset += part.length;
        if (result?.pending === false && offset === bytes.length && result.dryRun === dryRun &&
            (dryRun ? result.imported === false : result.imported === true && !!result.image)) return json(result);
        if (result?.pending !== true || !result.upload || (upload && upload !== result.upload) || result.offset !== offset)
          throw new Error("Unexpected image transfer response. Check the library before retrying");
        upload = result.upload;
        if (offset === bytes.length) await delay(140);
      }
    } catch (err) { return error(err); }
  });
  return [list, upload];
}
