# ABB 机器人通信协议（v1.0 草案）

> 依据：`docs/上位机任务清单.md` 第二节通信接口与第四节流程编排、`docs/开发规范.md` 第 11 节错误码表、
> 代码实现 `src/SpectroscopicAnalysis.Host/DeviceInterface/Abb/`（`AbbCommandIds` / `AbbMessage` / `AbbConnectionOptions` / `AbbRobotServer`）。
> **状态：占位草案**——命令号与负载字段以机器人侧 RAPID 程序联调确认为准，调整须先在 `AbbCommandIds` 登记再使用。
> 例外：§4.3 纯文本握手 `CAMER_READY` / `CAMER_OK` 已在上位机侧实现并接线（2026-12-29，`Workflow/RobotVisionCaptureService`），待真机复测；
> `GRAB_READE` / `GRAB_OK` 夹爪夹紧握手同为 §4.3 已实现（2026-12-29，`Workflow/RobotGripperClampService`），待真机复测；
> `PING` / `PONG` 链路心跳同为 §4.3 已实现（2026-12-29，`AbbRobotServer` 通信层内置自动应答），待真机复测。
>
> **通信通道决策（2026-12-09）**：机器人任务通道采用上位机 TCP 服务端 + 机器人 RAPID SocketClient + 换行分帧 JSON；曾评估 PC SDK（RAPID 变量握手）方案，结论：PC SDK 仅作未来运维/诊断的候选补充（控制器备份/日志/模式事件），**不替代**任务通道。

## 一、定位与设计原则

上位机与 ABB 机器人**直连通信**（TCP/IP Socket），承担流程编排中机器人执行的环节：样品取放（生产/标准化/检查样）、测高、任务取消与复位。与既有 GNR 光谱仪协议风格对齐（JSON、命令号、RESPONSE 语义），降低两套协议的理解与维护成本。

设计原则：

1. **风格对齐 GNR 协议**：换行分帧 JSON UTF-8、扁平信封 + 命令号、文本时间戳；
2. **上位机为服务端**：机器人 RAPID `SocketConnect` 主动接入，断线由机器人侧重连，上位机只监听与收发；
3. **任务驱动而非点动驱动**：一次下发携带完整任务上下文（任务号/类型/样品编号/抓取高度），机器人自治执行并异步上报进度结果，上位机不做实时步进控制；
4. **安全预检不进协议**：`SafetyOK` / `RobotReady` / `SparkStandReady` 仍从汇川 PLC 经 Modbus TCP 读取预检（AGENTS 规则 5），机器人直连通道只承载任务与回执，不承载安全连锁信号源。

## 二、连接模型

| 项 | 约定 | 代码/配置锚点 |
|---|---|---|
| 角色 | 上位机 `TcpListener` 监听；机器人 RAPID `SocketCreate`+`SocketConnect` 为客户端 | `AbbRobotServer` |
| 监听地址/端口 | `appsettings.json "Abb"` 节，默认 `0.0.0.0:9100` | `AbbConnectionOptions.Host/Port` |
| 连接数 | 单机器人连接假设；新接入**替换**旧连接（旧的先关闭），防机器人重启后旧半开连接占位 | `AbbRobotServer.ReplaceRobot` |
| 断线处理 | 上位机不重连，继续监听等待机器人重接（间隔 `ReconnectIntervalMs`）；机器人侧自主重连 | `ExecuteAsync` 主循环 |
| 收发串行化 | 发送经 `SemaphoreSlim` 串行（单连接顺序下发）；接收为单读循环 | `SendAsync` / `ReadLoopAsync` |
| 心跳 | 双向两层：机器人周期上报**命令号 100 状态上报**兼作存活心跳，上位机连续 `HeartbeatLossThreshold` 个周期未收到 → 判定通信中断，触发 `HeartbeatLost` 安全状态评估（同 PLC 口径）；机器人另可周期发**纯文本 `PING`** 探测上位机在线，服务端自动回 `PONG`（§4.3） | 轮询周期 `PollIntervalMs`（默认 1000ms） |
| 通信日志 | 收发报文独立留痕 `logs/abb/` | `DeviceLogFileWriter` |
| 网络隔离 | 与 Modbus TCP 同等约束：独立 VLAN / 防火墙白名单，仅机器人与上位机可达 | 任务清单第二节安全约束 |

