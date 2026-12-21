# AGENTS.md — Operational Rules for AI Agents

This repository provides **Cities: Skylines II MCP** (`CS2MCP.Bridge` + `mcp-server`) together with two optional companion HTTP bridges (`RoundaboutBridge` and `UpgradeBridge`) so AI agents can inspect, plan, and build inside a running **Cities: Skylines II** session.

> Upstream source: Extended from [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (Apache-2.0), including `CreateDefinitions.cs` ported from [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2) (© algernon).

Read [docs/AI_AGENT_GUIDE.md](docs/AI_AGENT_GUIDE.md) for full workflows, endpoint schemas, and geometry conventions.

---

## 1. Service Topology & Ports

| Component | Transport / Address | Role | Required |
|---|---|---|---|
| `mcp-server` (`dist/index.js`) | MCP over `stdio` | Exposes **84 `cs2_*` tools** to MCP clients | Yes |
| `CS2MCP.Bridge` (in-game mod) | `http://127.0.0.1:8642` (override via `CS2MCP_PORT` / `CS2_BRIDGE_URL`) | Primary read/write HTTP bridge inside CS2 | Yes |
| `bridges/RoundaboutBridge` (optional mod) | `http://127.0.0.1:8643` | Junction inspection + roundabout preset add/remove | Optional |
| `bridges/UpgradeBridge` (optional mod) | `http://127.0.0.1:8644` | Building upgrade/sub-building catalog + placement | Optional |

Loopback-only HTTP (`127.0.0.1` / `localhost`). Set `CS2MCP_TOKEN` (sent via `X-CS2MCP-Token`) if running shared-secret auth.

---

## 2. Mandatory Pre-Flight Checklist

Always run this sequence before issuing city mutations:

1. `cs2_ping` — verify `ok: true`, `isLoading: false`, and check `features` (expect `"cubicNetworkCurves"` and `"roadGraphBezierControls"`).
2. `cs2_game_state` — verify `gameMode == "Game"` before mutating a city.
3. `cs2_popups` — milestone/tutorial popups can block simulation advancement; dismiss with `cs2_dismiss_popups` or auto-dismiss via `cs2_set_popups`.
4. `cs2_set_simulation` (`paused: true`) — pause simulation before large road/track/building edits so agents and traffic do not mutate networks mid-build.
5. `cs2_save_game` — create a named backup save before major structural changes (never save while a `cs2_build_grid` job is running).

---

## 3. Critical Behavioral Rules

- **Verify prefabs first:** Never guess internal asset names. Query `cs2_find_prefabs` and `cs2_prefab_info` (or companion `/prefabs`, `/upgrades`) before building.
- **Dry-run before committing:** Pass `dryRun: true` whenever available (`cs2_connect_road`, `cs2_build_grid`, `cs2_replace_net`, `cs2_place_roadside`, `cs2_place_shoreline`, `cs2_specialized_area`, `POST /roundabout`, `POST /upgrade/place`).
- **One async tool operation at a time:** In-game tool systems execute over simulation/tool frames. Do not fire concurrent mutations to `cs2_build_road`, `cs2_connect_road`, `cs2_place_transit_stop`, `cs2_create_transit_line`, or `cs2_build_grid` (wait for completion; handle HTTP `409` busy responses by pausing/retrying cleanly, never blindly looping on unknown road results).
- **Re-query entity IDs after edits:** Road/network edits regenerate nearby segments and nodes, invalidating prior `index:version` handles. Refresh with `cs2_road_graph`, `cs2_list_roads`, `cs2_list_buildings`, or `cs2_list_transit_stops`.
- **Inspect underground & multi-layer conflicts:** When planning tunnels or transit (`cs2_plan_metro_route`), call `cs2_road_graph` with `allNets: true` along the full corridor to detect buried highways, pipelines, tracks, and station platforms.
- **Respect junction control and wide-road geometry:** `cs2_set_junction_control` recreates junctions; test visually after applying. When using `RoundaboutBridge` on arterials wider than `44m` (`exceedsSafeWidth: true`), avoid forcing roundabouts unless intersection geometry has been validated.
- **Always verify results in-world:** After mutations, run `cs2_notifications`, `cs2_traffic` / `cs2_vehicles`, or `cs2_screenshot`, unpause briefly (`cs2_wait_simulation` or `cs2_run_simulation`) to confirm pathfinding and vehicle spawning, and pause cleanly afterward when finished.

---

## 4. Repository Development Rules

If you are modifying code in this repository rather than playing a city:

- Build all C# mods without touching local user AppData during CI/verification using `-p:SkipDeploy=true`:
  ```powershell
  dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release -p:SkipDeploy=true
  dotnet build bridges/RoundaboutBridge/RoundaboutBridge.csproj -c Release -p:SkipDeploy=true
  dotnet build bridges/UpgradeBridge/UpgradeBridge.csproj -c Release -p:SkipDeploy=true
  ```
- Run MCP server tests and offline PowerShell regressions after TypeScript or planning logic changes:
  ```powershell
  cd mcp-server && npm test
  pwsh -File tests/bridge-regressions.ps1
  ```
- Keep C# HTTP servers strictly loopback-bound (`IPAddress.Loopback`), enforce `POST` on mutating endpoints, and never hardcode user-specific drive letters or `Users\<name>` paths in `.csproj` files.
