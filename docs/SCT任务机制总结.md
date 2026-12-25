# SCT 任务机制总结

> 生成时间：2026-11-27 · 基于当前代码实现梳理（非规范文档，规范以 `docs/上位机任务清单.md`、`docs/开发规范.md` 为准）· 2026-12-22 更新：SCT 样注册不再自动入队；归档 / 废料放置后的档案处置（第十节）· 2026-12-23 更新：主控台分析流程设置与按流程编排（第十一节）

## 一、样品注册（`src/SpectroscopicAnalysis.Host/SampleManager/SampleRegistrationService.cs`）

- **注册不入队（2026-12-22 调整）**：SCT 样（标准样/检查样/控样）注册信息**入库即可用，不进入任务队列**——注册服务入库后不再向策略引擎 `SubmitTask`（原按类型入队 Standardize/ControlCheck/TypeStandardize 的映射已移除）；标准化/控制检查/类型标准化一律由策略引擎按期限届满、换牌号、检查样插入策略、人工触发等机制自行选样下发。**生产样注册不受影响**：仍逐个入队 Production 分析任务（reason "样品注册自动入队"）。
- **牌号复用（生产样/检查样/控样）**：注册表单（`RegisterSampleDialogWindow.xaml` / `SampleRegisterFormViewModel.cs`）三类样品共用「铝锭类型（纯铝/铸造铝/变形铝）+ 牌号」二级联动下拉（数据源 `CompositionStandards.GradeChoicesFor`），必选并自动合成 `"类别-牌号"` 写入 `AlloyType`；**例外——纯铝（原铝）生产样分析前牌号未知**：`SampleRegisterFormViewModel.IsRawAluminumProduction == true` 时牌号下拉替换为只读提示「原铝未知牌号，分析测得元素含量后对照判定标准表自动定级」，`AlloyType` 自动置裸 `"纯铝"` 免选牌号；服务端 `ValidateForm` 统一校验（纯铝生产样 `requireSpecificRawGrade: false` 放行裸 `"纯铝"`，检查样/控样 `requireSpecificRawGrade: true` 仍必填具体牌号）与铸造铝代号合法性；标准样（`SettingUp`）不关联牌号（数据库触发器 `trg_SCT_Sample_AlloyType_Allowed` / `_Update` 强制拦截，存量升级自动移除旧版 `TypeStdOnly` 触发器）。
- **样品直径必填（全类型）**：注册表单（`RegisterSampleDialogWindow.xaml` / `SampleRegisterFormViewModel.cs`）与注册服务 `ValidateForm` 对生产样/标准样/检查样/控样统一校验「样品直径 (mm)*」（须为大于 0 的有限数值），分别持久化至 `Production_Sample.Diameter` 与 `SCT_Sample.Diameter`（单位 mm；存量库经 `DbInitializer.EnsureCreated` 自动幂等补列，旧行保留 NULL、展示为 "—"）。
- **生产样进料位必填（2026-12-25）**：生产样注册表单增加「进料位*」下拉（手动进料位 `M01` / 进料带A `CA` / 进料带B `CB`，常量 `Data/Models/ProductionSample.cs` 的 `ProductionFeedPosition`，与三维监控进料放料位库位号同一套编码），服务端 `ValidateForm` 同步校验；手动进料位一次只能放 1 块，注册数量 > 1 时禁止选手动位；数量 N 共用同一进料位写入 `Production_Sample.FeedPosition`（存量库经 `DbInitializer.EnsureCreated` 自动幂等补列，旧行 NULL、展示为 "—"）。SCT 样不显示该行。三维监控常量（`RobotAnimationViewModel.ManualFeedCode/FeedACode/FeedBCode`）改为引用同一常量，取值不变。
- **初始厚度非必填**：填了须 >0 且 > 最小厚度；留空合法。SCT 样必填架位、最小厚度、最大使用次数。
- **已填初始厚度** → `CurrentThickness = InitialThickness`，状态 `Normal`、激活，注册后立即可被选样。
- **未填初始厚度** → 存 **0 哨兵**（展示显示 "—"），状态置 `NeedMeasure`、不激活；**注册不再入队 HeightMeasure**，仅作兜底候选：被选中承担 SCT 操作时由编排器强制前置测高（见第四节），亦可经 SCT 管理页「测高」按钮（`ReasonManualHeightMeasure`）或人工测高登记恢复；启动自查会对仍需测高的样进报警面板提示。
- **孪生样品**：检查样兼任控样时同批创建 `-T` 后缀孪生档案（常量 `TwinIdSuffix`），同架位、`PairSampleId` 互指，检查样本体与孪生档案**共同写入选定牌号与样品直径**；孪生复制主样状态（未填厚度同样 NeedMeasure）。
- **认证标准值录入（检查样/控样）**：注册弹窗（`RegisterSampleDialogWindow.xaml` `CertValueRow` / `SampleRegisterFormViewModel.ElementValueInputs`）针对 `Control`/`TypeStd` 展示 **Al + 9 元素（Si/Fe/Cu/Mg/Zn/Mn/Ti/V/Ga）** 标准值与可选不确定度录入区（可全留空，填了须满足标准值 ∈ (0,100]、不确定度 ≥ 0 且不可只填不确定度）；注册服务 `ValidateAndParseCertifiedValues` 二次校验后，在样品入库后经 `ISctCertifiedValueRepository.ReplaceBySampleId`（`Data/Repositories/SctCertifiedValueRepository.cs`）单事务写入 `SCT_CertifiedValue`。**兼任孪生（`-T`）不重复写行**，与检查样本体共享同一套标准值——样品档案详情面板（`ViewModels/SamplesViewModel.cs` `RefreshDetailAsync`）经 `GetBySampleIdOrPair(sampleId, pairSampleId)` 回退查询并在标题旁提示「（与孪生档案 xxx 共用）」。