## 三、帧格式

换行分帧：**单行 UTF-8 JSON + `'\n'`（0x0A）结束**。负载内不得含换行符。

信封字段（`AbbMessage`）：

| 字段 | 类型 | 说明 |
|---|---|---|
| `id_command` | int | 命令号（见第四节命令集） |
| `timestamp` | string | 发送时间戳，`yyyy-MM-dd HH:mm:ss` 本地时间 |
| `data` | string | 命令负载 JSON **文本**（嵌套 JSON 序列化为字符串；空负载传 `"{}"`） |

信封示例（机器人状态上报）：

```json
{"id_command":100,"timestamp":"2026-12-09 10:15:30","data":"{\"mode\":\"AUTO\",\"task_id\":\"S20261209001\",\"err_count\":0}"}
```

负载在信封内为字符串是刻意设计（`AbbMessage.Data`）：联调确认指令集前不锁定强类型 DTO，RAPID 侧拼接/解析负担最小；联调确认后再按命令定义各 DTO 强类型化（同 GNR 协议演进路径）。

## 四、命令集

命令号为**单一来源** `AbbCommandIds`（占位草案）。方向：机器人→上位机为上报（Report，1xx），上位机→机器人为下发（Dispatch，2xx）。

### 4.1 上报类（机器人 → 上位机）

#### 100 机器人状态上报（`StatusReport`）

- **时机**：机器人周期上报（建议与上位机轮询周期同量级，默认 1000ms，可配置）；兼作存活心跳；状态变化时立即追加一帧。
- **data 字段**：

| 字段 | 类型 | 说明 |
|---|---|---|
| `mode` | string | 运行模式：`AUTO` / `MANUAL` / `UNKNOWN` |
| `task_id` | string | 当前执行任务号，空闲传 `""` |
| `motion_running` | bool | 是否运动中 |
| `e_stop` | bool | 急停状态（true=急停按下） |
| `err_count` | int | 控制器活动错误计数 |
| `speed_ratio` | int | 速度倍率百分比（0–100） |

- **上位机处理**：更新连接健康与机器人状态展示；`e_stop=true` 或超阈值未收到 → 触发 `HeartbeatLost` 安全状态评估；下发任务前此处状态须为非急停且非运动中。

#### 101 任务完成上报（`TaskFinishedReport`）

- **时机**：任务（200 下发的取放任务）执行终态时上报，一任务恰好一帧；亦作为 200 的**最终应答**。
- **data 字段**：`task_id`（string，回传下发任务号）、`success`（bool）、`error_code`（int，成功传 0，失败见第七节机器人侧错误码）、`error_info`（string，失败原因中文描述，成功传 `""`）、`duration_ms`（int，执行耗时）。

#### 102 测高结果上报（`HeightMeasuredReport`）

- **时机**：201 测高指令的最终应答，单次测量一帧。
- **data 字段**：`task_id`（string）、`success`（bool）、`thickness_mm`（double，测得厚度，毫米；失败传 0）、`error_code` / `error_info`（同 101）。

#### 103 命令回执上报（`CommandAckReport`）【待登记】

- **时机**：机器人收到任一 2xx 下发命令后**立即**回执（接受/拒绝），先于任务执行；上位机下发后以此判定"命令已被接收"，超时未收回执按 `ReadWriteTimeoutMs` 重试（上限 `RetryCount`）。
- **data 字段**：`ack_command`（int，回执对应的下发命令号）、`task_id`（string）、`accepted`（bool，false=拒绝，如任务号重复/参数非法/机器人忙）、`error_info`（string，拒绝原因）。
- **状态**：新增命令号，实现前先在 `AbbCommandIds` 登记。

