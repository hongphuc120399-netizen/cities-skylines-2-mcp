# Cities: Skylines II MCP (`cities-skylines-2-mcp`)

[Tiếng Việt](README.md) | **English** | [简体中文 (Upstream)](README.CHS.md)

Turn your **AI Coding Agent** (Antigravity, Claude Code, Cursor, Codex, Windsurf, etc.) into an assistant that can **inspect the map, diagnose traffic, plan layouts, and build directly** inside a live **Cities: Skylines II** session.

> ⭐ **Support the Original Author:** If you find this project useful, please visit and **give a Star (★)** to the original author's repository at [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (and [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2)) to support their work!  
> **Upstream Source:** Extended from [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (Apache-2.0).

---

## Quick Start for Non-Technical Players (Let Your Coding Agent Install It!)

You **don't** need to know how to code or manually edit JSON configs. If you have **Cities: Skylines II** (PC/Steam) and an **AI Coding Agent** (Antigravity, Claude Code, Cursor, Codex, etc.), just do these **2 copy-paste steps**:

### Step 1: Send this prompt to your Coding Agent so it installs everything automatically

```text
Read https://github.com/hongphuc120399-netizen/cities-skylines-2-mcp (start with README.EN.md, AGENTS.md, and docs/AI_AGENT_GUIDE.md), then install and set up everything for Cities: Skylines II on this machine:
1. Check whether .NET SDK, Node.js (>= 18), and the Cities: Skylines II game directory are available (guide me briefly if anything is missing).
2. Clone the repository, build and deploy CS2MCP.Bridge into the game's Mods folder (and optionally build RoundaboutBridge and UpgradeBridge under bridges/ for roundabout and building-upgrade automation).
3. Build mcp-server (npm install && npm run build).
4. Configure the MCP server entry pointing to mcp-server/dist/index.js for your own agent environment and tell me when I should launch or restart the game.
```

### Step 2: Launch Cities: Skylines II, load your city save, and send this prompt

```text
Read AGENTS.md and docs/AI_AGENT_GUIDE.md, then test game connectivity with cs2_ping and cs2_popups.
Inspect the city baseline first and summarize any current issues before building or changing anything. Always pause and save a backup before major edits.
```

<details>
<summary>More copy-paste prompts once connected (click to expand)</summary>

**Safe infrastructure / traffic / expansion task:**
```text
Follow AGENTS.md and docs/AI_AGENT_GUIDE.md:
1. Pause the simulation and create a backup save before editing.
2. Inspect exact prefabs, terrain, and the road/net graph (set allNets=true for underground tracks or metro).
3. Test with dryRun=true first wherever supported.
4. Execute sequentially to [describe your goal: e.g. "expand metro coverage / relieve junction congestion / zone a new neighborhood"], verify with cs2_notifications, cs2_traffic, and cs2_screenshot, then pause again.
```

**Enabling companion bridges (`8643` / `8644`) if installed:**
```text
Alongside the main cs2 MCP server, two local HTTP companion bridges are running inside Cities: Skylines II:
- RoundaboutBridge: http://127.0.0.1:8643 (/ping, /prefabs, /junctions, POST /roundabout, POST /roundabout/remove)
- UpgradeBridge: http://127.0.0.1:8644 (/ping, /buildings/upgradeable, /upgrades, POST /upgrade/place)
Follow their usage rules in docs/AI_AGENT_GUIDE.md and always preview with dryRun=true before placing roundabouts or building upgrades.
```

</details>

---

## Technical Reference (For Coding Agents & Manual Setup)

### 1. Architecture & Extensions

```text
Coding Agent / MCP Client
   │
   ├── MCP (stdio) ──▶ mcp-server/dist/index.js (84 cs2_* tools + metro route planner)
   │                      │
   │                      ▼ HTTP http://127.0.0.1:8642
   │                   CS2MCP.Bridge (Primary in-game CS2 bridge mod)
   │
   └── Direct HTTP (optional companion mods for Coding Agents)
         ├── http://127.0.0.1:8643  RoundaboutBridge (junction inspect & roundabout preset add/remove)
         └── http://127.0.0.1:8644  UpgradeBridge    (discover & place building upgrades/sub-buildings)
```

| Path | Protocol / Port | Role |
|---|---|---|
| `CS2MCP.Bridge/` | HTTP `127.0.0.1:8642` | Primary in-game bridge using ECS queries & native `ToolSystem` validation (real city funds & collision checks) |
| `mcp-server/` | MCP (`stdio`) | TypeScript MCP server exposing **84 `cs2_*` tools** including `cs2_plan_metro_route` |
| `bridges/RoundaboutBridge/` | HTTP `127.0.0.1:8643` | *(Optional)* Inspect junctions and install/remove roundabout presets via `ObjectToolSystem` |
| `bridges/UpgradeBridge/` | HTTP `127.0.0.1:8644` | *(Optional)* Query upgradeable buildings, available sub-buildings/modules, and place validated upgrades |
| [`AGENTS.md`](AGENTS.md) | — | Concise operational rules & pre-flight checklist automatically read by AI Coding Agents |
| [`docs/AI_AGENT_GUIDE.md`](docs/AI_AGENT_GUIDE.md) | — | Detailed AI agent handbook (coordinates, curves, metro corridors, harbors, error recovery) |
| `tests/` | — | Offline regression checks (`mcp-server` + `tests/bridge-regressions.ps1`) |

**Key additions beyond upstream:**
- **Cubic Bezier Network Curves & Deeper Tunnels (`cubicNetworkCurves`):** `cs2_connect_road` (`/build/road/connect`) accepts cubic Bezier control points (`c1x`, `c1z`, `c2x`, `c2z`) alongside quadratic (`cx`, `cz`), plus extended `-50..+60 m` elevations on both `cs2_build_road` and `cs2_connect_road`.
- **Full Spline Control Points (`roadGraphBezierControls`):** `cs2_road_graph` (`/city/road-graph`) returns `control1` and `control2` alongside `start` and `end` 3D coordinates for every edge (including underground lines when `allNets=true`).
- **Orthogonal Metro Corridor Planner (`cs2_plan_metro_route`):** Non-mutating planner converting axis-aligned X/Z polylines into smooth 90-degree cubic Bezier turns (`424 m` default radius, `-50 m` default tunnel offset) and returning ordered `buildArgs` for `cs2_connect_road`.
- **Portable Companion Bridges (`RoundaboutBridge`, `UpgradeBridge`):** `.csproj` files auto-detect CS2 installation paths (`CS2_PATH`, `CSII_INSTALLATIONPATH`, or common Steam folders) with zero hardcoded local machine paths.

---

### 2. Manual Build & MCP Client Configuration

**Prerequisites:** Cities: Skylines II (PC / Steam) · .NET SDK (`net472`/`net48`) · Node.js >= 18.

#### Build & Deploy Mods into Game
By default, `.csproj` files resolve `GamePath` automatically and deploy DLLs into `%LOCALAPPDATA%Low\Colossal Order\Cities Skylines II\Mods\`:

```powershell
# Required primary bridge
dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release

# (Optional) Roundabout & building-upgrade companion bridges
dotnet build bridges/RoundaboutBridge/RoundaboutBridge.csproj -c Release
dotnet build bridges/UpgradeBridge/UpgradeBridge.csproj -c Release
```

Pass a custom game path or build without deploying into `Mods`:
```powershell
dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release -p:GamePath="D:\Games\Cities Skylines II" -p:SkipDeploy=true
```

#### Build the MCP Server
```bash
cd mcp-server
npm install
npm run build
```

#### Register the MCP Server (`stdio`) in Coding Agents
Replace `<PATH_TO_REPO>` with the absolute path to your `cities-skylines-2-mcp` clone:

- **Claude Code / `.mcp.json`** (or use [`.mcp.json`](.mcp.json) directly when opening this repository):
```json
{
  "mcpServers": {
    "cs2": {
      "command": "node",
      "args": ["<PATH_TO_REPO>/mcp-server/dist/index.js"]
    }
  }
}
```

- **Cursor / Antigravity / Claude Desktop** (`~/.cursor/mcp.json`, Antigravity MCP config, or `claude_desktop_config.json`):
```json
{
  "mcpServers": {
    "cities-skylines-2": {
      "command": "node",
      "args": ["<PATH_TO_REPO>/mcp-server/dist/index.js"],
      "env": {
        "CS2_BRIDGE_URL": "http://127.0.0.1:8642"
      }
    }
  }
}
```

- **OpenAI Codex CLI (`~/.codex/config.toml`):**
```toml
[mcp_servers.cs2]
command = "node"
args = ["<PATH_TO_REPO>/mcp-server/dist/index.js"]
```

*(Optional env vars in `mcp-server/.env.example`: `CS2_BRIDGE_URL`, `CS2MCP_PORT`, `CS2MCP_TOKEN`.)*

---

### 3. Complete 84 MCP Tools & Companion Endpoints

<details>
<summary>Inspect, Health & Camera (27 tools)</summary>

| Tool | Purpose |
|---|---|
| `cs2_ping` | Check bridge connectivity, game mode, loading status, and advertised `features` |
| `cs2_game_state` | Current mode (`MainMenu`/`Game`/`Editor`), paused state, speed, in-game date/time |
| `cs2_city_overview` | Population, treasury, income/expenses, happiness, employment summary |
| `cs2_demand` | RCI & storage building/company demand + positive/negative demand factors |
| `cs2_budget` | Detailed revenue and expense breakdown |
| `cs2_city_services` | Electricity, water/sewage, healthcare, education, police, fire, garbage, telecom capacity |
| `cs2_labor` | Workforce breakdown by education level and available jobs |
| `cs2_statistics` | Historical city metric time series |
| `cs2_notifications` | Active in-world warning icons and affected entities (`Pathfind Failed`, power, water, etc.) |
| `cs2_traffic` | Overall traffic flow, bottleneck alerts, and worst-performing segments |
| `cs2_vehicles` | Driving vehicle census, stopped queue heads, and gridlock loop detection |
| `cs2_road_graph` | Network edges (incl. `control1`/`control2`), flow/volume, and junction nodes (`allNets=true` includes tracks/pipes/subways) |
| `cs2_production` | Per-resource production, domestic demand, imports/exports, storage |
| `cs2_resources` | Cell-level natural resource totals and richest clusters (fertility, ore, oil, forest, fish) |
| `cs2_terrain` | Terrain height & water depth grids |
| `cs2_gridmap` | Native city data layers (land value, ground/air pollution, noise, attractiveness, groundwater) |
| `cs2_zoning` | Painted zoning statistics (occupied vs empty cells by zone type) |
| `cs2_list_zones` | Available zoning prefabs |
| `cs2_list_buildings` | Placed buildings with coordinates, prefabs, and counts |
| `cs2_buildings_near` | Spatial building search around `(x, z)` |
| `cs2_list_roads` | Road segments with prefabs and endpoints |
| `cs2_list_objects` | Standalone trees and props |
| `cs2_inspect` | Detailed entity inspection by `index:version` |
| `cs2_find_prefabs` | Search game prefabs by category (`building`, `road`, `net`, `zone`, etc.) |
| `cs2_prefab_info` | Building footprint/lot size/cost or network width and layers |
| `cs2_get_camera` | Current camera pivot, position, angles, zoom |
| `cs2_screenshot` | Capture live rendered frame (PNG/JPEG) |

</details>

<details>
<summary>Construction, Zoning, Districts & Map Tiles (27 tools)</summary>

| Tool | Purpose |
|---|---|
| `cs2_place_building` | Place a building at world `(x, z)` and Y-axis `rotation` degrees |
| `cs2_place_roadside` | Snap building flush against `road` (`side`, `t`, `gap`, `dryRun`) |
| `cs2_place_shoreline` | Snap coastal building (harbor, water pump/outlet) to nearest shoreline (`dryRun`) |
| `cs2_build_road` | Place straight or curved segment with optional elevations `-50..+60 m` |
| `cs2_connect_road` | Snap ends to existing junctions/segments or build free segments; supports `cx`/`cz`, cubic `c1x`/`c1z`/`c2x`/`c2z`, `-50..+60 m` elevations, `dryRun` |
| `cs2_plan_metro_route` | Plan orthogonal subway centerlines with rounded 90-degree cubic Bezier curves (`424 m` default radius, `-50 m` default offset) |
| `cs2_build_grid` | Async server-side grid & zoning builder with `major`/`medium`/`minor`, `exclude`, `water=bridge\|skip`, `dryRun` |
| `cs2_grid_status` / `cs2_cancel_grid` | Poll progress or cancel active grid build job |
| `cs2_tool_status` | Active internal build tool state and watchdog counters |
| `cs2_upgrade_road` | Road upgrade flags |
| `cs2_replace_road` | Replace road prefabs along existing segments (widen/one-way/tram) |
| `cs2_replace_net` | Upgrade compatible road/rail/subway net segments in place (`dryRun`, max 30) |
| `cs2_set_junction_control` | Set node traffic lights, no lights, stop signs, or default |
| `cs2_zone_area` | Paint zoning over a rectangle or centered square (`overwrite`) |
| `cs2_specialized_area` | List, place, and reshape specialized industry polygons (`agriculture`, `forestry`, `ore`, `oil`, `fish`) |
| `cs2_demolish` | Demolish building, road segment, or net entity |
| `cs2_list_districts` / `cs2_district_detail` | List districts and inspect district population/buildings/policies |
| `cs2_create_district` / `cs2_reshape_district` / `cs2_rename_district` / `cs2_delete_district` | Create, reshape polygon, rename, or delete districts |
| `cs2_district_policies` / `cs2_set_district_policy` | View or toggle district policies |
| `cs2_tiles_info` / `cs2_list_map_tiles` / `cs2_buy_map_tiles` | Inspect tile availability/cost and purchase new map tiles |

</details>

<details>
<summary>Transit, Economy, Simulation & Popups (30 tools)</summary>

| Tool | Purpose |
|---|---|
| `cs2_list_transit_stops` | List placed bus/tram stops and stop prefabs |
| `cs2_place_transit_stop` | Attach bus or tram stop to curb near `(x, z)` or specific `road` |
| `cs2_list_transit_lines` | List transit lines, stops, active vehicles, and passenger stats |
| `cs2_create_transit_line` | Create pathfinder-validated bus/tram/metro/train line |
| `cs2_delete_transit_line` | Delete a transit line |
| `cs2_create_route` | Create airplane or cargo external route |
| `cs2_line_policies` / `cs2_set_line_policy` | View or update line schedules/ticket prices/policies |
| `cs2_line_vehicles` / `cs2_set_line_vehicles` | Inspect or set line vehicle model count/prefab |
| `cs2_get_taxes` / `cs2_set_tax` / `cs2_resource_tax` | View taxes, set zone/education taxes, set resource-specific industrial taxes |
| `cs2_service_budgets` / `cs2_set_service_budget` | View and adjust city service budget sliders |
| `cs2_get_fees` / `cs2_set_fee` | View and set municipal service fees |
| `cs2_get_loan` / `cs2_set_loan` | Inspect or adjust city loans |
| `cs2_policies` / `cs2_set_policy` | List or toggle city-wide policies |
| `cs2_set_simulation` / `cs2_run_simulation` / `cs2_wait_simulation` | Pause, set speed, advance N in-game hours, or wait for target simulation interval |
| `cs2_set_camera` | Move camera pivot, orientation (`angleX`/`angleY`), and zoom |
| `cs2_popups` / `cs2_dismiss_popups` / `cs2_set_popups` | Inspect, dismiss, or configure auto-dismissal of blocking dialogs |
| `cs2_save_game` | Save current city to a `.cok` file |

</details>

**Companion HTTP Bridges (Direct Localhost Access):**
- **RoundaboutBridge (`http://127.0.0.1:8643`):** `GET /ping` · `GET /prefabs` · `GET /junctions?x&z&radius` · `POST /roundabout?index&version&prefab[&dryRun=true][&force=true]` · `POST /roundabout/remove?index&version`
- **UpgradeBridge (`http://127.0.0.1:8644`):** `GET /ping` · `GET /buildings/upgradeable[?x&z&radius]` · `GET /upgrades?owner=X:V` · `POST /upgrade/place?owner=X:V&prefab=NAME[&x&z&rotation&snap=auto|owner|road|none&dryRun=true]`

---

### 4. Testing & Troubleshooting

```powershell
# TypeScript build + MCP protocol & route planner unit tests (no running game required)
cd mcp-server && npm test

# Offline grid-planning validation checks (requires PowerShell 7+ / pwsh)
pwsh -File tests/bridge-regressions.ps1

# Verify C# compilation without overwriting your live CS2 Mods folder
dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release -p:SkipDeploy=true
dotnet build bridges/RoundaboutBridge/RoundaboutBridge.csproj -c Release -p:SkipDeploy=true
dotnet build bridges/UpgradeBridge/UpgradeBridge.csproj -c Release -p:SkipDeploy=true
```

- **Game doesn't load the mod:** Verify `.dll` files exist in `%LOCALAPPDATA%Low\Colossal Order\Cities Skylines II\Mods\CS2MCP` (plus `RoundaboutBridge` / `UpgradeBridge` if used) and check game logs for HTTP server startup on ports `8642` / `8643` / `8644`.
- **`cs2_connect_road` rejects cubic Bezier arguments:** Check `cs2_ping` `features` for `"cubicNetworkCurves"`; rebuild/redeploy `CS2MCP.Bridge` and restart Cities: Skylines II so the updated DLL loads.
- **White-outline screenshots:** Ensure no road construction panel is active in the game UI before calling `cs2_screenshot`.
- **Transit line stays at `0` vehicles:** Ensure a matching depot exists, the simulation is unpaused, and check `cs2_notifications` for `Pathfind Failed` or `Track Not Connected`.

---

## Sources, Disclaimer & License

- **Original Upstream Project:** The core `CS2MCP.Bridge`, `mcp-server`, and base test suite come from [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (created by **LancerComet** alongside upstream contributors: `soy-tuber`, `Tristan`, `ABucket`, `Erik M Jacobs`, `sammcneil29`). If you use or appreciate this project, please **give a Star to the original author's repository**! ⭐
- **Ported Code:** [`CS2MCP.Bridge/CreateDefinitions.cs`](CS2MCP.Bridge/CreateDefinitions.cs) is ported from [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2) (**Apache-2.0**, © `algernon` / K. Algernon A. Sheppard) and contains portions derived from decompiled game code subject to the Paradox Interactive User Agreement.
- **Community Acknowledgements:** Thanks to the **Cities: Skylines II** modding community (`LineTool`, `InfoLoom`, `Traffic`, `unity-mcp`).
- **Disclaimer:** Unofficial community mod, not affiliated with Colossal Order or Paradox Interactive.
- **License:** **Apache License 2.0** — see [`LICENSE`](LICENSE).
