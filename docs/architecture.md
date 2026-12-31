# Kiến trúc ACS Simulator

Tài liệu ngắn mô tả các module chính và điểm mở rộng.

## Backend

```text
src/
├── ACS.Geometry/                 # toán học thuần: Bezier/NURBS sampling
├── ACS.Simulator.Core/           # domain + actor mô phỏng xe, không phụ thuộc ASP.NET
│   ├── Models/                   # VDA5050 models, config, VehicleSnapshot
│   ├── Services/                 # VirtualAgv actor + các module thuần
│   │   ├── VirtualAgv.*.cs       # coordinator + các phần lifecycle/movement/actions/state/mqtt
│   │   ├── MotionPlanResolver.cs # chọn hướng đi, xử lý TANGENTIAL/GLOBAL
│   │   ├── OrderUpdateMerger.cs  # gộp rolling order update kiểu tương thích ACS
│   │   └── VehicleSnapshot.cs    # snapshot bất biến cho API/SignalR/blocking
│   └── Utils/                    # AngleMath, CurveUtils
├── ACS.Simulator.API/            # host ASP.NET Core
│   ├── Controllers/              # REST /api/simulator/*, /api/fleet/bulk/*
│   ├── Hubs/                     # SignalR fleet updates
│   ├── Services/                 # SimulatorService, broadcast, persistence, map loader
│   └── Services/Pump/            # Workflow pump tới ACS Integration API
└── tests/ACS.Simulator.API.Tests # xUnit test cho module thuần + test seam của VirtualAgv
```

### Quy tắc

- Mọi thay đổi state của một AGV đi qua actor loop của `VirtualAgv`; thread khác chỉ đọc `IVirtualAgv.GetSnapshot()` hoặc clone payload đã publish.
- Logic thuần (hướng đi, merge order, validate, tính toán pin…) nên đặt trong class static/không I/O để test bằng `dotnet test`.
- Thêm hành vi mới cho xe: ưu tiên thêm command vào `AgvCommand` + handler trong `DispatchCommandAsync`, hoặc module thuần được actor gọi.
- Contract MQTT/VDA5050 và REST path hiện có cần giữ ổn định; thay đổi protocol nên có golden test.

## Frontend

```text
src/
├── app/route/layout        # AppLayout, header/sidebar, SystemStatusStrip
├── features/
│   ├── dashboard/          # DashboardPage
│   ├── fleet/
│   │   ├── api/            # fleetApi.ts (fleet) + controlApi.ts (điều khiển từng AGV)
│   │   ├── hooks/          # useFleetApi facade + toast/store sync
│   │   ├── components/     # VirtualJoystick, AgvMqttTracePanel, modals...
│   │   └── pages/          # FleetPage, AgvControlPage
│   ├── pump/               # api/ + hooks/ + pages/PumpPage
│   └── settings/           # api/configApi.ts + SettingsPage
├── shared/ui/              # SectionCard, PageHeader, StatusBadge, SystemStatusStrip, ErrorBoundary
├── infrastructure/api/     # apiClient, endpoints, getApiErrorMessage
└── store/                  # Zustand: fleetStore, layoutStore, configStore
```

### Quy tắc

- API calls nằm ở `features/*/api/*.ts`, không đặt trong component/page; hook facade chỉ xử lý toast/store/loading.
- UI dùng component trong `shared/ui` và CSS variables trong `styles/global.css`; hạn chế inline style mới.
- Thêm trang mới: tạo `features/<name>/{api,hooks,components,pages}` rồi khai báo route trong `App.tsx` và menu trong `AppLayout.tsx`.
- Polling/stream nặng nên đặt trong hook/component riêng (ví dụ `AgvMqttTracePanel`) có pause/cleanup.

## Build & kiểm tra

```powershell
dotnet build src/ACS.Simulator.API/ACS.Simulator.API.sln
dotnet test src/ACS.Simulator.API/ACS.Simulator.API.sln
cd src/acs.simulator.web
npm ci
npm run build
```