### 4.2 下发类（上位机 → 机器人）

#### 200 任务下发（`TaskDispatch`）

- **时机**：Workflow 编排在安全预检（PLC 读 `SafetyOK`/`RobotReady`/`SparkStandReady` 全真）通过后下发。
- **data 字段**：

| 字段 | 类型 | 说明 |
|---|---|---|
| `task_id` | string | 任务号（上位机生成，全流程唯一；幂等键：重复任务号机器人拒绝） |
| `task_type` | int | 任务类型：1=生产样品 / 2=标准化 / 3=检查样（与 GNR `ID_CYCLE` 取值口径一致） |
| `sample_id` | string | 样品编号 |
| `action` | string | 动作：`PLACE`（货架/进样位→激发位）/ `RETRIEVE`（激发位→归位）/ `MILL_LOAD`（→铣床，本次未配铣床预留）/ `ARCHIVE`（→归档盒） |
| `grip_height_mm` | double | 抓取高度（任务清单第八节：下铣头场景按"分析面以下固定距离"计算；标样按测高结果动态重算） |
| `source_slot` / `target_slot` | string | 起始/目标位置（货架编号-孔位，如 `A03-05`；无则传 `""`） |

- **应答**：立即收到 103 回执（接收判定），终态收到 101（结果判定）。

#### 201 测高指令下发（`MeasureHeightDispatch`）

- **data 字段**：`task_id`、`sample_id`。
- **应答**：立即 103 回执，终态 102。
- **关联**：测高结果经 Workflow 更新样品厚度档案，标样按此重算 `grip_height_mm`（任务清单第五、八节）。

#### 202 任务取消下发（`TaskCancelDispatch`）

- **data 字段**：`task_id`、`reason`（string，取消原因：`OVERRANGE` 超差 / `ESTOP` 急停 / `MANUAL` 人工干预 / `TIMEOUT`）。
- **应答**：立即 103 回执；机器人尽力中止当前动作并回 101（`success=false`，`error_code` 取对应取消码）。运动中途的可中止性由机器人侧能力决定，上位机不假设立即停止。

### 4.3 纯文本握手信号（整行原文即信号名，不走 JSON 信封）

信号名登记于 `AbbCommandIds`（`CameraReadySignal` / `CameraOkSignal` / `GrabReadySignal` / `GrabOkSignal` / `PingSignal` / `PongSignal`）：拍照握手由 `Workflow/RobotVisionCaptureService`（随宿主启动的托管服务）消费，夹爪夹紧握手由 `Workflow/RobotGripperClampService`（同模式托管服务）消费，`PING`/`PONG` 心跳由 `AbbRobotServer` 通信层内置自动应答；与上方整型命令号的 JSON 信封是两条并行约定，纯文本信号不经 `AbbMessage` 封装。

#### CAMER_READY（机器人 → 上位机：视觉拍照请求）

- **时机**：机器人把样品夹到视觉点位（相机支架方孔正下方）停稳后发送；RAPID 侧一行 `SocketSend "CAMER_READY"`，可带或不带换行（服务端对无换行残留整段上报），上位机按 `Trim()` 后精确匹配（**大小写敏感**，须按常量原样发送）。
- **上位机处理**（在后台执行，不阻塞 TCP 读循环）：
  1. 预检：VM 方案已加载且解析出表面识别流程（`Vision:SurfaceProcedureName` → 流程名含"表面" → 首个流程），否则报警 4020，不开灯、不回复；
  2. 开相机灯：向 PLC 相机灯地址（`plc-addresses.json` `CameraLight`，默认 `MB3008`）写 `OnValue`，失败报警 4006、不执行流程、不回复；
  3. 单次执行表面识别流程（与视觉页「表面识别」按钮同一流程）；
  4. 流程返回后保持 `Vision:RobotCaptureLightHoldMs`（默认 3000ms），随后关灯（写 `OffValue`）；关灯失败报警 4006 但不影响回复；
  5. 原文回 `CAMER_OK`。
