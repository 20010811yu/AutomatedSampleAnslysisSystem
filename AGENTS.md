# AGENTS.md — SpectroscopicAnalysis 上位机编码规则（强制）

本文件是 AI 编码助手在本仓库工作的**硬性规则**。详细依据见：
- 需求：[docs/上位机任务清单.md](docs/上位机任务清单.md)
- 规范：[docs/开发规范.md](docs/开发规范.md)
- 错误库：[docs/错误收集与避免.md](docs/错误收集与避免.md)（历史踩坑记录，编码前必须通读，同类错误不得再犯；修复新错误后按分类追加条目）

编码前必须先读上述文档；本文与其冲突时以 `docs/开发规范.md` 为准。

**最高优先级流程规则：每次任务完成后必须自动提交并推送到本地 git 和远程 GitHub（`git add` + `git commit` + `git push github <分支>`），无需用户确认，严格执行，详见硬性规则 9。**

## 项目一句话

铝锭样品自动化光谱分析系统上位机：样品档案 + SCT 策略引擎 + 流程编排 + 校正计算 + 数据管理，通过 **Modbus TCP**（当前）驱动汇川 PLC，TCP 协议对接 GNR 光谱仪。

## 技术栈（不得擅自变更或新增依赖）

.NET 10 (LTS) · WPF+MVVM（严格分层，见硬性规则 1）· CommunityToolkit.Mvvm（MVVM 基础设施，已登记）· HandyControl（UI 组件库，已登记）· LiveCharts2（图表库，已登记）· NModbus（Modbus TCP）· SQLite+Repository 抽象 · xUnit · Serilog · Generic Host DI。新依赖须先在开发规范第 1 节登记；UI 美化类插件（图表/图标/动画等）登记后可直接引入。

## 目录约定

- 业务代码放 `src/SpectroscopicAnalysis.Host/<模块>/`，模块：SampleManager / SctStrategy / Workflow / Correction / DeviceInterface / Vision / LoggingAlarm。
- 测试放 `tests/SpectroscopicAnalysis.Tests/`。
- 配置（寄存器映射表等）放 `config/`，与代码分离。

## 硬性规则

1. **架构**：依赖方向 UI → Workflow → 引擎/管理器 → DeviceInterface/数据层，禁止反向与跨层直调；模块间经接口通信。**MVVM 严格分层（强制）**：View 与 ViewModel 职责互斥、严禁越职——code-behind 仅限 InitializeComponent 与纯视觉行为，**禁止**业务逻辑/直接调用任何模块/事件承载业务（用户操作一律 `ICommand`）；ViewModel **禁止**引用 WPF 类型（Brush/Color/Window/Control/VisualTreeHelper 等）、禁止持有控件引用与操作视觉树（跨线程经注入的 `IUiDispatcher`），**禁止**在 VM 内实现持久化或通信。细则见开发规范 3.3。
2. **DeviceInterface 必须抽象**：Modbus TCP 为当前实现，接口设计须保证后续可替换为 OPC UA（不要把 Modbus 细节泄漏到接口之外）。
3. **数据**：原始数据与校正后数据必须双存；系数版本化；写库用事务；审计日志完整（前后值/时间/原因/来源样品；不含操作者——身份内容已移除）。
4. **状态机枚举命名**必须与任务清单第 7 节一致（系统模式/任务状态/SCT 子状态/样品状态），不得自创状态名。
5. **错误处理**：
   - 禁止空 catch / 吞异常；异常必须走统一错误链（LoggingAlarm），携带错误码 + TaskID/SampleID/步骤上下文。
   - 错误码必须引用统一错误码表常量（开发规范 11.1），禁止写数字 magic number；新错误码先登记再使用。
   - 所有设备通信调用必须带超时与重试上限（值取集中配置）。
   - 任务下发 PLC 前必须预检 SafetyOK / RobotReady / SparkStandReady。