## 二、测高触发（`src/SpectroscopicAnalysis.Host/SctStrategy/SctStrategyEngine.cs`）

注册未填初始厚度只置 NeedMeasure、**不入队**（见第一节）。以下两条触发路径置 NeedMeasure 并入队测高：

1. **阈值联动**：分析完成后（`CheckUsageThreshold`，:950-977）`Normal` 样 `UsageCount >= MaxUsageCount` → 置 NeedMeasure + 停用 + Warning 日志 + 自动入队测高（同类型同目标去重兜底）；
2. **孪生联动**：主样达阈值后孪生同步置 NeedMeasure，**各自独立入队**，各自经 `NotifyHeightMeasured` 闭环。

选样时 NeedMeasure 样仅作兜底候选（Normal 优先），执行前由编排器强制前置测高。

## 三、测高执行与结果处理（`src/SpectroscopicAnalysis.Host/Workflow/WorkflowOrchestrator.cs`）

- **执行**（:814-840）：机器人 `MeasureHeightAsync` → 回读厚度（未回读抛异常）→ `NotifyHeightMeasured` 回喂引擎。
- **首测回填**：`InitialThickness <= 0`（0 哨兵）时首测高度**同时作为初始厚度与当前厚度**（引擎 :557-561），状态恢复 `Normal`、激活、刷 LastHeightCheckTime。
- **过薄判定**：测得厚度 < `MinThickness` → `Disabled` + 停用 + 报警 `SctThicknessBelowMinimum`（"请更换"）；无自动恢复，仅测高合格路径可恢复 Normal。
- **守卫**：阈值重判仅对 Normal 样判定，NeedMeasure 样不会被误禁/误恢复。

## 四、编排兜底

- **内联前置测高**（:287-338）：Standardize/ControlCheck/TypeStandardize 执行前若样为 NeedMeasure，先测高；**已恢复 Normal → 跳过测高继续原任务**；不合格 → 任务内换样 `ReplaceTaskSample`，**换样上限 3 次**，仍不行则任务失败。
- **队列遗留跳过**（:343-353）：HeightMeasure 任务出队时若样品已在别处闭环（恢复 Normal 或已 Disabled）→ 直接成功完成，不重复测高。