- **失败约定**：方案未加载（4020）、开灯失败（4006）、流程执行失败（4023）一律**不回复**，由机器人侧超时处理；上位机侧无失败信号。
- **重入**：序列进行中（收到 CAMER_READY 起、发出 CAMER_OK 止）再收到 CAMER_READY 只记警告并忽略，机器人侧须等超时后重发。
- **错误上下文**：以上报警均进统一错误链，通信报文在 `logs/abb/` 留痕，序列步骤写主控台运行日志（类目「机器人视觉拍照」）。

#### CAMER_OK（上位机 → 机器人：拍照完成）

- **时机**：表面识别流程执行成功、保持期满、灯已关后原文下发；`SocketReceive` 读到该行即机器人可退离视觉点位。
- **负载**：无（不携带识别结果；坐标回传待后续需要时另议）。
- **回复失败**（机器人已断开）报警 4016，照片与关灯均已完成。

```
机器人                                   上位机
  │ 夹样到视觉点位停稳
  │ ──── "CAMER_READY" ───────────────▶ │ 预检 → 开灯(MB3008=1) → 表面识别流程
  │                                     │ 流程返回 → 保持 3000ms → 关灯(MB3008=0)
  │ ◀───────────────── "CAMER_OK" ──── │
  │ 退离视觉点位
```

#### GRAB_READE（机器人 → 上位机：夹爪夹紧请求）

- **时机**：机器人运动到抓取工位（样品正上方/夹取位）请求夹爪夹紧时发送；RAPID 侧一行 `SocketSend "GRAB_READE"`（信号文本以机器人侧发送原文为准），可带或不带换行，上位机按 `Trim()` 后精确匹配（**大小写敏感**，须按常量原样发送）。
- **上位机处理**（在后台执行，不阻塞 TCP 读循环）：
  1. 向夹爪控制地址（`plc-addresses.json` `GripperCommand`，默认 `MB3012`）写「闭」值（`CloseValue`，默认 5），失败报警 4006、不回复；
  2. 按 `Workflow:GripperClampPollIntervalMs`（默认 200ms）轮询夹爪反馈地址（`GripperFeedback`，默认 `MB3014`）：读到「已夹紧」值（`ClampedValue`，默认 3）→ 原文回 `GRAB_OK`；
  3. 读到「故障」值（`FaultValue`，默认 4）报警 4008、不回复；等待超 `Workflow:GripperClampFeedbackTimeoutMs`（默认 10000ms）未夹紧报警 4008、不回复；反馈读取失败报警 4006、不回复。
- **失败约定**：以上失败一律**不回复**，由机器人侧超时处理；上位机侧无失败信号。
- **重入**：序列进行中（收到 GRAB_READE 起、发出 GRAB_OK 止）再收到 GRAB_READE 只记警告并忽略，机器人侧须等超时后重发。
- **错误上下文**：以上报警均进统一错误链，通信报文在 `logs/abb/` 留痕，序列步骤写主控台运行日志（类目「机器人夹爪夹紧」）。

#### GRAB_OK（上位机 → 机器人：夹爪已夹紧）

- **时机**：夹爪反馈读到「已夹紧」值后原文下发；`SocketReceive` 读到该行即机器人可携带样品退离抓取工位。
- **负载**：无。
- **回复失败**（机器人已断开）报警 4016，夹爪夹紧动作已完成。

```
机器人                                   上位机
  │ 运动到抓取工位
  │ ──── "GRAB_READE" ────────────────▶ │ 夹爪写「闭」(MB3012=5)
  │                                     │ 轮询反馈 MB3014 → 读到 3（已夹紧）
  │ ◀───────────────── "GRAB_OK" ──── │
  │ 携样退离抓取工位
```

#### PING / PONG（机器人 → 上位机：通信链路存活心跳）

