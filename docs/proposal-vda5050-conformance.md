# Đề xuất: Conformance VDA5050 cho ACS Simulator

Trạng thái: **đã triển khai P1-lite** (xem §10) — phần còn lại (active test generator, UI trang riêng, timeout fleet) vẫn là đề xuất.

## 1. TL;DR

Đúng — simulator nên làm được **cả hai việc**, nhưng đây là hai lớp tính năng khác nhau:

1. **Passive conformance monitor ("camera giao thông")**: quan sát mọi `order`/`instantActions` fleet gửi xuống AGV, đối chiếu với luật VDA5050 và với state/trạng thái nội bộ của AGV, xuất *findings* có ruleId + bằng chứng + mức độ. Không cần thay đổi phía ACS, không cần kịch bản viết tay → phát hiện lỗi thật khi fleet đang chạy.
2. **Active conformance test generator**: từ **rule catalog** có cấu trúc, tự sinh bộ test (base order hợp lệ + đột biến vi phạm đúng 1 luật + oracle phản ứng mong đợi), chạy in-process trong `dotnet test` hoặc qua MQTT với 1 AGV ảo dành riêng cho test, xuất báo cáo coverage theo ruleId cho CI.

Hiện code **chưa có cả hai**; mới có `OrderValidator` kiểm tra rất tối thiểu lúc nhận order và ring-buffer 50 message trong bộ nhớ. Vài lỗi VDA5050 điển hình của fleet hiện đang bị **im lặng bỏ qua** (xem §2).

## 2. Hiện trạng trong code

| Điểm | File | Ghi chú |
|---|---|---|
| Nhận MQTT | `VirtualAgv.Mqtt.cs` `OnMessageReceived` | Deserialize order/instantActions, ghi `RecordInboundMqttMessage` (ring 50 msg/AGV, không persist), đẩy command vào actor |
| Validate order mới | `OrderValidator.TryValidateNewOrder` | Chỉ check null, orderId rỗng, updateId âm, nodes rỗng, sequenceId không âm/không trùng/không giảm dần |
| Validate order update | `OrderValidator.TryValidateUpdate` + `OrderUpdateMerger.TryMerge` | Check cùng orderId, updateId mới hơn, có node anchor trùng (nodeId, sequenceId) |
| Mode tương thích ACS | `VirtualAgv.OrderProcessing.cs` `ApplyCompatibilityOrderUpdateAsync` | Merge kiểu rolling update; không kiểm tra prefix/released theo spec (README web nói rõ đây là compatibility receiver) |
| Error trả về | `RejectNewOrderAsync`, `RequestNewBaseAsync` | Chỉ dùng `errorType="orderError"`, `errorLevel="WARNING"`, mô tả free-text; reject update chỉ bật `newBaseRequest=true` |
| Trace/state publish | `StatePublisher`, `StateSnapshotBuilder` | Publish state qua MQTT, dedupe 750ms; không có log bền cho order/state để hậu kiểm |
| Pump | `Services/Pump/PumpService.cs`, `PumpAcsClient.cs` | Gọi ACS Integration API (`/api/integration/v1/...`), poll transaction; chưa đối chiếu transaction với message VDA5050 |
| Test | `tests/ACS.Simulator.API.Tests` | xUnit cho module thuần + seam `ProcessOrderForTestsAsync`; chưa có test kịch bản VDA5050/âm bản |

### 2.1. Khoảng trống cụ thể

**Luật VDA5050 chưa được kiểm tra (fleet gửi sai vẫn đi qua hoặc bị xử lý mù mờ):**