## 五、任务队列与串联

- **固定优先级**（`SctStrategyEngine.cs`）：Standardize(1) > ControlCheck(2) > TypeStandardize(3) > **HeightMeasure(4)** > Production(5) > **Grading(6，判级)** > Archive(7)，同档 FIFO + 手动置顶（MoveToTop）；同时仅一个任务 Running，失败不自动重试。
- **判级任务**（生产样专用，独立可调度）：生产样分析归档后，纯铝样（`CompositionStandards.IsRawAluminumAlloy`：裸 `"纯铝"` 或 `"纯铝-*"`）且元素浓度就绪时自动入队 Grading 任务（浓度随任务上下文 `SctTask.ElementConcentrations` 内存传递）；编排器 `RunGradingAsync` 调 Correction 判定模块按 GB/T 1196-2023 自动定级：**定级成功（如 `Al99.70`）经 `ProductionSampleRepository.UpdateLatestResultGrading(sampleId, true, "纯铝-Al99.70")` 单事务同表回写 `Analysis_Result.IsPass/GradedAlloy` 与 `Production_Sample.AlloyType`**（`Analysis_Result.GradedAlloy` 列由 `DbInitializer` 对存量库幂等加列迁移）；**全不达标**回写 `IsPass=false` 并保留裸 `"纯铝"`，超标明细按最宽松档 `Al99.00`（`CompositionStandards.GetWidestRawAluminumGrade()`，修复原实现误取列表末位 E 系牌号的问题）核查展示。铸造铝合金（GB/T 1173 表3/表4）：AlloyType 约定"铸造铝-牌号"（如"铸造铝-ZL101-S"，支持 ZL101A 别名），主元素按区间判定，ZL101/ZL104 拆分 -S（砂型）/-J（金属型）档别后缀、按所选档别单档 Fe 上限判定，旧无后缀牌号不再识别（判级跳过）；其他类别（变形铝/未知）判级跳过并记日志。
- **测高闭环（注册不入队）**：SCT 样注册不向任务队列提交任何任务（含未填厚度的测高任务），原「注册测高合格后按样品类型补入注册分析任务」闭环（`ReasonRegistrationMeasure` 常量与编排器对应分支）已于 2026-12-22 移除；注册未填厚度的 NeedMeasure 样由上述内联前置测高兜底闭环，或经 SCT 管理页「测高」/人工测高登记恢复。

## 六、状态枚举

| 类别 | 枚举值 | 位置 |
|---|---|---|
| 样品状态 | `Normal / NeedMeasure / Warning / Disabled` | `Data/Models/SctSample.cs:4-10` |
| 任务状态 | `Queued / Running / Completed / Failed / Cancelled` | `SctStrategy/SctTask.cs:32-48` |
| 任务类型 | `Standardize / ControlCheck / TypeStandardize / HeightMeasure / Production / Archive` | `SctStrategy/SctTask.cs:4-29` |
| SCT 子状态 | `Selecting→Retrieving→MeasuringHeight→Milling→Analyzing→UpdatingCoeff→Returning` | `Workflow/WorkflowStates.cs:97-123` |

MeasuringHeight 仅测高链经过，UpdatingCoeff 仅标准化链；主任务状态机 `Idle→Registered→Preparing→Milling→Placing→Analyzing→Archiving→Completed/Failed` 硬编码转移表（WorkflowStates.cs:8-95）。

## 七、货架（`src/SpectroscopicAnalysis.Host/SampleManager/RackDirectory.cs`）