6. **编码**：可空引用启用；中文注释与日志；async I/O 禁止 `.Result/.Wait()`；file-scoped namespace。
7. **UI**：必须遵循 [docs/界面设计规范.md](docs/界面设计规范.md)——颜色/字号/样式一律引用 `Themes/` 资源字典（`Brush.*`/`Color.*` 键），禁止硬编码颜色与内联样式；ViewModel 禁止返回 Brush/Color；状态色语义固定不得挪用。**弹性布局强制**：容器 Grid+Star 比例，禁止对内容容器写固定宽高（图标白名单除外，见规范第 5 节）；字号一律引用 Typography 资源（禁止直接写 FontSize 数值），窗口支持 100/125/150% 缩放档位（根容器 LayoutTransform）。**原型已冻结**：`docs/prototypes/` 仅作初始设计参照，页面修改不同步原型文件，以程序界面为准。
8. **安全**：密钥/连接串不入库；样品位置与软件记录不一致时不得切入自动模式。
9. **Git**：conventional commits 中文描述；提交前 `dotnet build` 必须通过。**任务完成后自动提交并推送（强制，无需用户确认或再次询问）**：每次修改任务完成并验证通过后，AI 必须立即 `git add` + `git commit`（按功能拆分提交，message 用 conventional commits 中文描述；临时文件不得入库），commit 成功后必须**在同一任务内立即** `git push` 到远端对应分支——本仓库远端名为 `github`（无 `origin`），命令为 `git push github <分支>`；推送结果必须确认（成功输出或失败原因），失败须向用户报告原因。工作区若遗留其他未提交改动，一并提交推送，不得以"仅推送本次改动"为由跳过。
10. **范围**：仅修改与当前任务相关的代码；不重构无关代码；不删除现有规则文档中的约束。
11. **禁止身份内容**：程序不得包含用户账号、角色权限、操作员/登录展示、操作者字段等任何身份相关操作与内容（开发规范第 5 节决策），新增功能亦不得引入。
12. **SCT 机制文档同步（强制）**：凡修改 SCT 机制相关代码（注册/测高触发/编排兜底/任务队列/状态机/货架划分，模块 SctStrategy、Workflow 编排、SampleManager 注册），完成并验证后必须同步更新 [docs/SCT任务机制总结.md](docs/SCT任务机制总结.md)（含其中的代码位置锚点），随本次修改一并提交。
13. **3D 场景资产对照（主控台机器人监控卡，资产在 `src/SpectroscopicAnalysis.Host/Assets/Robot/`，清单 `rig.json`）**：分件文件名与 CAD 对象的对应关系、作用与颜色如下，**用户已指定，不得擅自改名、合并或改色**；新增/拆分分件后必须同步更新本表、`rig.json` 分件注释与 `Robot3DViewport.MaterialBrushFor` 映射。