- Không kiểm tra `headerId` đơn điệu tăng theo từng topic/AGV, không kiểm tra `version`/`manufacturer`/`serialNumber` trong payload khớp topic.
- Không kiểm tra interleaving node/edge: node phải có sequenceId chẵn, edge lẻ, xen kẽ bắt đầu bằng node 0; edge phải nối đúng `startNodeId`→`endNodeId` với node trước/sau.
- Không kiểm tra `released`: base phải là prefix liên tục, không được có node/edge released nằm sau unreleased; đã released không được chuyển lại `false` ở update sau; node/edge trước anchor không được đổi/xóa.
- Không kiểm tra `orderUpdateId` nhảy cóc (0 → 2), không kiểm tra order mới (orderId khác) phải có `orderUpdateId=0` — thay vào đó `ProcessOrderAsync` dòng 44 **return im lặng** khi `_currentOrder != null && order.OrderUpdateId > 0`.
- Không kiểm tra `actionId` duy nhất trong toàn order/instantActions (chỉ dedupe instantActions theo actionId), `actionType` rỗng, `blockingType` ngoài `NONE/SOFT/HARD`.
- Không kiểm tra `mapId` (còn tự remap map ID ở `TranslateIncomingOrderMapIds` → che mismatch giữa fleet và AGV).
- `PendingCancel is not null` → `ProcessOrderAsync` return im lặng; update/instant action đến trong lúc đó không có finding nào.
- Không có rule phía fleet: gửi order cho serial không tồn tại/offline; gửi order mới khi order cũ chưa cancel/finish; sau khi AGV bật `newBaseRequest=true` hoặc reject update thì master phải gửi lại base mới (updateId cao hơn, đủ prefix) trong SLA — hiện không đo.
- Không đối chiếu Pump transaction (`AgvName`, `CommandAccepted`, state) với order thực tế xuống AGV.

**Về "tự sinh test":** chưa có rule catalog, chưa có order factory/mutation, chưa có oracle, chưa có coverage theo rule. Test hiện tại chỉ là unit test module thuần và vài kịch bản action.

**Điểm mạnh đã sẵn sàng để tận dụng:** `VirtualAgv` tách module, có seam test `ProcessOrderForTestsAsync` / `AdvanceActionsForTestsAsync`, có `TimeProvider`, `StateSnapshotBuilder` tách khỏi actor; `InboundMqttMessage` đã gom order/instantActions/notifications; SignalR + REST + UI fleet/trace đã có chỗ để gắn finding.

## 3. Đề xuất kiến trúc (3 lớp)

```
┌────────────────────────────── Conformance (Core, thuần, test được) ─────────────────────────────┐
│ RuleCatalog (data: ruleId, nhóm, severity, specRef, mô tả, check/mutate)                        │
│ OrderConformanceValidator  ── validate tĩnh 1 message (stateless, trả list Finding)             │
│ OrderLifecycleTracker (state machine/AGV) ── orderId/updateId/headerId, released set,           │
│                                               anchor, pending base request, timeout             │
│ ScenarioGenerator ── BaselineOrderFactory + MutationCatalog + OracleTable                       │
└──────────────────────────────────────────────────────────────────────────────────────────────────┘
          ▲ ProtocolEvent (order/instantActions/state/parseError)          ▼ Finding
┌─────────────────────────────┐                               ┌───────────────────────────────────┐
│ ConformanceService (API)    │  ring + JSONL + SignalR + REST │ Active runner (test/fuzz)         │
│ nghe event từ VirtualAgv +  │◄──────────────────────────────►│ in-process: VirtualAgv test seam   │
│ (tuỳ chọn) MQTT wildcard     │                               │ live: fake master / test AGV       │
│ `uagv/v2/+/+/order|instant…` │                               └───────────────────────────────────┘
└─────────────────────────────┘
```

### 3.1. Event vào monitor

- **Nguồn chính**: mỗi `VirtualAgv` phát `ProtocolEvent` ngay tại `OnMessageReceived` (trước khi actor xử lý) và sau mỗi lần state publish / đổi trạng thái nội bộ (`newBaseRequest` bật/tắt, error order thêm/xóa, node hoàn thành). Có `Seq`, `TimestampUtc`, `AgvSerial`, `Kind`, `Topic`, `RawPayload`, `ParseError`.
- **Nguồn bổ sung (optional)**: 1 MQTT client riêng subscribe wildcard `uagv/v2/+/+/order`, `.../instantActions`, `.../state` để bắt message gửi tới serial **không có trong fleet** (không AGV nào subscribe nên nguồn chính không thấy). Dedupe theo `(topic, payload, timestamp)` hoặc `(serial, kind, headerId)` để tránh trùng khi cả hai nguồn cùng thấy.
- **QoS/duplicate**: message trùng y hệt (QoS1 redelivery, cùng headerId + payload) bỏ qua, không tính là headerId vi phạm; chỉ vi phạm khi headerId **giảm** hoặc trùng headerId với payload khác.