- **货架A（SCT 样品货架）：A01–A25**（5×5，行优先连续编号，行以数字 1–5 表示）；
- **货架B：B01–B32**（8×4，行优先连续编号），与货架A 分卡展示、互不占用；SCT 样可注册到货架B，主控台两张卡片均按 SCT 样 RackPosition 分流渲染（ConsoleViewModel.RefreshRack）；
- 注册查重：生产样架位占用同时查 SCT 表与生产样表做防御，SCT 样仅查 SCT 表。
- **库位腾空的两个出口**：样品档案页手动删除（`SamplesViewModel.DeleteAsync`），以及机器人把该库位的样品放入归档位 / 废料位后的自动处置（第十节）；两者共用 `DeletePairWithChildren` 级联语义，货架示意图与三维货架经 `SampleDataChanged` 同步刷新。

## 八、测试覆盖（`tests/SpectroscopicAnalysis.Tests/`）

- `SctStrategyEngineTests.cs`：NeedMeasure 兜底选样、阈值联动入队、首测回填初始厚度、恢复 Normal、过薄 Disabled、孪生联动。
- `WorkflowOrchestratorTests.cs`：测高回填、前置测高合格继续、不合格换样、无替代样失败。
- `SampleRegistrationServiceTests.cs`：SCT 样注册不入队（已填厚度 Normal 可用 / 未填厚度 NeedMeasure，均不 SubmitTask）、生产样注册自动入队、孪生档案、检查样/控样认证标准值校验写入与孪生共享。
- `SctCertifiedValueRepositoryTests.cs`：SQLite 集成测试（`ReplaceBySampleId` 事务覆盖、`GetBySampleIdOrPair` 孪生回退）、注册表单 VM 标准值校验与映射、样品档案详情孪生共享提示。
- `SctSampleArchiveServiceTests.cs`：归档处置服务（Fake 仓储：级联删除本体与孪生、历史日志保留、归档留痕、队列任务移除、变更通知、空位/进料位不处置、删除失败走 5005；真实 SQLite 集成：档案/标准值/控制限删除、操作日志保留、系数来源置空）；`RobotArchivePlannerTests` / `RobotWastePlannerTests` 另含三维端到端用例（货架A 样→归档盒、货架B 样→废料滑槽：停留末位松开、夹爪为空、档案删除、三维库位腾空）。
- 另有 `SctManualTriggerTests`、`SctPageTests`、`SctSampleRepositoryTests` 等。

## 九、SCT 策略配置项说明（`SctStrategy/SctPolicyOptions.cs`）

策略配置持久化于 `config/sct_policy.json`（`JsonSctPolicyStore`；损坏时回退默认值），SCT 管理页"策略配置"面板编辑，保存时逐项比对生成审计变更记录（如"多块轮换 开→关"）。

### 标准样（标准化）选择规则 `SettingSampleSelectionMode`

| 取值 | 含义 | 适用场景 |
|---|---|---|
| `LeastUsed`（默认） | 多块标准样可用时选**使用次数最少**的 | 磨损按次数均匀分摊 |
| `RoundRobin` | **轮询**：上次使用时间最早的优先（没用过的优先） | 严格轮流使用，均摊时间维度磨损 |

候选池：`SettingUp` 类型 + Normal/IsActive（NeedMeasure 样兜底，执行前强制先测高）。

### 检查样插入与牌号匹配（`SelectControlSample`，`SctStrategyEngine.cs:843-873`）

| 配置项 | 说明 | 用法 |
|---|---|---|
| `ControlInsertMode` = `ByCount` / `ByTime` | 插入时机二选一 | 生产过程中周期性插入检查样验证漂移 |
| `ControlInsertCount`（默认 15） | 按数量：每 N 个生产样插入一次 | 与产线节奏匹配 |
| `ControlInsertMinutes`（默认 60） | 按时间：每 N 分钟插入一次 | 与时间间隔匹配 |
| `ControlRotationEnabled`（默认开） | **多块轮换**：同牌号多块检查样按"上次使用时间最早优先"轮流上岗 | 磨损均匀分摊、延长整体寿命；关闭则固定用一块直到不可用才换下一块 |

