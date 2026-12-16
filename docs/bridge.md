# Propose a task from an MCP client

AirPilot exposes one optional tool, `airpilot_propose`. It sends a line of text to an idle AirPilot window on the same PC. The person at the keyboard can edit it, discard it or submit it in Preview. The MCP client receives a queue acknowledgement only. It cannot see the window list, the desktop, app settings or task results.

1. Open AirPilot and enable **Allow local MCP proposals for manual review** in Settings.
2. Configure your MCP client to launch the console program over stdio. Use the actual path to your extracted copy.

```json
{
  "mcpServers": {
    "airpilot": {
      "command": "C:\\Apps\\AirPilot\\AirPilot.Mcp.exe",
      "args": []
    }
  }
}
```

3. Call `airpilot_propose` with `{"text":"Highlight Notes"}` or `{"text":"高亮备注"}`. Return to AirPilot, check the proposed text and the target, and submit it yourself.

The bridge rejects proposals when disabled, when the app is busy or when an existing draft would be overwritten. It accepts a single line with up to 1,024 UTF-16 units. It excludes hidden formatting and control characters. A local Windows named pipe restricts delivery to the current account and desktop session. Other processes running as you can also submit proposals. Treat each proposal as untrusted. Disable the setting when finished.

The console uses UTF-8 newline-delimited JSON-RPC. It supports [MCP discovery](https://modelcontextprotocol.io/specification/2026-07-28/server/discover) and the older [initialize handshake](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle). It never opens a network listener. Requests over 64 KiB are rejected. If the desktop is unavailable, start AirPilot and enable the bridge, then check the draft before retrying.

Run `.\tests\BridgeTests.ps1` with the GUI bridge disabled. It exercises real subprocess stdio and pipe traffic against a test-only queue, including rejected requests, Unicode and disabled delivery.

## 本机提案

在设置中勾选「允许本机 MCP 请求进入审批队列」，按上面的配置把路径换成实际的控制台程序位置。提案只会进入空闲窗口的预览输入框，必须由用户核对并提交。客户端无法借此读取屏幕、批准动作或取得运行结果。同一 Windows 账户的其他进程也能提出建议，请逐条核对，用完后关闭。