### 3.2. Finding & phân biệt profile

```csharp
public sealed record ConformanceFinding(
    string RuleId,            // vd "VDA-ORD-UPDATE-ANCHOR"
    string AgvSerial,
    string Severity,          // INFO | WARNING | ERROR | FATAL | CRITICAL (map theo VDA5050 errorLevel)
    string Profile,           // "vda5050-2.0" | "vda5050-2.1" | "acs-compat"
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc,
    int Count,
    string Summary,           // câu ngắn tiếng người
    string Expected,
    string Actual,
    string EvidenceJson,      // message/topic/headerId/orderId/updateId/nodeId/seq…
    string SpecRef);          // nhóm luật, không cần số mục chính xác
```

Quan trọng: phải tách **hai chế độ đánh giá** để tránh báo động giả:

- `strict` (VDA5050 reference): mọi luật MUST đều ERROR/FATAL.
- `acs-compat`: nới một số luật mà ACS hiện dùng theo dialect riêng (ví dụ rolling order update không gửi đủ prefix released như spec, hoặc field `acs.*` trong actionType, mapId remap). Vi phạm luật nới → severity `INFO/WARNING` + đánh dấu "ACS dialect", vẫn ghi finding nhưng không fail CI.

Cấu hình theo profile trong `appsettings`/`runtime-config.json`, cho phép override severity từng ruleId (ví dụ tắt tạm rule gây nhiễu).

### 3.3. Rule catalog đề xuất (nhóm chính)

| RuleId (ví dụ) | Nhóm | Nội dung kiểm tra | Nguồn | Mức gợi ý |
|---|---|---|---|---|
| `VDA-HDR-ID-MONO` | Header | `headerId` tăng đơn điệu theo (AGV, topic), không lặp payload khác | order/instantActions | ERROR |
| `VDA-HDR-IDENTITY` | Header | `manufacturer`/`serialNumber` payload khớp topic, `version` hợp lệ & nhất quán | order/instantActions | ERROR |
| `VDA-HDR-TIMESTAMP` | Header | timestamp ISO-8601 parse được, không lùi quá ngưỡng (clock skew) | order/instantActions | WARNING |
| `VDA-ORD-SEQ-INTERLEAVE` | Order tĩnh | node seq chẵn, edge seq lẻ, xen kẽ, bắt đầu node seq 0, kết thúc theo profile | order | ERROR |
| `VDA-ORD-EDGE-CHAIN` | Order tĩnh | `edge.startNodeId`/`endNodeId` nối đúng node liền trước/liền sau; edgeId/nodeId duy nhất | order | ERROR |
| `VDA-ORD-ID-UPDATE` | Lifecycle | orderId mới ⇒ `orderUpdateId == 0`; cùng orderId ⇒ `updateId == prev + 1`; không lùi/không nhảy cóc | order | ERROR |
| `VDA-ORD-UPDATE-ANCHOR` | Lifecycle | update phải có anchor `(nodeId, sequenceId)` thuộc order hiện tại (base/horizon) | order | ERROR |
| `VDA-ORD-UPDATE-PREFIX` | Lifecycle | node/edge trước anchor (đặc biệt đã released) không đổi/xóa; prefix giữ nguyên | order update | ERROR (strict) / WARNING (acs-compat) |
| `VDA-ORD-RELEASED-MONO` | Order tĩnh/update | base liên tục từ đầu, không released sau unreleased; released không quay lại false | order/update | ERROR |
| `VDA-ORD-ACTION-UNIQUE` | Action | `actionId` không rỗng, duy nhất trong order & instantActions & không trùng action đang chạy; `blockingType` ∈ {NONE,SOFT,HARD}; `actionType` không rỗng | order/instantActions | ERROR |
| `VDA-ORD-MAP` | Order | `nodePosition.mapId` khớp map hiện tại của AGV (hoặc bảng map mapping khai báo) | order | WARNING/ERROR |
| `VDA-IA-CANCEL-FOLLOWUP` | Lifecycle | sau `cancelOrder`, fleet không gửi tiếp update cùng orderId; state AGV đã clear order theo profile | order + state | ERROR |
| `VDA-IA-DURING-MANUAL/OFFLINE` | Lifecycle | order gửi khi AGV MANUAL/OFFLINE/chưa `positionInitialized` (đánh dấu, tuỳ profile) | order + state | WARNING |
| `VDA-AGV-REJECT-HANDLING` | Phản ứng fleet | sau khi AGV reject/`newBaseRequest=true`, master gửi base mới (updateId tăng, anchor hợp lệ) trong SLA; không spam lại y nguyên message lỗi | order + state | ERROR |
| `VDA-AGV-HORIZON-TIMEOUT` | Phản ứng fleet | AGV báo `newBaseRequest`/gần hết horizon mà master không gửi update trong ngưỡng | state + order | WARNING |
| `VDA-STATE-CONSISTENCY` | State (self-check) | state simulator publish tự hợp lệ: `driving` ⇒ velocity, `lastNodeId` thuộc order, nodeStates/edgeStates đúng horizon, orderId rỗng khi không có order, actionStates khớp order | state published | ERROR |
| `ACS-UNKNOWN-AGV` | Fleet | order/instantActions tới serial không có trong fleet/không online | wildcard MQTT | WARNING |
| `ACS-DUP-ASSIGNMENT` | Fleet (mở rộng) | hai AGV được giao cùng node/edge/đích trong cửa sổ thời gian (nếu có map graph để suy ra) | order nhiều AGV | WARNING |
| `ACS-PUMP-CONSISTENCY` | Tích hợp ACS | transaction `AgvName` ↔ order xuống đúng AGV, `CommandAccepted` ↔ AGV thực sự nhận order trong SLA | Pump + MQTT | WARNING |

