# AI Agent Operational Guide for Cities: Skylines II MCP

This guide explains how an autonomous AI agent (Claude, GPT, Gemini, Codex, Cursor, etc.) should inspect, plan, build, debug, and verify infrastructure in **Cities: Skylines II** using the MCP server (`84` `cs2_*` tools), the primary `CS2MCP.Bridge` HTTP mod, and the optional companion bridges (`RoundaboutBridge` and `UpgradeBridge`).

> Built on top of [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (Apache-2.0), with `CreateDefinitions.cs` ported from [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2) (© algernon).

---

## 1. Architecture at a Glance

```
AI Agent / MCP Client
   │
   ├── stdio MCP ──▶ mcp-server/dist/index.js (84 tools + cs2_plan_metro_route planner)
   │                    │
   │                    ▼ HTTP 127.0.0.1:8642 (CS2_BRIDGE_URL)
   │                 CS2MCP.Bridge (in-game ECS / ToolSystem bridge)
   │
   └── direct HTTP (optional companion mods inside CS2)
         ├── http://127.0.0.1:8643  RoundaboutBridge (roundabout inspect/add/remove)
         └── http://127.0.0.1:8644  UpgradeBridge    (building sub-modules & extensions)
```

### Capabilities Added Beyond Base CS2MCP
1. **`cubicNetworkCurves` (`POST /build/road/connect` & `cs2_connect_road`)** — accepts both quadratic (`cx`, `cz`) and tangent-continuous cubic Bezier (`c1x`, `c1z`, `c2x`, `c2z`) control points, plus extended tunnel elevation clamping down to `-50 m` (`e1`/`e2` range `-50..+60 m`).
2. **`roadGraphBezierControls` (`GET /city/road-graph` & `cs2_road_graph`)** — exposes `control1` and `control2` alongside `start` and `end` 3D coordinates for every curved edge so agents can reconstruct exact splines.
3. **`cs2_plan_metro_route` (`mcp-server/src/metro-route-planner.ts`)** — non-mutating geometric planner that converts an axis-aligned X/Z polyline into tangent-continuous 90-degree cubic Bezier turns (default `424 m` radius) + buildable sub-segments at `-50 m` terrain offset, returning ordered `buildArgs` ready for `cs2_connect_road`.
4. **`bridges/RoundaboutBridge` (`:8643`)** — lists junction connectivity/widths and installs/removes CS2 roundabout presets via the game's `ObjectToolSystem` pipeline.
5. **`bridges/UpgradeBridge` (`:8644`)** — discovers upgradeable buildings and places either in-place modules or free/snapped sub-building extensions via the game's `ObjectToolSystem` pipeline.

---

## 2. Coordinate System, Units & Geometry Rules

Understanding CS2 world space prevents 90% of placement and connection errors:

- **Axes & Units:** `X` and `Z` are horizontal world coordinates in meters (playable buildable map area typically spans roughly `-7000` to `+7000` depending on unlocked tiles); `Y` is vertical altitude in meters (terrain height is sampled automatically unless free-end elevation `e1`/`e2` offsets it).
- **Zoning Grid Cell Size:** Each CS2 zone cell is **`8 m × 8 m`**. Maximum zone depth away from a road edge is **`6` cells (`48 m`)**.
  - Example: To leave room for back-to-back full-depth zoning (`6 + 6 = 12` cells = `96 m`) between two parallel street centerlines, add both half-road widths (`(widthA / 2) + (widthB / 2) + 96 m`) to get exact centerline spacing.
- **Rotation Convention:**
  - `cs2_place_building` and `UpgradeBridge /upgrade/place`: Y-axis yaw rotation in **degrees** (`0` default).
  - `cs2_place_roadside` & `cs2_specialized_area`: rotation is derived automatically from the road tangent and `side` (`"left"` or `"right"` as seen when traveling from the road segment's `start` to `end`).
- **Elevation Rules (`e1`, `e2`):**
  - Range on `cs2_build_road` and `cs2_connect_road`: **`-50 m` to `+60 m`** relative to terrain (`< 0` underground tunnel, `> 0` bridge/viaduct).
  - **Snapped ends inherit target height:** If an endpoint snaps to an existing junction, segment, or station track, the game ignores `e1`/`e2` for that end and locks to the target network's 3D elevation. `e1`/`e2` only apply to **unsnapped (free)** ends.
- **Minimum/Maximum Segment Length (`cs2_connect_road`):** `4 m` to `1500 m` after snapping.

---

## 3. Session Startup & Safety Workflow

Follow this cadence on every session:

1. **Health & Capability Check:**
   - Call `cs2_ping`. Confirm `ok: true`, `isLoading: false`, and inspect `features` (`["cubicNetworkCurves", "roadGraphBezierControls"]`).
   - Call `cs2_game_state` to verify `gameMode: "Game"`.
2. **Clear Blocking UI Popups:**
   - Call `cs2_popups`. If dialogs (tutorials, milestones) are open, run `cs2_dismiss_popups` (or configure auto-dismiss via `cs2_set_popups`).
3. **Establish a Baseline & Save Backup:**
   - Read `cs2_city_overview`, `cs2_budget`, `cs2_demand`, `cs2_notifications`, and `cs2_traffic`.
   - Pause (`cs2_set_simulation { paused: true }`) and save (`cs2_save_game`) before structural changes.
4. **Never Leave Unintended Mutations Running:**
   - Do not run `cs2_save_game` while `cs2_grid_status` shows a grid job is active.
   - Do not fire concurrent network/building writes; wait for each call or job to finish.

---

## 4. Playbooks by Task Type

### A. Road Networks, Grids & Hierarchy

1. **Survey terrain and unlocked tiles:**
   - `cs2_terrain` reveals buildable land vs water elevation (`terrain` grid).
   - `cs2_list_map_tiles` / `cs2_tiles_info` show owned vs purchasable tiles (`cs2_buy_map_tiles`).
2. **Find exact road prefabs:**
   - `cs2_find_prefabs` (`category: "road"` or `"net"`) and `cs2_prefab_info` (returns exact `width` and compatible layers).
3. **Bulk rectangular layouts (`cs2_build_grid`):**
   - Always test with `dryRun: true` first to verify edge count, zoning exclusion zones (`exclude`), `skipExisting`, and water crossings (`water: "bridge" | "skip"`).
   - Monitor asynchronously with `cs2_grid_status` (abort if needed with `cs2_cancel_grid`).
4. **Connect, extend, bridge, or tunnel (`cs2_connect_road`):**
   - Use `dryRun: true` to confirm which existing junction or segment each end snaps to before committing.
   - Set `snap: 0` when starting a genuinely free underground or elevated segment near existing roads so it does not accidentally snap onto a surface street!
   - When connecting to a curved junction or station track, pass quadratic `cx`/`cz` or cubic `c1x`/`c1z`/`c2x`/`c2z` matching the outgoing tangent.
5. **Upgrades & One-Way Conversion:**
   - `cs2_replace_road` upgrades/widens/converts segments in place (check `startNode` -> `endNode` in `cs2_road_graph` to orient one-way directions; pass `invert: true` if needed).
   - `cs2_replace_net` replaces road OR rail/subway segments within the same network family (up to 30 segments atomically; supports `dryRun: true`).
6. **Junction Control:**
   - `cs2_set_junction_control` toggles `lights`, `nolights`, `stop`, or `default` on `>= 3`-way nodes from `cs2_road_graph`. Because it recreates the junction, verify surrounding edges afterward.

### B. Zoning & Districts

- `cs2_zone_area` supports two mutually exclusive modes:
  - Square around center (`x`, `z`, `radius`)
  - Axis-aligned rectangle (`x1`, `z1`, `x2`, `z2`)
- Set `overwrite: false` to fill empty roadside grid cells without wiping existing zones.
- Districts: `cs2_create_district`, `cs2_district_detail`, `cs2_reshape_district`, `cs2_district_policies`, `cs2_set_district_policy`.

### C. Buildings: Free Placement, Roadside & Shoreline

- **Flush against a street (`cs2_place_roadside`):** Best for service stations, schools, depots, and roadside transit hubs. Query `cs2_road_graph` for the target road's `index:version`, pick `side: "left" | "right"` and `t` (`0..1`), run `dryRun: true` first to verify lot clearance, then place.
- **Shoreline structures (`cs2_place_shoreline`):** Best for cargo/passenger harbors, water pumping stations, and sewage outlets. Pass an approximate water's-edge `(x, z)` and test `dryRun: true` so the game snaps directly to valid shoreline depth/orientation.
- **Free placement (`cs2_place_building`):** Useful for landmarks or offset lots where `rotation` (degrees) is known.

### D. Underground Metro & Orthogonal Track Corridors

1. **Place stations & depot first:**
   - Place metro stations (`cs2_place_building` / `cs2_place_roadside`) and a Subway Yard / Depot.
2. **Inspect station internal tracks (`cs2_road_graph`):**
   - Call `cs2_road_graph` around each station with **`allNets: true`** (include non-road networks). Note each station platform track's `start`, `end`, `y` altitude, `control1`, `control2`, and `partOfBuilding` flag.
3. **Inspect full corridor clearance:**
   - Query `cs2_road_graph` (`allNets: true`) across the planned corridor to locate existing buried highways, pipes, or tracks so you avoid vertical collisions.
4. **Plan orthogonal curves (`cs2_plan_metro_route`):**
   - Provide ordered `{x, z}` points along strictly orthogonal N-S / E-W segments (`90°` corners).
   - Default `radiusMeters: 424`, `depthOffsetMeters: -50` generates wide smooth cubic Bezier curves and splits long straights into buildable chunks.
   - Keep turn radii compatible with leg lengths (consecutive corners must leave enough straight distance for both turn arcs).
5. **Build & stitch ends:**
   - Pass each `segments[i].buildArgs` in order to `cs2_connect_road`.
   - Connect free tunnel endpoints (`-50 m`) to each station track stub using curved segments (`cx`/`cz` or `c1x`/`c1z`/`c2x`/`c2z`) aligned with the station track's outgoing tangent, previewing with `dryRun: true` first.
   - Remember: when snapping into a station track node, leave `e1`/`e2` unset for the snapped end so it inherits the platform depth automatically.

### E. Bus, Tram, Train & Cargo Transit Lines

1. **Roadside Stops (`cs2_place_transit_stop`):**
   - Only for `bus` and `tram` (`train`/`metro` use station buildings).
   - Supply `(x, z)` offset slightly onto the **intended curb side** of the road segment (in right-hand traffic, the stop serves traffic moving with the sidewalk on its right; passing a point across the median places the stop on the opposite direction).
   - Pass explicit `road: { index, version }` when roads are close together; remember regenerating that segment changes its `index:version`.
2. **Line Creation (`cs2_create_transit_line`):**
   - Supply `type`, ordered `stops` (stop entity IDs, station building IDs, or `{x, z}`), and optional `name`/`color`.
   - Wait for the call to finish: the bridge waits for the game's route pathfinder across all segments. If a track/road connection is broken or a one-way turn is illegal, it fails cleanly with the failing stop pair (e.g. `"no tram path from stop #N to stop #M"`) instead of saving a broken line.
3. **Depot Requirement & Simulation Check:**
   - Active vehicles only spawn once a compatible depot exists and the simulation runs (`cs2_run_simulation` or `cs2_wait_simulation`).
   - Verify via `cs2_list_transit_lines` (active vehicles, waiting passengers, stops) and `cs2_notifications` (`Pathfind Failed == 0`, `Track Not Connected == 0`).
4. **External / Air / Cargo Routes (`cs2_create_route`):**
   - Used for airplane lines and cargo ship/train/truck connections between stations/harbors/outside connections (`cargo: true` where applicable).

### F. Specialized Industry Extraction

1. Call `cs2_resources` to locate fertile, ore, oil, forest, and fish clusters.
2. Inspect placeholders & existing areas via `cs2_specialized_area { list: true }`.
3. Place the extractor hub against an industrial road (`type`, optional `variant`, `road`, `side`, `dryRun: true` -> build).
4. Redraw its extraction polygon (`points: [{x, z}, ...]`) strictly within the valid resource patch & max radius; the game rejects self-intersecting or oversized polygons.

### G. Economy & Policies

- **Taxes & Subsidies:** `cs2_get_taxes`, `cs2_set_tax` (`-10%` to `+30%` depending on zone/education), `cs2_resource_tax` (negative values subsidize specific industrial supply chains).
- **Budgets & Fees:** `cs2_service_budgets`, `cs2_set_service_budget`, `cs2_get_fees`, `cs2_set_fee`, `cs2_get_loan`, `cs2_set_loan`.
- **Policies:** `cs2_policies` / `cs2_set_policy` (city-wide), `cs2_line_policies` / `cs2_set_line_policy` (day/night/ticket price per transit line), `cs2_line_vehicles` / `cs2_set_line_vehicles`.

---

## 5. Companion Bridges Reference (Direct HTTP)

When the optional companion mods are loaded in CS2, agents (or helper scripts) can call their localhost HTTP endpoints directly. Both listen strictly on `127.0.0.1` and require `POST` for mutations.

### RoundaboutBridge (`http://127.0.0.1:8643`)

| Method | Path | Parameters | Purpose |
|---|---|---|---|
| `GET` | `/ping` | — | Health check (`mod: "RoundaboutBridge"`) |
| `GET` | `/prefabs` | — | Lists available roundabout `NetObject` prefabs |
| `GET` | `/junctions` | `x`, `z`, `radius` | Lists junctions (`roadEdges >= 3`) with widths, `exceedsSafeWidth`, `hasRoundabout`, connected road names |
| `POST` | `/roundabout` | `index`, `version`, `prefab`, optional `dryRun=true`, optional `force=true` | Validates and places a roundabout on a junction node |
| `POST` | `/roundabout/remove` | `index`, `version` | Removes an attached roundabout object from a junction node |

**Notes:**
- By default, junctions connected to very wide roads (`maxRoadWidth > 44m`, indicated by `exceedsSafeWidth: true`) return HTTP `409` unless `force=true` is passed, preventing intersection geometry distortion on multi-lane super-arterials.
- Always run `dryRun=true` first and inspect `cs2_screenshot` / `cs2_notifications` afterward.

### UpgradeBridge (`http://127.0.0.1:8644`)

| Method | Path | Parameters | Purpose |
|---|---|---|---|
| `GET` | `/ping` | — | Health check (`mod: "UpgradeBridge"`) |
| `GET` | `/buildings/upgradeable` | optional `x`, `z`, `radius` (`10..15000`) | Lists placed buildings that support upgrades/sub-buildings, with facing direction, lot size, and installed count |
| `GET` | `/upgrades` | `owner=index:version` (or `index=&version=`) | Lists every valid upgrade prefab for an owner building, whether it is attached in-place or placed as a separate sub-building, plus limits/installed counts |
| `POST` | `/upgrade/place` | `owner=index:version`, `prefab`, optional `x`, `z`, `rotation`, `snap=auto\|owner\|road\|none`, `dryRun=true` | Validates or places the upgrade/extension via the game's `ObjectToolSystem` |

**Notes:**
- **In-place/module upgrades** (`m_OriginalEntity = owner`) snap directly onto the parent building without needing coordinates.
- **External extensions / sub-buildings** require clear adjacent space (behind/beside the parent lot or along an adjacent street depending on prefab rules). Test placement with `dryRun=true`, inspect returned `valid`, `errors`, `snappedPos`, and `snappedRotDeg`, adjust `x/z/rotation` or `snap=owner|road|none`, then commit without `dryRun`.

---

## 6. Direct HTTP-Only Routes in CS2MCP.Bridge (`:8642`)

Most `CS2MCP.Bridge` endpoints have 1:1 `cs2_*` MCP wrappers, while a few lower-level/session HTTP routes can be called directly over `http://127.0.0.1:8642` if needed:

- `GET /city/zoning/cells` — per-cell zoning inspection
- `GET /city/mapdata` — map metadata summary
- `GET /infoviews` — active game infoview modes
- `GET /game/maps`, `GET /game/saves`, `GET /game/themes` — available maps, save files, and city themes
- `POST /game/load`, `POST /game/new` — load an existing save or start a new city (use with extreme care; check `cs2_game_state` and `cs2_ping` until `isLoading == false` after triggering)

---

## 7. Common Errors & Recovery

- **`409 another ... operation is in progress`:** Wait briefly (`200–1000 ms`) or poll `cs2_tool_status` / `cs2_grid_status`; never fire parallel mutations.
- **`409 prefab ... is locked`:** Unlock milestone in gameplay or pass `force: true` where permitted.
- **Unknown outcome after timeout on road/grid build:** Do **not** blindly retry the same coordinate call — inspect `cs2_road_graph` and `cs2_tool_status` first to avoid duplicate/overlapping segments.
- **Line created with `0` active vehicles:** Check depot existence of matching transit type, verify `cs2_game_state` is unpaused (`cs2_run_simulation`), and inspect line `vehicles` / budget allocation.
- **`Pathfind Failed` or `Track Not Connected` alerts (`cs2_notifications`):** Inspect junction nodes with `cs2_road_graph (allNets: true)` to verify whether segments actually share a node ID (`startNode` / `endNode`) rather than passing nearby at different altitudes or missing a turn connection.