- **时机**：机器人侧周期整行发送 `PING`（建议 1–5s 量级，与上位机 `"Abb":PollIntervalMs` 同量级即可；周期与超时值联调锁定），用于检测上位机在线；可带或不带换行，上位机按 `Trim()` 后精确匹配（**大小写敏感**，须按常量原样发送）。
- **上位机处理**：`AbbRobotServer` 通信层收到即自动原文回 `PONG`（内置应答，不经事件消费方、不依赖宿主服务接线；经发送闸与任务下发串行化，不阻塞 TCP 读循环）。`PING`/`PONG` 均在 `logs/abb/` 通信日志留痕，`PING` 行照常触发原文行事件（调试页报文可见）。
- **与 100 状态上报心跳的分工**：100 状态上报（§4.1）是应用层心跳，上位机据此判**机器人**存活并携带运行状态；`PING`/`PONG` 是机器人侧探测**上位机**在线的最简链路握手，二者方向相反、互不替代。机器人侧超时未收到 `PONG` 按上位机离线处理（暂停任务等待/报警，策略由机器人侧定义）。
- **应答失败**（机器人已断开）：报警 4016 进统一错误链，不影响读循环继续收包。

```
机器人                                   上位机
  │ ──── "PING"（周期） ──────────────▶ │
  │ ◀───────────────── "PONG" ─────── │ 通信层自动应答
```

## 五、超时 / 重试 / 幂等约定

| 项 | 值 | 来源 |
|---|---|---|
| 单次收发超时 | `ReadWriteTimeoutMs`（默认 5000ms） | `"Abb"` 节 |
| 下发无 103 回执 | 按 `ReadWriteTimeoutMs` 超时，重试上限 `RetryCount`（默认 3），耗尽走 LoggingAlarm 报警，不无限重试 | 同上 |
| 任务终态等待 | Workflow 侧独立超时（任务执行可能远长于通信超时），取 `WorkflowOptions` 集中配置；超时发 202 取消并报警 | `Workflow/WorkflowOptions.cs` |
| 心跳判失 | 连续 `HeartbeatLossThreshold` 个 `PollIntervalMs` 未收到 100 状态上报 → `HeartbeatLost` | `"Abb"` 节（新增项，实现时登记） |
| 幂等 | `task_id` 全流程唯一；机器人对重复 `task_id` 的 200 回 103 `accepted=false` | 协议约定 |
| 时序约束 | 同一任务未到终态（101/102）前，上位机不得向机器人下发下一任务（单连接顺序下发，串行任务队列由 Workflow 编排层保证） | 协议约定 |

## 六、安全与状态机对齐

- **预检不替代**：下发前 `SafetyOK` / `RobotReady` / `SparkStandReady` 预检**仍经 PLC（Modbus TCP）**读取；机器人直连通道的 100 状态上报仅作辅助展示与非急停判定。
- **样品位置一致性**（AGENTS 规则 8）：`source_slot`/`target_slot` 必须与软件记录一致，不一致 Workflow 拒绝下发并报警，不切入自动模式。
- **任务状态机映射**（任务清单第四节）：机器人环节对应 `Preparing → Placing`（200 `PLACE`）、`Analyzing` 结束后取件（200 `RETRIEVE`）、`Archiving`（200 `ARCHIVE`）；SCT 子状态 `Retrieving / MeasuringHeight / Returning` 分别对应 200 `RETRIEVE`、201、200 归位。`Milling` 相关（`MILL_LOAD`）本次预留不启用。
- **急停联动**：100 上报 `e_stop=true` 或 PLC 急停信号任一触发 → Workflow 暂停任务队列，已下发未终态任务发 202 取消；急停恢复需人工复位后重新预检。

## 七、错误码映射

| 层 | 错误码 | 归属 |
|---|---|---|
| 配置非法 | 4015（`AbbConnectionConfigInvalid`） | 上位机，`"Abb"` 节校验快速失败（已登记） |
| 通信失败 | 4016（`AbbRobotCommFailed`） | 上位机，TCP 监听/收发/JSON 解析异常（已登记） |
| 机器人执行失败 | 101 终态回传 `error_code`，取值沿用任务清单第九节设备侧错误码：1001 抓取失败 / 1002 未检测到样品 / 2001 下压异常 / 3001 安全门 / 9001 急停；扩展码联调时在任务清单登记后使用 | 机器人侧 |
| 103 拒绝 | 仅 `accepted=false` + `error_info` 文本描述，不占用错误码（未执行不产生设备错误） | 机器人侧 |