Ghi chú: tên/mã rule có thể đổi; quan trọng là **catalog dữ liệu hoá** (JSON/CSV/record) để UI/API/test generator cùng đọc một nguồn, không hard-code rải rác.

## 4. Lớp B — Passive monitor: cách hoạt động

1. `OrderLifecycleTracker` (thuần, không I/O) giữ state theo AGV: `lastHeaderId{order, instantActions}`, `currentOrder` (đã merge theo profile), `currentOrderId/updateId`, tập `(nodeId,seq)` đã released, `lastNodeId/lastSeq`, `pendingBaseRequestSince`, `lastRejectAt`, `cancelledOrderIds`, danh sách actionId active.
2. Mỗi `ProtocolEvent` đi qua `OrderConformanceValidator` (kiểm tra tĩnh) → các finding; sau đó `OrderLifecycleTracker.Apply(evt)` cập nhật state và phát finding chuyển trạng thái (updateId nhảy, anchor mất, prefix đổi, reject rồi master spam…).
3. `StateEvent` (state publish / snapshot) đi qua self-check + rule phản ứng fleet (`VDA-AGV-REJECT-HANDLING`, horizon timeout dùng timer/TimeProvider, test được bằng fake time).
4. `ConformanceService` (singleton API):
   - lưu findings **aggregate theo (ruleId, agvSerial, evidence key)** (Count, First/LastSeen) trong ring buffer + JSONL `data/conformance/findings-yyyyMMdd.jsonl` (xoay vòng/giới hạn dung lượng, xoá theo ngày).
   - SignalR: event `ConformanceFinding` (chỉ push finding mới hoặc Count thay đổi đáng kể, tránh spam).
   - REST:
     - `GET /api/simulator/conformance/rules` — catalog + severity hiệu lực theo profile.
     - `GET /api/simulator/conformance/findings?agv=&rule=&severity=&since=` — danh sách aggregate; `?raw=true` trả evidence.
     - `GET /api/simulator/conformance/report` — tổng hợp pass/fail/unknown theo rule, per AGV, khoảng thời gian; format xuất JUnit XML/JSON cho CI.
     - `DELETE /api/simulator/conformance/findings` — reset (trước khi chạy test thủ công).
   - UI: trang `Conformance` (feature mới `features/conformance/{api,hooks,components,pages}` theo đúng quy ước `docs/architecture.md`): bảng findings nhóm theo rule/AGV, filter severity, expand xem raw payload/expected/actual, nút "Run active suite"/"Export report".