- **按牌号匹配**：`CompositionStandards.IsAlloyScheduleMatch`（`Correction/CompositionStandards.cs`）统一匹配规则——**纯铝按大类匹配**（未知牌号 `"纯铝"` 与任意具体纯铝牌号 `"纯铝-Al99.xx"` 互通，支撑原铝未知牌号生产的 SCT 标样调度），铸造铝/变形铝严格按精确字符串相等匹配。`SelectControlSample` 仅选取匹配的检查样（混用时同步筛选匹配 `TypeStd`）；无匹配检查样时仅上报告警 `5101`（`SctStrategyEngine.EnqueueWithSelection`，不再向 `SCT_OperationLog` 写入无样品 ID/无牌号的空失败行，避免污染生产日志与 SCT 执行记录）；牌号未知（首个生产任务尚未确定）时兜底全局轮换。前置测高不合格换样（`SelectSampleForTask`）亦透传牌号，确保同类替换。
- **号牌切换联动控制检查**（`WorkflowOrchestrator.cs`：`CheckAlloySwitchBeforeDequeue` + `ExecuteTaskAsync` + `EnqueuePostTypeStdControlCheck`）：生产样切换牌号（纯铝按大类比较，连续多块原铝不重复切换；铸造铝/变形铝按精确牌号）时，编排器先入队匹配的前置类型标准化（P3）并置位 `_pendingPreControlAlloy`；待该前置类型标准化完成后（`IsAlloyScheduleMatch(stdAlloy, _pendingPreControlAlloy)` 判同类），紧跟入队匹配的控制检查（P2 优先于 P5 生产），从而保证执行顺序严格为 **类型标准化 → 控制检查 → 生产样分析**（无匹配检查样时仅报 `5101`、不写空日志行并继续生产）。若类型标准化是因**期限届满**或手动触发（未置位 `_pendingPreControlAlloy`），且下一待分析生产样同大类（纯铝）或同牌号、控制检查亦未到期，则执行完类型标准化后**不追加控制检查**，直接进入生产样分析。

### 检查样超差判定与闭环

| 配置项 | 说明 | 用法 |
|---|---|---|
| `LimitType` = `Absolute` / `Percent` / `Sigma`（默认 `Sigma`） | 判定限类型：绝对值 / 百分比 / σ 倍数 | 与控图口径一致 |
| `LimitValue`（默认 2） | 判定限值（σ 倍数 2/3，或百分比 5 表示 ±5%） | 越限即判超差 |
| `AutoStandardizeOnControlFail`（默认开） | 检查样超差后**自动触发标准样标准化**（闭环第一步） | 标准化后重测同一检查样验证 |
| `ControlRecheckMaxCount`（默认 1） | 标准化后验证重测次数上限 | 重测耗尽仍失败 → 报警 5102 并暂停自动模式 |

### 标准化触发项

| 配置项 | 说明 | 用法 |
|---|---|---|
| `StandardizeOnAutoMode`（默认开） | 切换到自动模式时执行标准化 | 班次开始/手动转自动后先校准 |
| `PeriodicStandardizeEnabled`（默认关） | 启用定时标准化 | 长生产批次防漂移 |
| `PeriodicStandardizeHours`（默认 8） | 定时间隔（小时） | 按班次时长设置 |

UI 入口：顶栏模式按钮（`MainViewModel.SetModeCommand`，启动默认手动模式）切入自动模式时经 `ISctStrategyEngine.NotifyModeChanged(true)` 通知引擎（切出通知 false），引擎按上表 `StandardizeOnAutoMode` 配置决定是否入队标准化；系统模式枚举 `Workflow.SystemMode`（Manual/Auto/Maintenance/Emergency）与任务清单第 7 节一致。

### 类型标准化触发项