所有 4016 与机器人执行失败均经 LoggingAlarm 统一错误链，携带 TaskID/SampleID 上下文；禁止空 catch，重试耗尽即报警。

## 八、RAPID 侧实现要点（联调参考）

- 建连：`SocketCreate` → `SocketConnect`（上位机 IP:9100）；断线检测依赖 `SocketReceive` 超时，捕获后关闭 socket 重新建连（重连间隔建议 ≥2s，防风暴）。
- 收发：`SocketReceive` 读到 `'\n'` 为一帧完整 JSON；`SocketSend` 发送时必须追加 `'\n'`；负载字符串不含换行。
- 时间戳：`CDate`/`Val` 格式化为 `yyyy-MM-dd HH:mm:ss` 本地时间。
- 100 状态上报：后台任务（非运动 TASK）周期触发，读取当前模式/任务号/`DOutput` 急停位；执行任务期间照常上报（心跳不因运动中断）。
- 103/101/102 回执：收到下发命令先回 103（参数校验通过与否），任务终态再回 101/102；两帧独立发送。
- RAPID 无原生 JSON 库：解析按定长/定序字段裁切字符串即可（负载字段顺序以上位机下发实际报文为准，联调时锁定字段顺序写入机器人侧注释）。

## 九、典型时序（生产样品放样）

```
上位机                                机器人
  │ ① Modbus 预检 SafetyOK/RobotReady/SparkStandReady（PLC）
  │ ② 200 {task_id,task_type:1,action:PLACE,grip_height,...}
  │ ────────────────────────────────▶
  │ ◀────────────────────────────────  ③ 103 {ack_command:200,accepted:true}
  │                                    ④ 机器人取件→放置激发位（期间持续 100 上报）
  │ ◀────────────────────────────────  ⑤ 101 {task_id,success:true}
  │ ⑥ 触发 GNR 120 SAMPLE_POSITIONED，激发与取数（GNR 协议）
  │ ⑦ 200 {action:RETRIEVE,...} → 103 → 101（分析完成后取件）
  │ ⑧ 201 {task_id,sample_id} → 103 → 102 {thickness_mm}（如需测高）
  │ ⑨ 200 {action:ARCHIVE,target_slot,...} → 103 → 101（归档）
```

## 十、待联调确认清单

1. 监听端口（当前占位 9100）与机器人控制器 IP / 网段规划；
2. 命令号终版（含新增 103 在 `AbbCommandIds` 登记）与各命令 `data` 字段终版，确认后按 DTO 强类型化；
3. 机器人侧 100 上报周期、断线重连参数；
4. 中止能力边界：202 取消在各运动阶段（取件中/移动中/放置中）的实际可中止性；
5. 测高传感器归属（机器人侧测头 or 视觉模块），决定 102 的数据来源与精度约定；
6. `HeartbeatLossThreshold` 取值（与 PLC 心跳口径对齐）；
7. 纯文本握手 `CAMER_READY` / `CAMER_OK`（§4.3）的真机复测：上位机侧已实现，RAPID 侧发送/接收代码、机器人侧等待 `CAMER_OK` 的超时值与重发策略待联调锁定（2026-12-29）。
8. `PING` / `PONG` 链路心跳（§4.3）：上位机侧自动应答已实现，机器人侧发送周期、等待 `PONG` 的超时值与离线处理策略待联调锁定（2026-12-29）。
9. 纯文本握手 `GRAB_READE` / `GRAB_OK`（§4.3）的真机复测：上位机侧已实现（含夹爪反馈轮询与等待上限集中配置），RAPID 侧发送/接收代码、机器人侧等待 `GRAB_OK` 的超时值与重发策略待联调锁定（2026-12-29）。