5. Không thay đổi hành vi `VirtualAgv`: monitor chỉ quan sát. Muốn simulator **tự phản ứng chuẩn hơn** (ví dụ trả errorType chuẩn thay vì "orderError") là thay đổi riêng, có thể làm sau khi có finding để so sánh trước/sau.

## 5. Lớp C — Tự sinh test tự động (Active conformance)

Mục tiêu: **mỗi rule trong catalog có ít nhất một test âm bản tự sinh**, không phải viết tay từng kịch bản; thêm rule mới = thêm 1 entry catalog + mutation, coverage tự tăng.

### 5.1. Thành phần

- `BaselineOrderFactory`: dựng order hợp lệ tối thiểu từ map graph (nếu có) hoặc chain tổng quát `N0(0) -E1(1)- N1(2) -E3(3)- N2(4)` với đủ nodePosition, action pick/drop mẫu; tham số hoá: số node, horizon (released suffix), loại action, AGV, orderId.
- `MutationCatalog`: map `ruleId → (operator, tham số)`. Mutation operator tối thiểu:
  - **Field perturb**: `orderUpdateId` lùi/nhảy cóc/sai khi order mới; `headerId` lùi/trùng; `version` sai; sai manufacturer/serial; `blockingType` ngoài enum; `actionType` rỗng; `actionId` trùng; `sequenceId` lệch chẵn/lẻ.
  - **Structural**: xoá node/edge giữa; đổi `startNodeId`/`endNodeId`; đảo thứ tự; lặp sequenceId; bỏ node anchor (update bắt đầu ở node lạ); đổi node trong prefix; released=false sau released=true; released=true sau unreleased; thêm node sau horizon; sửa edge đã released.
  - **Lifecycle/temporal**: gửi update trước khi base trước đó xong; gửi order mới khi chưa cancel; cancelOrder rồi vẫn gửi update; gửi order khi MANUAL/OFFLINE; reject rồi gửi lại y nguyên message; không trả base sau `newBaseRequest` (timeout); gửi order tới serial không tồn tại; 2 order cùng orderId khác nội dung.
  - **Fleet/ACS**: 2 AGV cùng node/edge; Pump transaction AgvName không khớp serial nhận order.
- `OracleTable`: `ruleId → expectedOutcome` gồm 2 loại:
  - `MonitorFinding(ruleId, minSeverity)`: passive monitor phải báo finding đúng ruleId (dùng để test chính bộ kiểm tra).
  - `AgvReaction`: simulator phải từ chối/publish state đúng (errorLevel, errorType, `newBaseRequest`, state không đổi orderId, không chạy node vi phạm...). Dùng seam in-process để assert nhanh, deterministic (TimeProvider giả, không cần broker).
- `ScenarioRunner`:
  - **In-process (xUnit)**: `OrderAndStateTests`/`ConformanceTests` — chạy toàn bộ baseline + mutation trên `VirtualAgv` test seam và trên `OrderLifecycleTracker`; mỗi rule là 1 `[Theory]` data-driven, fail nếu oracle không đạt. Có thể sinh luôn file JSON test vector để xem lại.
  - **Live harness**: `POST /api/simulator/conformance/run` chọn 1 AGV test (hoặc tạo AGV ảo riêng, có flag `conformanceTestAgent` để không lẫn fleet thật), đóng vai "master giả" publish order/instantActions lên MQTT, thu state của AGV + finding của monitor, so oracle, trả report. Có thể chạy biến thể "bơm qua ACS thật" nếu muốn kiểm tra cả đường ACS (khó hơn, cần API điều khiển order — để sau).
  - **Stateful fuzz**: random walk qua state machine hợp lệ (new order → update hợp lệ → pause/resume → cancel → new order …), seed cố định; property: AGV không crash, state luôn nhất quán (`VDA-STATE-CONSISTENCY` không lỗi), delta injected ↔ finding tương ứng. Chạy N vòng trong CI nightly, seed in ra log để reproduce.