| 分件文件 | CAD 对象（1218.FCStd） | 作用 | 颜色（主题键） |
|---|---|---|---|
| `scene/dabiao.stl` | `550-立柱+内罩(1)`（打标头融合体 + scanner+lens） | **激光打标设备**。**激光打标点位** = scanner+lens（容器 `scanner_lens`，JG+SL+1064 激光器 + HousingSAPZ11A 转接座 + 10mm 光束扩束镜片；包围盒 X854.8~957.6 / Y-386.2~-267.8 / Z990.1~1121.5，中心约 (906.2, -327.0)）：打标装置固定不动，机器人夹样到其**正下方**，被打标面距打标头底面 164mm（对焦焦距，用户给定）；点位按钮「激光打标」，打标信号暂未设置（`RobotMarkPlanner`）。碰撞模型中该分件按**悬空设备**处理（文件名含 `dabiao`：不记实心柱，逐格记底面高度，部件顶部高于底面才判碰撞），其正下方允许通过 | #1E90FF（`Brush.Robot.Marker`） |
| `scene/camera.stl` | `视场镜件`（FV60 支架 + MV-CS050-10GMGC 相机 + MVL-MF1228M-8MP 镜头） | **视觉结构 / 三维监控的相机结构**。**视觉点位** = FV60 相机支架(新)002 顶板上的方孔（X916~974 / Y239.5~297.5，58×58，顶板 Z841.6~847.6，中心约 (945.0, 268.5)），镜头轴线（最低点 Z852.4）竖直穿过其中心向下俯视，透过方孔可见的区域即矩形框；机器人夹样到方孔**中心正下方、支架之下**（支架底面 Z779.1，其下为滑道面约 Z520），样品中心水平对准方孔（落在矩形框内），拍照停留后沿工具轴退离；触发信号暂未设置（`RobotVisionPlanner`，按钮「视觉拍照」，拍照时样品上表面距支架底面 80mm、距镜头约 153mm）。进场须经支架外侧同高度的引入点水平进入，不能从方孔正上方竖直下降。碰撞模型中该分件按**悬空设备**处理（文件名含 `camera`：不记实心柱，逐格记底面高度，部件顶部高于底面才判碰撞） | #202020（`Brush.Robot.Camera`，深灰黑） |
| `scene/conveyor_a.stl` | `_CC01AC-W40-L1.715(5050)002`（传送带总成下） | **传送带A：放置进料的生产样** | #32CD32（`Brush.Robot.Conveyor`） |
| `scene/conveyor_b.stl` | `Symmetry of EMB03-W40-L1.572`（传送带总成下，A 的镜像） | **传送带B：放置进料的生产样** | #32CD32（`Brush.Robot.Conveyor`） |
| `scene/conveyor_frame.stl` | `fenxishebei-04-00` 去掉两条传送带后的其余结构（2026-12-24 删除进料口另一端两个悬空铰链板件，`remove_components_from_scene.py`，2 块 2776 面，ZMax 613.0→527.0） | **传送带整体结构**的机架/横梁/滚筒/电机/传感器等 | 浅灰 #D1D5DB（`Brush.Robot.LightGray`） |
| `scene/zujian.stl` | `zujian`（`fenxishebei-03-00` 下容器，4 实体） | **光谱仪内放置清理激发态的结构装置** | #F5F5DC（`Brush.Robot.Zujian`） |
| `scene/spectrometer_frame.stl` | `fenxishebei-03-00`（去掉 zujian、激发台压紧夹具与电极头组件）+ `jifashenbei-00` + `jifashenbei-001`，三者合为一个整体（2026-12-22 拆出 `spark_stand` / `spark_head` 后 60389 面，其余几何逐字节保留） | **光谱仪结构**（SIRIUS500 本体、激发设备主体与顶板等；含激发台台面及其激发口 X780~860 / Y-500~-447） | 浅灰 #D1D5DB（`Brush.Robot.LightGray`） |
| `scene/spark_stand.stl` | `TCL16x75S(0,DMSG-1)_AllCATPart003`（1218.FCStd 容器，`fenxishebei-03-00` 下，2 实体；X775.4~841.5 / Y-492.2~-462.2 / Z648.0~788.0，轴线 X809.5 / Y-477.2；`tools/robot-assets/export_spectrometer.py` 按 0.5mm/0.35° 导出，14926 面） | **样品的激发台**（用户指定）：竖直装在激发台台面（Z532.8）正上方，样品盖在夹具正下方的激发口上、由夹具压紧后激发分析；电极件 `SOLID009` 在开口前缘 (809.5, -442.2)。**激发点位** = 电极轴线与夹具轴线的中点 (809.5, -459.7, 532.8) mm，点位按钮「激发」，激发信号暂未设置（`RobotSparkPlanner`）。碰撞模型中按**悬空设备**处理（文件名含 `spark_stand`：不记实心柱，逐格记底面高度 648）。2026-12-22 从 `spectrometer_frame.stl` 按包围盒拆出（`remove_spark_stand_from_frame.py`，剔除 5264 面） | #FF8C00（`Brush.Robot.SparkStand`，深橙） |
| `scene/spark_head.stl` | 激发台电极头组件：`35HSH6403-L1\级` 同步电机组件（35HS 电机 / CQ0020 / RF0026 / RZ0027 / LM312 / 61901ZZ 轴承 / 6199RS 同步带轮）+ `YUF-D13-L35` 下 `SOLID009`（X754.2~821.4 / Y-459.9~-408.5 / Z563.9~736.1） | **激发台电极头**：悬在台面上方、夹具前方，电极在开口前缘。碰撞模型中按**悬空设备**处理（文件名含 `spark_head`：逐格记底面高度）——否则其下方 Z533~647 的台面通道被整格记成实心柱，机器人持样到不了激发点位。2026-12-22 从 `spectrometer_frame.stl` 按包围盒拆出（`remove_spark_head_from_frame.py`，剔除 14192 面；其下的支架 `Symmetry of fenxishebei-03-06` 仍在 `spectrometer_frame.stl` 内） | 浅灰 #D1D5DB（`Brush.Robot.LightGray`，不变色） |
| `scene/fenxi02.stl` | `fenxishebei-02-00` 聚合分件，**不含**其中的 D55X8-025/057 库位子结构（2026-12-21 按各库位包围盒删除 57 个副本共 7980 面；放置架夹具保留） | 分析工位（含两个货架的放置架）。样品只由 `scene/slots/*.stl` 按样品档案的库位占用显示：空位不显示样品，被夹爪取走后原位为空 | 浅灰 #D1D5DB（`Brush.Robot.LightGray`） |
| （无独立分件，在 `fenxi02.stl` 内） | `fenxishebei-02-02`（单实体 `SOLID007`，80×80×20 平板，X305~385 / Y-255~-175 / Z200~220，上表面中心约 (345, -215, 220) mm） | **测样品厚度的装置**。结构中心约 (345, -215, 210) mm。动作：机器人**水平夹持**样品运动到测厚结构正上方、样品中心对准结构中心 → J6 带动夹爪整体结构与样品**翻转 180°**（J6 轴水平，原夹取面转到下面）→ 测量结束后回转原来状态。已实现：主控台「测厚」按钮 → `RobotAnimationViewModel.MeasureThicknessCommand`，规划在 `RobotThicknessPlanner`（只用水平夹持姿态，悬停高度 100/150/200/300mm 依次尝试，取可达且无碰撞的最小值）；测厚信号待定，测量等待为 2 秒固定停留 | 随 `fenxi02` 浅灰 |
| `scene/scene_static.stl` | 场景其余静态件（含传送带下方支撑腿、光谱仪范围内的台架横梁等） | CAD 场景静态件 | 场景灰 #6B7280（`Brush.Robot.Scene`） |
| `scene/slots/*.stl` | D55X8 货架子结构（`slots.json` 映射库位号） | 货架库位，可见性/材质按样品状态切换 | 按库位状态（`Brush.RackSlot.*`） |
| `scene/slots/m01.stl`（库位号 `M01`） | `SOLID`（1218.FCStd 容器 `D55X8` 下，30×30×8，中心 (968.5, -208.0, 458.5) mm） | **手动进料位的生产样**，放在 `fenxishebei-BASE-04-1` 平板（X922~1047 / Y-248~-168 / 台面 Z460.5，平板本体在 `scene_static.stl` 内，场景灰）上；有料时显示（PLC 进料有料标志 MB3016 实时轮询驱动，`plc-addresses.json` 的 `FeedMaterialManual`；无料/未知不显示，不绑定样品档案），点位按钮「手动进料」取出/放回，进给方向同货架A（+X）。`tools/robot-assets/export_manual_feed.py` 导出；同日按其包围盒从 `scene_static.stl` 删除重复的灰色副本（1 块 72 面） | #B0C4DE（`Brush.Robot.ProductionSample`，用户指定固定色） |
| `scene/slots/ca.stl` / `scene/slots/cb.stl`（库位号 `CA` / `CB`） | `\X2\4EA754C1\X0\` / `Symmetry of \X2\4EA754C1\X0\`（1218.FCStd 容器 `fenxishebei-04-00` 下，各 2 实体约 73.5×65×8，中心 (872.8, 119.0, 518.3) / (872.8, -41.0, 518.3) mm，B 为 A 的镜像） | **进料带A / 进料带B 的生产样待夹取位置**，平放在 `conveyor_a` / `conveyor_b` 带面（带面顶 Z514.3）上；有料时显示（PLC 进料有料标志 MB3018/MB3020 实时轮询驱动，`plc-addresses.json` 的 `FeedMaterialBeltB` / `FeedMaterialBeltA`；无料/未知不显示，不绑定样品档案），点位按钮「进料带A夹取」/「进料带B夹取」取出/放回，进给方向同货架A（+X）；**夹取信号暂未设置，仅按钮触发**。`tools/robot-assets/export_conveyor_feed.py` 导出；2026-12-21 按其包围盒从 `conveyor_frame.stl` 删除重复的灰色副本（4 块 400 面） | #B0C4DE（`Brush.Robot.ProductionSample`） |
| （无独立分件，在 `scene_static.stl` 内） | `guidanghe` / `guidanghe001`~`005`（1218.FCStd 容器 `guidanghe006`（App::Part，`fenxishebei-BASE-00` 下）的 6 个实体，各 300×200×120 开口托盘、壁厚 3：内底面 Z−200、沿口 Z−83；自 −Y 向 +Y 三行，每行左 X395~695 / 右 X700~1000，中心 Y −260.8 / −52.8 / 155.2） | **归档盒**：样品完成全流程后的放置位置，埋在台面（板面 Z≈30）之下、盒口上方无盖板。**归档点位** = 盒口正上方悬停（工具点 Z80 = 台面 + 夹爪等效半径 45 + 5 余量；机器人基座面与台面同高，水平夹持的腕壳伸不进盒内）：归档盒1/3/5 取盒体中心 (545, Y)，归档盒2/4/6 的盒体 X≥800 上方是货架A 与传送带机架，取仅存的开阔带中心 (750, Y)。动作：悬停点 → 竖直下放 150 → 归档停留 2s → **松开夹爪（样品落入归档盒，此后不再抓取）** → 空夹竖直提升退离、回待命位（`RobotArchivePlanner`，下拉框选择 + 按钮「归档放置」，归档信号暂未设置、停留为固定等待）。放置的是货架A/B 的 SCT 样时经 `SctSampleArchiveService` 级联删除其档案（标准值/控制限同步删，操作日志保留），货架示意图与三维货架对应库位腾空；进料位生产样不绑定档案。碰撞模型不计 Z<20 几何，盒体不入障碍图 | 随 `scene_static` 场景灰 |
| （无独立分件，在 `scene_static.stl` 内） | `fenxishebei-BASE-03`（1218.FCStd 容器 `fenxishebei-BASE-00` 下；绕 Y 轴倾斜 25° 的开口 U 形钣金槽，内宽 Y212.5~296.5：底面自 −X 端 (878.3, 541.7) 沿 +X 下降到 (1191.0, 395.9)，两侧壁 Y209.5~212.5 / Y296.5~299.5、顶沿高出底面 52mm，顶部全程敞开）+ 接近传感器 `E2E_X3D1_M1G_002`（欧姆龙 E2E-X3D1-M1G，M18×48，同型 `_001` 在手动进料位 M01 下方、`_003` 在光谱仪内；自槽底下方装入，其下为支架 `fenxishebei-BASE-05`，感测面与槽底齐平 (901.43, 254.50, 531.38)，沿底面法向 (0.423, 0, 0.906) 朝上） | **废料滑槽**：放置不合格样品的位置，样品落在传感器正上方即被检测。**废料点位** = 传感器正上方悬停（工具点 Z = 槽底最高点 541.7 + 50，同归档/激发规则；实际 8mm 生产样底面与两侧壁顶沿 Z≈586 齐平，松开后落差约 45mm 落入槽内沿斜面下滑）。动作：悬停点 → 竖直下放 150 → 废料停留 2s → **松开夹爪（样品落入滑槽沿斜面下滑，此后不再抓取）** → 空夹竖直提升退离、回待命位（`RobotWastePlanner`，按钮「废料放置」，废料信号暂未设置、停留为固定等待）。放置的是货架A/B 的 SCT 样时经 `SctSampleArchiveService` 级联删除其档案（标准值/控制限同步删，操作日志保留），货架示意图与三维货架对应库位腾空；进料位生产样不绑定档案。碰撞模型按实心柱计入（该格柱高 541.7 即槽底），上方悬空底面为相机支架 779.1 | 随 `scene_static` 场景灰 |
| `gripper.stl` | `fenxishebei-01-00` 末端执行器（夹爪本体 + E-ELGPS40 电动夹爪 + 夹指）；**不含**电动夹爪容器内的 `COMPOUND408`、`COMPOUND409`（2026-12-21 用户要求删除，导出脚本 `EXCLUDED_OBJECTS` 排除） | 法兰夹爪，挂 J6 随腕部运动 | #374151（`Brush.Robot.Gripper`） |
| `wrist_tubular / wrist_tilt / wrist_disk.stl` | IRB1200 Link4–6 | 腕部（J4 / J5 / J6） | #2563EB（`Brush.Robot.Wrist`） |
| `base_column.stl` | IRB1200 底座 | 机器人基座 | #9CA3AF（`Brush.Robot.Base`） |
| `upper_arm / lower_arm / housing.stl` | IRB1200 Link1–3 | 机身（J1 / J2 / J3） | #D6D9DE（`Brush.Robot.Body`） |

资产工具在 `tools/robot-assets/`：独立分件由 `export_*.py` 从 `C:\Users\YK\Desktop\1218.FCStd` 导出（freecadcmd 运行，STL 即场景坐标）；从 `scene_static.stl` 拆出分件一律用 `remove_components_from_scene.py`（先 `dry` 核对、再 `apply`，并做区域外逐面比对）；范围大的总成（如光谱仪）的包围盒内常套着别的设备，**必须先跑 `verify_blocks_near.py` 做到参考网格的距离核对**，把远距块交给删除脚本强制保留——**禁止全量重跑 `import_1218_scene.py` 覆盖现用文件**：现用文件在导入后做过多次未落入脚本的手工清理，全量重导会把已清理的几何带回来。
