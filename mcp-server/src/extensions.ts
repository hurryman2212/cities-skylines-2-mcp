import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";

export type Extension = (
  server: McpServer,
  bridgeJson: (path: string, timeoutMs?: number) => Promise<unknown>,
  jsonResult: (payload: unknown) => CallToolResult,
  errorResult: (err: unknown) => CallToolResult,
) => void;