| 配置项 | 说明 | 用法 |
|---|---|---|
| `TypeStandardizeOnAlloySwitch`（默认开） | **合金类型切换时**触发类型标准化 | 换合金生产前先建立该合金的系数基准 |
| `TypeStandardizePeriodEnabled`（默认关） | 类型标准化**期限届满**触发开关 | 周期性重建各合金基准；当前合金未知（首个生产任务尚未经 `UpdateCurrentAlloy` 确定牌号）时**顺延不触发**——不选样不入队、不写失败留痕、不发 5103，待牌号确定后的下一节拍再执行 |
| `TypeStandardizePeriodDays`（默认 7） | 期限天数 | 期限计算以各合金上次类型标准化时间为准 |

### 检查样与控样混用 `ControlTypeStdMixed`（默认关）

- **关闭（默认）**：两类样品类型互斥——`ControlCheck` 只选同牌号 `Control` 样、`TypeStandardize` 只选同牌号 `TypeStd` 样；跨类型手动/自动下发被拒（错误码 5105）；未混用时 `TypeStd` 选择排除控制样孪生（`-T` 孪生档案按检查样对待）。
- **勾选后**：两类样品在**同牌号候选池**内可互相承担对方任务（`SelectControlSample` `:843-873`、`SelectTypeStdSample` `:879-893` 与编排器 `CheckAlloySwitchBeforeDequeue` `:502-589` 均按牌号精确过滤）——自动选样在"使用次数最少"的同牌号候选池中选取，次数并列时优先本类型；任务完成计时按任务用途归属（控制检查刷检查计时、类型标准化刷类型标准化期限），不随样品档案类型漂移。
- 典型用法：某牌号检查样或控样存量少、且另一类同牌号标样可兼顾职能时开启，减少"无可用样品"报警（5101/5103）。

## 十、归档 / 废料放置后的档案处置（2026-12-22）

机器人执行归档指令（主控台三维监控「归档放置」/「废料放置」）把样品放入**归档位**（六个归档盒之一）或**废料位**（废料滑槽），放置完成后**不再抓取**；夹持的是货架A / 货架B 上的 SCT 样时，其档案随之级联删除。

- **放置动作**（`RobotMonitor/RobotArchivePlanner.cs` `Plan` :86 / `Build` :122；`RobotWastePlanner.cs` `Plan` :49 / `Build` :85）：持样到待命位 → 悬停点 → 竖直下放（末位即点位）→ 停留（`ArchiveDwellSeconds` / `WasteDwellSeconds`，全部为零行程、时长精确；归档 / 废料信号暂未接入的固定等待）→ **停留末位松开夹爪**（`SampleAction.Release`，`RobotGraspPlanner.cs` :17）→ 空夹竖直提升退离 → 回待命位。回待命位按空夹爪寻路（`carrying: false`）。
- **松开时的三维状态处置**（`ViewModels/RobotAnimationViewModel.cs` `ApplySampleAction` :545 → `ReleaseCarriedSample` :578）：货架A/B 库位**先**从 `SlotStates` 移除**再**清除携带状态——视口在携带状态清除时按占用表重新挂回库位样品，顺序颠倒会让已放入归档位的样品在原库位闪现；随后后台调用归档处置服务。手动进料位 M01 / 进料带位 CA、CB 的生产样不绑定档案：只清除携带状态，占用由 PLC 进料有料标志实时驱动（有料原位重新显示，无料/未知隐藏，2026-12-25 起）。
- **归档处置服务**（`SampleManager/SctSampleArchiveService.cs` `ArchivePlacedAsync` :39 → `DisposeCore` :72，DI 单例 `App.xaml.cs` :162）：按库位号查到 SCT 样 → `ISctSampleRepository.DeletePairWithChildren` 单事务级联删除本体、兼任孪生及双方标准值 / 控制限（`SCT_OperationLog` 故意无外键，历史日志保留；`CorrectionCoefficient.SourceSampleID` 由数据库 `ON DELETE SET NULL` 置空、系数版本保留）→ 移除本体与孪生排队中的任务（`RemoveQueuedTasksBySample`）→ 补一条归档留痕（`OperationType=Archive`，触发原因写明放置位、样品类型、孪生与处置结果；生产监控 / 样品档案的操作日志表显示为「归档」）→ `NotifySampleDataChanged()`。库位无 SCT 样（空位 / 进料位）时不做任何处置、不发通知；删除失败走错误链 5005（提示到样品档案页手动删除）并写 `Fail` 留痕，仍发通知让各台账按档案现状重载。
- **界面刷新**：`SampleDataChanged` → 主控台货架示意图 `ConsoleViewModel.RefreshRack`（对应库位变空位、占用数减一）与三维货架 `RobotAnimationViewModel.RefreshSlotStates`（`Robot3DViewport.ApplySlotStates` 摘除该库位分件），样品档案 / SCT 管理页同时重载。
- **与编排器 Archive 任务的关系**：任务队列的 `SctTaskType.Archive`（优先级 7）仍为空壳，当前归档指令由三维监控按钮触发、不经任务队列。

