# Cities: Skylines II MCP (`cities-skylines-2-mcp`)

**Tiếng Việt** | [English](README.EN.md) | [简体中文 (Upstream)](README.CHS.md)

Bộ cầu nối **MCP (Model Context Protocol) + HTTP Mod** cho phép các **Coding Agent / AI Assistant** (Claude Code, Antigravity, Codex, Cursor, Windsurf, Claude Desktop, v.v.) trực tiếp **đọc dữ liệu, phân tích giao thông, quy hoạch và xây dựng** trong game **Cities: Skylines II** đang chạy.

> ⭐ **Ủng hộ tác giả gốc:** Nếu dự án này hữu ích với bạn, hãy ghé qua và **tặng một Star (★)** cho kho mã nguồn gốc của tác giả tại [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (cũng như [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2)) để ghi nhận công sức của tác giả!  
> **Nguồn gốc dự án (Upstream):** Phát triển mở rộng dựa trên dự án mã nguồn mở [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (giấy phép Apache-2.0), kết hợp mã nguồn tham khảo/port từ [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2).  
> Tài liệu dành riêng cho AI Agent: [`AGENTS.md`](AGENTS.md) · [`docs/AI_AGENT_GUIDE.md`](docs/AI_AGENT_GUIDE.md)

---

## 1. Cấu trúc hệ thống & Tính năng mở rộng

```text
Coding Agent / MCP Client
   │
   ├── MCP (stdio) ──▶ mcp-server/dist/index.js (84 tools cs2_* + bộ lập tuyến metro)
   │                      │
   │                      ▼ HTTP http://127.0.0.1:8642
   │                   CS2MCP.Bridge (Mod chính chạy trong Cities: Skylines II)
   │
   └── HTTP trực tiếp (tùy chọn, dùng cho Coding Agent khi cần)
         ├── http://127.0.0.1:8643  RoundaboutBridge (kiểm tra nút giao & đặt/gỡ vòng xuyến)
         └── http://127.0.0.1:8644  UpgradeBridge    (tra cứu & đặt sub-building / nâng cấp công trình)
```

| Thư mục / Tệp | Giao thức / Cổng | Chức năng |
|---|---|---|
| `CS2MCP.Bridge/` | HTTP `127.0.0.1:8642` | Mod cầu nối chính dùng trực tiếp ECS & `ToolSystem` của CS2 (có kiểm tra va chạm, trừ tiền thật như người chơi) |
| `mcp-server/` | MCP (`stdio`) | Server TypeScript cung cấp **84 `cs2_*` tools** và planner `cs2_plan_metro_route` |
| `bridges/RoundaboutBridge/` | HTTP `127.0.0.1:8643` | *(Tùy chọn)* Quét nút giao, đặt hoặc xóa preset vòng xuyến qua `ObjectToolSystem` |
| `bridges/UpgradeBridge/` | HTTP `127.0.0.1:8644` | *(Tùy chọn)* Liệt kê công trình nâng cấp được, xem danh sách module/sub-building và đặt nâng cấp |
| `AGENTS.md` | — | Checklist & quy tắc an toàn ngắn gọn để AI Agent tự đọc khi vào workspace |
| `docs/AI_AGENT_GUIDE.md` | — | Sổ tay vận hành chi tiết cho AI Agent (tọa độ, đường cong, metro, cảng, xử lý lỗi) |
| `tests/` | — | Bộ test hồi quy (`mcp-server` + `tests/bridge-regressions.ps1`) |

### Điểm nâng cấp so với bản gốc
- **Đường cong Bezier bậc 3 & hầm sâu (`cubicNetworkCurves`):** `cs2_connect_road` (`/build/road/connect`) hỗ trợ thêm điểm điều khiển cubic Bezier (`c1x`, `c1z`, `c2x`, `c2z`) ngoài quadratic (`cx`, `cz`), cùng giới hạn cao độ mở rộng `-50..+60 m` trên cả `cs2_build_road` và `cs2_connect_road`.
- **Đọc toàn bộ control point đường cong (`roadGraphBezierControls`):** `cs2_road_graph` (`/city/road-graph`) trả thêm `control1` và `control2` cùng tọa độ 3D `start`/`end` cho từng đoạn (kể cả tuyến ngầm khi bật `allNets=true`).
- **Công cụ lập tuyến Metro vuông góc bo cong (`cs2_plan_metro_route`):** Sinh sẵn chuỗi đoạn thẳng + góc cua 90° bo Bezier (mặc định bán kính `424 m`, độ sâu `-50 m`) trả về `buildArgs` để Agent truyền lần lượt vào `cs2_connect_road`.
- **Companion Bridges portable (`RoundaboutBridge`, `UpgradeBridge`):** `.csproj` tự tìm thư mục cài đặt game (`CS2_PATH`, `CSII_INSTALLATIONPATH` hoặc thư mục Steam phổ biến), không gắn cứng đường dẫn cá nhân.

---

## 2. Yêu cầu & Cài đặt (Build & Deploy)

### Yêu cầu môi trường
- **Cities: Skylines II** (bản PC / Steam)
- **.NET SDK** (hỗ trợ build `net472` / `net48` trên Windows)
- **Node.js >= 18** (`npm`)

### Bước 1: Build & cài đặt Mod vào game

Mặc định các file `.csproj` sẽ tự tìm đường dẫn game và copy DLL vào `%LOCALAPPDATA%Low\Colossal Order\Cities Skylines II\Mods\`:

```powershell
# Build & deploy mod cầu nối chính (CS2MCP)
dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release

# (Tùy chọn) Build & deploy thêm 2 mod hỗ trợ vòng xuyến và nâng cấp công trình
dotnet build bridges/RoundaboutBridge/RoundaboutBridge.csproj -c Release
dotnet build bridges/UpgradeBridge/UpgradeBridge.csproj -c Release
```

Nếu cài game ở ổ đĩa/thư mục khác, hoặc muốn build kiểm tra mà **không** ghi đè vào thư mục Mods của game:

```powershell
dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release -p:GamePath="D:\Games\Cities Skylines II" -p:SkipDeploy=true
```

### Bước 2: Build MCP Server

```bash
cd mcp-server
npm install
npm run build
```

Sau bước này bạn sẽ có file chạy MCP tại `mcp-server/dist/index.js`.

### Bước 3: Biến môi trường tùy chọn (`mcp-server/.env.example`)
- `CS2_BRIDGE_URL`: địa chỉ bridge chính (mặc định `http://127.0.0.1:8642`)
- `CS2MCP_PORT`: đặt cho tiến trình game nếu muốn đổi cổng bridge khác `8642`
- `CS2MCP_TOKEN`: mã bảo mật dùng chung gửi qua header `X-CS2MCP-Token` (chỉ bắt buộc khi biến này được set ở phía game)

---

## 3. Hướng dẫn đưa vào Coding Agents (Claude Code, Antigravity, Cursor, Codex...)

Để một Coding Agent có thể thao tác tốt trên thành phố của bạn, hãy kết hợp **2 việc**: (1) gắn MCP Server cho Agent gọi tool và (2) cho Agent đọc `AGENTS.md` + `docs/AI_AGENT_GUIDE.md` để nắm quy tắc an toàn và hệ tọa độ CS2.

### Bước A — Khai báo MCP Server (`stdio`) cho Coding Agent

Thay `<DUONG_DAN_REPO>` bằng đường dẫn tuyệt đối tới thư mục `cities-skylines-2-mcp` trên máy bạn (ví dụ `C:/tools/cities-skylines-2-mcp` hoặc `/Users/you/cities-skylines-2-mcp`):

#### 1) Claude Code / Project dùng `.mcp.json`
Repo đã có sẵn file [`.mcp.json`](.mcp.json) khi bạn mở trực tiếp thư mục repo này làm workspace. Nếu dùng từ thư mục dự án khác, thêm vào `.mcp.json`:

```json
{
  "mcpServers": {
    "cs2": {
      "command": "node",
      "args": ["<DUONG_DAN_REPO>/mcp-server/dist/index.js"]
    }
  }
}
```

#### 2) Cursor / Antigravity / Claude Desktop / MCP Client chuẩn
Thêm block sau vào file cấu hình MCP của ứng dụng (ví dụ `~/.cursor/mcp.json`, cấu hình MCP của Antigravity, hoặc `claude_desktop_config.json`):

```json
{
  "mcpServers": {
    "cities-skylines-2": {
      "command": "node",
      "args": ["<DUONG_DAN_REPO>/mcp-server/dist/index.js"],
      "env": {
        "CS2_BRIDGE_URL": "http://127.0.0.1:8642"
      }
    }
  }
}
```

*(Nếu có đặt `CS2MCP_TOKEN` cho game, thêm `"CS2MCP_TOKEN": "your-secret"` vào mục `env`.)*

#### 3) OpenAI Codex CLI (`~/.codex/config.toml`)
```toml
[mcp_servers.cs2]
command = "node"
args = ["<DUONG_DAN_REPO>/mcp-server/dist/index.js"]
```

---

### Bước B — Cách giao việc & Prompt mẫu gửi cho Coding Agent

> **Mẹo quan trọng:** Khi mới mở phiên làm việc với Coding Agent:
> - Mở **Cities: Skylines II** và load sẵn file save bạn muốn Agent thao tác.
> - Nếu Agent mở trực tiếp thư mục `cities-skylines-2-mcp`, nhiều Agent (Codex, Claude Code, Antigravity...) sẽ tự đọc `AGENTS.md`. Nếu Agent chạy từ thư mục khác, hãy đính kèm hoặc nhắc Agent đọc 2 file `AGENTS.md` và `docs/AI_AGENT_GUIDE.md` ngay ở tin nhắn đầu.
> - Nếu bạn có cài thêm **RoundaboutBridge (`:8643`)** và **UpgradeBridge (`:8644`)**, hãy nhắc Agent rằng 2 endpoint HTTP cục bộ này đang bật để Agent gọi khi cần đặt vòng xuyến hoặc đặt sub-building.

#### Prompt mẫu 1 — Khởi tạo & Khám bệnh thành phố (nên dùng đầu tiên)
```text
Hãy đọc AGENTS.md và docs/AI_AGENT_GUIDE.md trước khi thao tác.
Sau đó kiểm tra kết nối game bằng cs2_ping, cs2_game_state, kiểm tra popup (cs2_popups).
Khảo sát tổng quan thành phố hiện tại (cs2_city_overview, cs2_budget, cs2_demand, cs2_notifications, cs2_traffic, cs2_vehicles) và tóm tắt cho tôi các vấn đề tồn đọng trước khi chỉnh sửa bất cứ thứ gì.
```

#### Prompt mẫu 2 — Giao việc xây dựng an toàn (có Backup & Dry-run)
```text
Hãy tuân thủ quy trình trong AGENTS.md và docs/AI_AGENT_GUIDE.md:
1. Pause game và lưu một bản backup save trước khi sửa.
2. Kiểm tra prefab, địa hình và đồ thị mạng lưới hiện có (allNets=true nếu làm đường ngầm/metro).
3. Luôn dryRun=true trước với các lệnh hỗ trợ dryRun.
4. Thực hiện tuần tự [mô tả mục tiêu bạn muốn làm: ví dụ "mở rộng mạng lưới metro / giảm kẹt xe tại nút giao X / thêm khu dân cư mới"], sau đó kiểm tra lại bằng cs2_notifications, cs2_traffic và cs2_screenshot rồi pause game lại.
```

#### Prompt mẫu 3 — Khi có dùng thêm Companion Bridges (`8643` / `8644`)
```text
Ngoài MCP server chính (`cs2`), trên máy đang chạy thêm 2 HTTP bridge của game:
- RoundaboutBridge: http://127.0.0.1:8643 (/ping, /prefabs, /junctions, POST /roundabout, POST /roundabout/remove)
- UpgradeBridge: http://127.0.0.1:8644 (/ping, /buildings/upgradeable, /upgrades, POST /upgrade/place)
Hãy xem phần hướng dẫn cho 2 bridge này trong docs/AI_AGENT_GUIDE.md và dùng dryRun=true trước khi đặt nâng cấp công trình hoặc vòng xuyến.
```

---

## 4. Danh sách đầy đủ Tools & Endpoints

### 84 MCP Tools (`mcp-server`)

<details>
<summary>Kiểm tra, Đọc dữ liệu & Camera (27 tools)</summary>

| Tool | Chức năng |
|---|---|
| `cs2_ping` | Kiểm tra kết nối bridge, `gameMode`, trạng thái loading và `features` đang bật |
| `cs2_game_state` | Trạng thái game (`MainMenu`/`Game`/`Editor`), pause, tốc độ chạy, ngày/giờ trong game |
| `cs2_city_overview` | Dân số, ngân sách, thu/chi, chỉ số hạnh phúc, việc làm |
| `cs2_demand` | Nhu cầu RCI & kho bãi cùng các yếu tố kéo tăng/giảm nhu cầu |
| `cs2_budget` | Chi tiết các khoản thu và chi ngân sách |
| `cs2_city_services` | Công suất điện, nước/nước thải, y tế, giáo dục, cảnh sát, cứu hỏa, rác, viễn thông |
| `cs2_labor` | Thống kê lao động theo trình độ học vấn và số lượng việc làm |
| `cs2_statistics` | Lịch sử các chỉ số thành phố theo thời gian |
| `cs2_notifications` | Toàn bộ icon cảnh báo trên bản đồ (`Pathfind Failed`, thiếu điện, nước...) và entity liên quan |
| `cs2_traffic` | Lưu lượng giao thông toàn thành phố, điểm nghẽn và các đoạn đường kẹt nhất |
| `cs2_vehicles` | Thống kê xe đang lưu thông, điểm đầu hàng xe bị chặn và vòng lặp gridlock |
| `cs2_road_graph` | Đồ thị đoạn đường & nút giao (kèm `control1`/`control2`, lưu lượng); bật `allNets=true` để xem cả đường ray, ống, metro |
| `cs2_production` | Sản lượng sản xuất, tiêu thụ nội địa, xuất/nhập khẩu và tồn kho theo từng loại tài nguyên |
| `cs2_resources` | Lưới tài nguyên thiên nhiên (đất màu mỡ, quặng, dầu, rừng, cá) và các cụm trữ lượng cao |
| `cs2_terrain` | Bản đồ độ cao địa hình và độ sâu mặt nước |
| `cs2_gridmap` | Các lớp dữ liệu lưới của game (giá đất, ô nhiễm đất/không khí, tiếng ồn, độ hấp dẫn, nước ngầm) |
| `cs2_zoning` | Thống kê các ô phân khu (đã lấp đầy vs còn trống theo loại zone) |
| `cs2_list_zones` | Liệt kê các loại zone có thể vẽ |
| `cs2_list_buildings` | Danh sách công trình đã đặt kèm tọa độ và prefab |
| `cs2_buildings_near` | Tìm công trình xung quanh tọa độ `(x, z)` |
| `cs2_list_roads` | Danh sách đoạn đường kèm prefab và tọa độ hai đầu |
| `cs2_list_objects` | Cây cối và vật thể trang trí độc lập |
| `cs2_inspect` | Soi chi tiết một entity bất kỳ theo `index:version` |
| `cs2_find_prefabs` | Tìm tên prefab chính xác theo danh mục (`building`, `road`, `net`, `zone`...) |
| `cs2_prefab_info` | Kích thước lô đất, giá tiền của building hoặc bề rộng/layer của mạng lưới đường/ray |
| `cs2_get_camera` | Lấy tọa độ, góc xoay và mức zoom hiện tại của camera |
| `cs2_screenshot` | Chụp ảnh màn hình game hiện tại (PNG/JPEG) |

</details>

<details>
<summary>Xây dựng, Phân lô, Quận & Mua ô bản đồ (27 tools)</summary>

| Tool | Chức năng |
|---|---|
| `cs2_place_building` | Đặt công trình tại tọa độ `(x, z)` với góc xoay trục Y `rotation` (độ) |
| `cs2_place_roadside` | Đặt công trình bám sát mặt đường (`road`, `side`, `t`, `gap`, `dryRun`) |
| `cs2_place_shoreline` | Đặt công trình ven bờ (cảng hàng hóa/hành khách, trạm bơm/xả nước) tự bắt mép nước (`dryRun`) |
| `cs2_build_road` | Xây một đoạn đường thẳng hoặc cong với tùy chọn cao độ `-50..+60 m` |
| `cs2_connect_road` | Nối đường/ray bắt điểm vào nút giao/đoạn sẵn có hoặc điểm tự do; hỗ trợ `cx`/`cz`, cubic `c1x`/`c1z`/`c2x`/`c2z`, cao độ `-50..+60 m`, `dryRun` |
| `cs2_plan_metro_route` | Lập kế hoạch tuyến metro trục X/Z với góc cua 90° bo cubic Bezier (mặc định bán kính `424 m`, cao độ `-50 m`) |
| `cs2_build_grid` | Xây cả mạng lưới đường bàn cờ & phân lô bất đồng bộ trên server (`major`/`medium`/`minor`, `exclude`, `water=bridge\|skip`, `dryRun`) |
| `cs2_grid_status` / `cs2_cancel_grid` | Theo dõi tiến độ hoặc hủy tác vụ `cs2_build_grid` đang chạy |
| `cs2_tool_status` | Trạng thái `ToolSystem` đang hoạt động và bộ đếm watchdog |
| `cs2_upgrade_road` | Gắn cờ nâng cấp trên đường |
| `cs2_replace_road` | Đổi loại đường tại chỗ (mở rộng làn, đổi đường 1 chiều, thêm ray tram...) |
| `cs2_replace_net` | Nâng cấp đường/ray cùng họ tại chỗ (ví dụ ray đơn sang ray đôi, ray metro; `dryRun`, tối đa 30 đoạn) |
| `cs2_set_junction_control` | Chỉnh đèn tín hiệu, bỏ đèn, biển dừng mọi hướng hoặc mặc định cho nút giao |
| `cs2_zone_area` | Tô phân lô theo hình chữ nhật hoặc hình vuông quanh tâm (`overwrite`) |
| `cs2_specialized_area` | Liệt kê, đặt trụ sở và vẽ đa giác khu công nghiệp chuyên biệt (`agriculture`, `forestry`, `ore`, `oil`, `fish`) |
| `cs2_demolish` | Phá bỏ công trình, đoạn đường hoặc mạng lưới |
| `cs2_list_districts` / `cs2_district_detail` | Liệt kê quận và xem dân số, công trình, chính sách của quận |
| `cs2_create_district` / `cs2_reshape_district` / `cs2_rename_district` / `cs2_delete_district` | Tạo quận, vẽ lại đa giác, đổi tên hoặc xóa quận |
| `cs2_district_policies` / `cs2_set_district_policy` | Xem và bật/tắt chính sách cấp quận |
| `cs2_tiles_info` / `cs2_list_map_tiles` / `cs2_buy_map_tiles` | Kiểm tra ô bản đồ và mua mở rộng đất |

</details>

<details>
<summary>Giao thông công cộng, Kinh tế, Mô phỏng & Popup (30 tools)</summary>

| Tool | Chức năng |
|---|---|
| `cs2_list_transit_stops` | Liệt kê các trạm dừng bus/tram đã đặt và danh sách prefab trạm |
| `cs2_place_transit_stop` | Gắn trạm dừng bus hoặc tram vào lề đường gần `(x, z)` hoặc đoạn `road` chỉ định |
| `cs2_list_transit_lines` | Liệt kê các tuyến vận tải công cộng, trạm dừng, số xe hoạt động và lượng khách |
| `cs2_create_transit_line` | Tạo tuyến bus/tram/metro/tàu hỏa (bridge chờ game tự kiểm tra pathfinding qua từng trạm) |
| `cs2_delete_transit_line` | Xóa một tuyến vận tải công cộng |
| `cs2_create_route` | Tạo tuyến máy bay hoặc tuyến chở hàng kết nối ngoại thành/cảng/ga |
| `cs2_line_policies` / `cs2_set_line_policy` | Xem hoặc chỉnh chính sách/giá vé/ca ngày-đêm của tuyến |
| `cs2_line_vehicles` / `cs2_set_line_vehicles` | Kiểm tra hoặc đổi số lượng/mẫu xe trên tuyến |
| `cs2_get_taxes` / `cs2_set_tax` / `cs2_resource_tax` | Xem thuế, chỉnh thuế theo zone/học vấn hoặc thuế/trợ cấp theo loại hàng công nghiệp |
| `cs2_service_budgets` / `cs2_set_service_budget` | Xem và chỉnh ngân sách vận hành từng dịch vụ công |
| `cs2_get_fees` / `cs2_set_fee` | Xem và chỉnh mức phí dịch vụ (điện, nước, đỗ xe...) |
| `cs2_get_loan` / `cs2_set_loan` | Kiểm tra và vay/trả nợ ngân sách |
| `cs2_policies` / `cs2_set_policy` | Liệt kê và bật/tắt chính sách toàn thành phố |
| `cs2_set_simulation` / `cs2_run_simulation` / `cs2_wait_simulation` | Pause, chỉnh tốc độ chạy, chạy mô phỏng N giờ trong game hoặc đợi khoảng thời gian |
| `cs2_set_camera` | Di chuyển góc nhìn camera tới tọa độ/góc xoay/zoom chỉ định |
| `cs2_popups` / `cs2_dismiss_popups` / `cs2_set_popups` | Kiểm tra, đóng hộp thoại đang chặn hoặc bật tự động đóng popup |
| `cs2_save_game` | Lưu thành phố thành file `.cok` |

</details>

### Companion HTTP Bridges (gọi trực tiếp qua localhost)
- **RoundaboutBridge (`http://127.0.0.1:8643`):**
  - `GET /ping` · `GET /prefabs` · `GET /junctions?x&z&radius`
  - `POST /roundabout?index&version&prefab[&dryRun=true][&force=true]` · `POST /roundabout/remove?index&version`
- **UpgradeBridge (`http://127.0.0.1:8644`):**
  - `GET /ping` · `GET /buildings/upgradeable[?x&z&radius]` · `GET /upgrades?owner=X:V` (hoặc `index=&version=`)
  - `POST /upgrade/place?owner=X:V&prefab=NAME[&x&z&rotation&snap=auto|owner|road|none&dryRun=true]`

Chi tiết quy trình, đơn vị tọa độ (`1 ô zone = 8 m`, độ sâu tối đa `6 ô = 48 m`) và mẹo tránh lỗi xem trong [`docs/AI_AGENT_GUIDE.md`](docs/AI_AGENT_GUIDE.md).

---

## 5. Kiểm thử & Xử lý lỗi thường gặp

### Chạy test kiểm tra repo
```powershell
# Biên dịch TypeScript + chạy unit test MCP & route planner (không cần mở game)
cd mcp-server && npm test

# Chạy kiểm thử logic chia lưới (yêu cầu PowerShell 7+ / pwsh)
pwsh -File tests/bridge-regressions.ps1

# Kiểm tra biên dịch C# mà không ghi đè thư mục Mods của game
dotnet build CS2MCP.Bridge/CS2MCP.Bridge.csproj -c Release -p:SkipDeploy=true
dotnet build bridges/RoundaboutBridge/RoundaboutBridge.csproj -c Release -p:SkipDeploy=true
dotnet build bridges/UpgradeBridge/UpgradeBridge.csproj -c Release -p:SkipDeploy=true
```

### Lỗi thường gặp
- **Game không nhận mod:** Kiểm tra `.dll` đã có trong `%LOCALAPPDATA%Low\Colossal Order\Cities Skylines II\Mods\CS2MCP` (và `RoundaboutBridge` / `UpgradeBridge` nếu dùng) và kiểm tra file log của game có dòng mở cổng `8642` / `8643` / `8644`.
- **`cs2_connect_road` báo chưa hỗ trợ cubic Bezier:** Kiểm tra `cs2_ping` xem có `"cubicNetworkCurves"` trong `features` chưa; build lại `CS2MCP.Bridge` và khởi động lại Cities: Skylines II để nạp DLL mới.
- **Ảnh chụp `cs2_screenshot` bị chế độ viền trắng (white outline):** Đảm bảo không đang mở bảng công cụ xây đường trong giao diện game.
- **Tuyến mới tạo có `0` xe:** Cần có Depot đúng loại hình (bus/tram/metro/train), game phải đang bỏ pause chạy mô phỏng, và kiểm tra `cs2_notifications` để chắc chắn không bị `Pathfind Failed` hay `Track Not Connected`.

---

## Nguồn gốc, Miễn trừ & Giấy phép

- **Dự án gốc (Upstream):** Toàn bộ kiến trúc nền `CS2MCP.Bridge`, `mcp-server` và bộ test gốc bắt nguồn từ [`LancerComet/cities-skylines-2-mcp`](https://github.com/LancerComet/cities-skylines-2-mcp) (tác giả **LancerComet** cùng các cộng tác viên upstream: `soy-tuber`, `Tristan`, `ABucket`, `Erik M Jacobs`, `sammcneil29`). Nếu bạn sử dụng hoặc thích bộ MCP này, đừng quên **bấm Star cho repo của tác giả gốc** nhé! ⭐
- **Mã nguồn port:** [`CS2MCP.Bridge/CreateDefinitions.cs`](CS2MCP.Bridge/CreateDefinitions.cs) được port từ [`algernon-A/LineTool-CS2`](https://github.com/algernon-A/LineTool-CS2) (**Apache-2.0**, © `algernon` / K. Algernon A. Sheppard) và có phần dẫn xuất từ mã game tuân theo Paradox Interactive User Agreement.
- **Cộng đồng tham khảo:** Cảm ơn cộng đồng modding **Cities: Skylines II** qua các dự án công khai như `LineTool`, `InfoLoom`, `Traffic`, và `unity-mcp`.
- **Miễn trừ trách nhiệm:** Đây là mod cộng đồng không chính thức, không liên kết hoặc đại diện cho Colossal Order hay Paradox Interactive.
- **Giấy phép:** Phát hành theo **Apache License 2.0** — xem [`LICENSE`](LICENSE).