- **Coverage**: report ruleId nào có test pass/fail/chưa có test; CI fail nếu rule MUST chưa có test hoặc test fail. Xuất JUnit XML để hiển thị trên pipeline.

### 5.2. Luồng "tự ra cách test"

```
RuleCatalog ──► Generator: baseline hợp lệ + mutation(rule) + oracle(rule)
                         │
                         ├─► in-process xUnit (dotnet test) ──► JUnit + coverage theo ruleId
                         └─► live scenario runner (REST/CLI) ──► findings + report
```

Có thể bổ sung (tuỳ chọn, sau này): dùng LLM gợi ý thêm mutation/kịch bản biên từ mô tả rule/spec, nhưng **mọi test sinh ra vẫn phải qua oracle deterministic** và được đưa vào catalog review; không để LLM làm oracle. Cách mutation-based này đảm bảo coverage đầy đủ và CI ổn định, không cần AI.

## 6. Lộ trình triển khai đề xuất

| Phase | Nội dung | Deliverable | Ước lượng |
|---|---|---|---|
| **P0** | Rule catalog + `OrderConformanceValidator` tĩnh (seq interleave, edge chain, released, action, header identity) + unit test | Core class thuần + tests; chưa nối runtime | 1–2 ngày |
| **P1** | Passive monitor MVD: `ProtocolEvent` từ `VirtualAgv.OnMessageReceived`, `OrderLifecycleTracker` (updateId/anchor/prefix/released/headerId), findings ring + JSONL, SignalR event, REST findings/rules, log warning | Phát hiện được lỗi fleet trên live traffic; chưa cần UI | 3–5 ngày |
| **P2** | Rule phản ứng fleet (newBaseRequest/reject timeout dùng TimeProvider, wildcard unknown AGV, cancel follow-up, state self-check) + UI Conformance + report/export JUnit | Trang UI + API report + persistence | 2–4 ngày |
| **P3** | Active generator: `BaselineOrderFactory` + `MutationCatalog` + `OracleTable` + in-process theory tests cho ~15–20 rule đầu; live runner endpoint cho 1 AGV test | Bộ test tự sinh + coverage report + CI | 4–6 ngày |
| **P4** | Stateful fuzz + ACS/Pump consistency (`ACS-PUMP-CONSISTENCY`, `ACS-DUP-ASSIGNMENT` nếu có map graph) + profile 2.0/2.1 + tuning false-positive từ dữ liệu thật | Nightly fuzz, báo cáo coverage đầy đủ | 3–5 ngày |

Tổng ~2–3 tuần cho bản đầy đủ; **P1 nên làm trước** vì tốn ít công mà trả lời ngay câu hỏi "fleet tôi có đang điều phối sai luật không?".

## 7. Tiêu chí nghiệm thu (ví dụ)

- Bơm order có `orderUpdateId` nhảy 0→2 → monitor báo `VDA-ORD-ID-UPDATE` ERROR kèm orderId, updateId cũ/mới, raw payload; AGV test seam từ chối với errorLevel ≥ WARNING hoặc `newBaseRequest=true` (theo oracle).
- Update bắt đầu ở node không có trong order hiện tại → `VDA-ORD-UPDATE-ANCHOR`; AGV in-process không đổi `_currentOrder`, bật `newBaseRequest`.
- Fleet gửi order mới `orderUpdateId=3` khi AGV đang chạy order cũ → **không còn im lặng**: có finding `VDA-ORD-ID-UPDATE` / `VDA-ORD-ID-NEW` và (nếu bật strict) AGV reject có lý do.
- Sau khi AGV reject update, master gửi lại đúng message cũ 3 lần trong 30s → `VDA-AGV-REJECT-HANDLING`.
- Mỗi ruleId trong catalog có `generatedTests >= 1`, tất cả pass; `GET /conformance/report` hiển thị coverage; CI fail nếu rule MUST không có test hoặc có finding ERROR trong bộ test.
- Chạy live 24h với ACS thật: không crash, JSONL xoay vòng giới hạn, không có finding severity ERROR do false-positive của chính simulator (nếu có → nới profile/tắt rule có lý do).