## 十一、主控台分析流程设置与按流程编排（2026-12-23）

完整分析流程为 **测高 → 铣削 → 视觉选点 → 激发 → 打标 → 归档**；六步均由主控台勾选（**视觉选点与激发默认勾选、可取消**），任务开始分析前读取当时的勾选，保存后对下一个任务生效。

- **设置入口与持久化**：主控台机器人监控卡工具栏（`Views/ConsolePage.xaml`）——生产样 / SCT 样两组各六个复选框（按流程顺序排列）+ 合格料归档盒、生产废料、SCT 废料三个下拉 + 「保存流程」按钮；状态与保存在 `ViewModels/ConsoleViewModel.cs`（勾选改动提示「有未保存的修改」，保存写全流程日志留痕；新开启 SCT 归档 / 更换废料归档盒二次确认）。持久化 `config/flow_settings.json`（`Workflow/FlowSettings.cs` `JsonFlowSettingsStore`，独立于 sct_policy.json 防 SCT 页保存覆盖）；损坏回默认值，`Normalize` 收敛越界序号并保证**合格料盒、生产废料盒、SCT 废料盒三者互不相同**（选废料位不占盒）。**版本迁移**：`Version<1` 的旧文件加载时自动把两组步骤补上视觉/激发勾选（旧行为不变），旧单一废料去向字段废弃（两去向重置为废料位）。
- **三盒互斥联动**：任一去向下拉变化后重建全部三组选项（各自排除另两个去向占用的盒）；被排除的当前选中自动归位（合格料盒调到首个可选盒 / 废料去向调回废料位）并提示；保存时同盒兜底拦截。
- **快照语义**：`Workflow/WorkflowOrchestrator.cs` `ExecuteTaskAsync` 任务开始时 `IFlowSettingsStore.Load()` 取快照（生产任务读 `ProductionSteps`，SCT 任务读 `SctSteps`），执行期间不受中途修改影响；「任务开始」系统日志附流程摘要（`Workflow/SampleFlow.cs` `Describe`，全不勾选省略；队列「流程」列显示「—」）。
- **测高（SCT 任务）**：与第二节强制前置测高并存——`ExecuteTaskAsync` 前置测高循环触发条件由「`NeedMeasure`」扩为「`NeedMeasure` 或 SCT 组勾选测高」，任务内已测样品去重（同一任务只测一次，`measuredInTask`）；勾选触发的留痕文案为「执行前测高（流程勾选）」。生产样勾选测高在 `RunProductionAsync` Preparing 阶段执行（`MeasureHeightCoreAsync`），厚度并入完成日志行。
- **铣削 / 视觉 / 打标**：铣削经 `DeviceInterface/IMillingMachine.cs`（`StubMillingMachine` 未接入返回跳过，不失败；真实铣床接入后仅换 DI 注册）；视觉选点 `RunVisionSelectionAsync`（`IVisionService`，未检测到样品报 1002 走默认位继续，异常 4020 / 超时 4021 任务失败；未勾选则不调用）；打标经 `Vision/ILaserMarkingService.cs` `PrintAsync`（打印指令未接入前占位留痕跳过）。超时上限取 `WorkflowOptions.StepTimeoutMs`。
- **激发取消**：生产样未勾选激发 → 不激发、不写结果、不判级、不打标不归档（同激发失败路径），状态回待分析并记原因「流程未勾选激发，跳过分析」，跨过 Analyzing 状态与时长补足；SCT 任务未勾选激发 → 跳过 Analyzing 子状态、激发、次数/结果归档/系数更新与全部 `Notify*` 引擎回喂（无物理激发，不污染计时/阈值/闭环），控制检查不回喂判定（完成行 IsPass 为空）。
- **激发在线守卫（2026-12-24，GNR 心跳联动）**：`WorkflowOrchestrator` 激发前经 `DeviceInterface/Gnr/IGnrSpectrometerStatus`（由 `GnrHeartbeatService` 100 命令心跳维护）判定在线——离线时在获取激发台锁前暂停等待（`WaitSpectrometerOnlineAsync`，按 `WorkflowOptions.PollIntervalMs` 轮询，急停/停止经取消令牌打断）；锁内 `SparkWithOnlineGuardAsync` 对「激发失败且此刻离线」等待恢复后重新激发（成功或与离线无关的失败保持原路径，不自动重试）。生产、SCT 分析、控制检查三处激发统一走此守卫；光谱仪离线不干预激发以外的步骤。状态源未注入（如单测）时守卫退化为原行为。
- **归档去向（生产样）**：`RunProductionAsync` 激发成功且勾选归档时按最新 `Analysis_Result.IsPass` 分流——合格 → `FlowSettings.QualifiedTarget`（合格料归档盒），不合格 → `ProductionWasteTarget`（生产废料去向：废料位或废料归档盒）；判级数据未接入（浓度 null）按合格处理。勾选归档且判级就绪时在放置前就地判级（`TryRunGrading`，不再另入 Grading 任务）；放置后 `IProductionSampleRepository.UpdateLatestResultArchivePosition` 回写去向。
- **过薄不合格 SCT 样废弃**：`RunHeightMeasureAsync` 回喂引擎（置 Disabled + 5104 报警）之后、Returning 之前，若厚度低于最小厚度且 SCT 组勾选归档 → `DisposeThinSampleAsync` 按 `SctWasteTarget`（SCT 废料去向）废弃（占位放置 + `ISctSampleArchiveService.ArchivePlacedAsync` 级联删除档案，同第十节语义）；未勾选归档保持原行为（禁用+报警+任务内换样）。回喂先于删除——引擎厚度流转依赖档案存在。
- **状态机**：`Workflow/WorkflowStates.cs` 转移表新增 `Preparing→Placing`（跳铣削）、`Placing→Completed`（跳激发）、`Analyzing→Completed`（跳打标/归档），抓取/放置对应状态不可跨越；`WorkflowStatesTests` 同步。
- **任务队列展示**：生产监控页任务队列新增「流程」列（`ViewModels/ProductionMonitorViewModel.cs` `QueueTaskItem.FlowText`：生产任务读生产组、SCT 任务读 SCT 组、测高任务固定「测高」、判级/归档任务「—」、全不勾选「—」）。
- **测试**：`SampleFlowTests` / `FlowSettingsTests` / `SampleFlowOrchestrationTests`（快照、跨状态、双废料去向、过薄废弃、取消激发/视觉、视觉失败分支），`WorkflowStatesTests` / `ConsoleViewModelTests` / `ProductionMonitorViewModelTests` / `ProductionSampleRepositoryIntegrationTests` 同步更新。

## 总结

SCT 机制已完整落地：0 哨兵 + NeedMeasure 注册链路（注册只入库不入队）、阈值/孪生联动自动入队测高、内联前置测高 + 任务内换样兜底、首测回填初始厚度、过薄禁用状态机、归档 / 废料放置后的档案级联处置、主控台流程设置驱动的按任务编排（第十一节）均有实现与单测覆盖，与任务清单 §三、§四描述一致。
