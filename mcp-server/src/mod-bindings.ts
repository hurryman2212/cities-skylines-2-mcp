import type { RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import type { Extension } from "./extensions.js";

const actions = {
  platter: ["PlatterOpenPanel", "PlatterToggleRender", "PlatterToggleSpawn", "PlatterDepthIncreaseAction",
    "PlatterDepthDecreaseAction", "PlatterWidthIncreaseAction", "PlatterWidthDecreaseAction"],
  placemaker: ["ToggleTool", "Primary", "Undo", "Redo", "RedoAlt"],
} as const;
const key = z.enum([
  "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
  "Digit0", "Digit1", "Digit2", "Digit3", "Digit4", "Digit5", "Digit6", "Digit7", "Digit8", "Digit9",
  "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
  "Space", "Enter", "Tab", "Backquote", "Quote", "Semicolon", "Comma", "Period", "Slash", "Backslash",
  "LeftBracket", "RightBracket", "Minus", "Equals", "LeftArrow", "RightArrow", "UpArrow", "DownArrow",
  "Backspace", "PageDown", "PageUp", "Home", "End", "Delete", "NumpadEnter", "NumpadDivide", "NumpadMultiply",
  "NumpadPlus", "NumpadMinus", "NumpadPeriod", "NumpadEquals", "Numpad0", "Numpad1", "Numpad2", "Numpad3", "Numpad4",
  "Numpad5", "Numpad6", "Numpad7", "Numpad8", "Numpad9", "OEM1", "OEM2", "OEM3", "OEM4", "OEM5",
]);

export function registerModBindings(
  mod: keyof typeof actions, ...[server, bridgeJson, json, error]: Parameters<Extension>
): RegisteredTool[] {
  const path = "/" + mod + "/bindings";
  const read = server.registerTool("cs2_" + mod + "_bindings", {
    description: "Read the current " + mod + " keyboard shortcuts, conflicts, factory defaults and supported keys. " +
      "Only registered game bindings are read.",
    inputSchema: {}, annotations: { readOnlyHint: true },
  }, async () => {
    try { return json(await bridgeJson(path)); }
    catch (err) { return error(err); }
  });
  const set = server.registerTool("cs2_" + mod + "_set_binding", {
    description: "Preview or change one " + mod + " keyboard shortcut through the game. This preference can affect other cities. " +
      "Supply key or reset=true to restore its factory default. Conflicting shortcuts are refused.",
    inputSchema: {
      action: z.enum(actions[mod]),
      key: key.optional(),
      modifiers: z.array(z.enum(["ctrl", "alt", "shift"])).max(3).optional()
        .describe("Omit to preserve current modifiers, or pass [] for the key alone."),
      reset: z.boolean().optional(),
      dryRun: z.boolean().optional().describe("Defaults to true. Set false to change this shortcut."),
    },
  }, async ({ action, key, modifiers, reset = false, dryRun = true }) => {
    if (reset ? key !== undefined || modifiers !== undefined : !key)
      return error(new Error("Supply either key and optional modifiers, or reset=true alone"));
    if (modifiers && new Set(modifiers).size !== modifiers.length)
      return error(new Error("Duplicate keyboard modifier"));
    if (modifiers?.includes("alt") && (key === "Tab" || key === "F4" || (modifiers.includes("ctrl") && key === "Delete")))
      return error(new Error("Reserved system shortcut"));
    try {
      const body = JSON.stringify({ action, key, modifiers, reset, dryRun });
      return json(await bridgeJson("/build" + path, undefined, body));
    } catch (err) { return error(err); }
  });
  return [read, set];
}