## 8. Rủi ro & điều cần thống nhất trước khi code

1. **Compatibility mode vs strict**: README đang nói simulator là "compatibility receiver, not protocol reference". Cần chốt: monitor mặc định chạy profile `acs-compat` (nới luật rolling update) hay `strict`? Đề xuất: mặc định `acs-compat` cho live, bật `strict` khi chạy active suite/CI; hiển thị rõ finding nào chỉ là ACS dialect.
2. **VDA5050 version**: model đang mặc định 2.0.0 nhưng code có xử lý `pause/resume` (2.1) và `startPause/stopPause`. Catalog nên có `versions` để rule khác nhau giữa 2.0/2.1; cần xác nhận ACS đang dùng version nào.
3. **False positive từ dữ liệu thật**: trước khi bật ERROR tự động, nên chạy shadow mode (chỉ ghi finding) với traffic thật 1–2 ngày, xem các pattern ACS thực tế gửi (rolling update, custom field, mapId remap, QoS duplicate) để chốt profile.
4. **Không làm hỏng hành vi hiện tại**: monitor là observer; thay đổi cách AGV reject/errorType nên tách PR riêng, có test golden để không vỡ tương thích ACS.
5. **Lưu trữ**: JSONL xoay theo ngày/giới hạn MB; nếu cần truy vấn lâu dài mới cân nhắc SQLite (repo hiện dùng JSON file, giữ đơn giản trước).
6. **Wildcard MQTT**: cần broker cho phép subscribe `uagv/v2/+/+/#` cho account simulator; nếu không, vẫn chạy được phần lớn rule bằng nguồn event per-AGV (chỉ mất `ACS-UNKNOWN-AGV`).
7. **Rule nào là "fleet sai" vs "simulator chưa chuẩn"**: finding do monitor phát là lỗi phía master (fleet) theo spec; còn state self-check fail là simulator cần sửa — tách 2 nhóm trong UI/report để không lẫn trách nhiệm.

## 9. Kết luận

- Câu trả lời ngắn: **có, nên làm cả hai**, nhưng ưu tiên **passive monitor trước** (phát hiện fleet điều phối sai VDA5050 ngay trên traffic thật, không cần sửa ACS), rồi **active generator** để biến rule catalog thành bộ test tự động/CI và test chính simulator.
- Điểm khởi đầu rẻ nhất: P0 + P1 (`OrderConformanceValidator` + `OrderLifecycleTracker` + event từ `VirtualAgv.OnMessageReceived` + REST findings), không đụng hành vi actor, không đổi contract MQTT của simulator.
## 10. Đã triển khai (P1-lite, VDA5050 2.1)

- `Core/Services/Conformance/Vda5050ConformanceChecks.cs`: kiểm tra tĩnh order/instantActions (version 2.1, timestamp, sequence chẵn/lẻ + xen kẽ + liên tục, edge chain, released prefix, mapId, actionId/blockingType...).
- `Core/Services/Conformance/OrderConformanceTracker.cs`: state theo AGV (headerId, orderUpdateId, anchor, prefix/released qua update, cancelOrder, topic identity...).
- `VirtualAgv.Mqtt.cs`: gọi tracker ngay khi nhận `order` / `instantActions` ACS gửi; gắn findings vào `InboundMqttMessage`; ghi log `[VDA5050][PASS]` / `[VDA5050][SEVERITY] {RuleId} ...` ra `logs/simulator-*.log`.
- `InboundMqttMessageDto` trả thêm `findings`; web `AgvMqttTracePanel` có tab **VDA5050 2.1**, tag OK/finding trên từng message, chi tiết expected/actual trong modal.
- Version VDA5050 publish mặc định đổi `2.0.0` → `2.1.0` (khớp ACS đang dùng 2.1).
- Test: `tests/.../Vda5050ConformanceTests.cs`.

Cách đọc khi chạy: mở AGV control → MQTT monitor (tab `VDA5050 2.1`), hoặc xem `src/ACS.Simulator.API/logs/simulator-YYYYMMDD.log` (chạy service có thể ở thư mục cài đặt).