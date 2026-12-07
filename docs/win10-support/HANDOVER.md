# 交接文档（HANDOVER）

> 给"接手的人或下一个会话"看。设计理由见 [`gate-plan.md`](./gate-plan.md)，决策结论见 [`decisions.md`](./decisions.md)。
> 本文只回答三件事：**现在到哪、哪些已核实、下一步做什么。**

最后更新：2026-12-07

---

## 0. 30 秒摘要

Win10 支持已完成第 1–4 步与第 6 步的**静态部分**：地板锁、PE imports/delay-import 解析器、surface 收割脚本、构建闸门、平台边界 lint（基线冻结未收敛）、行为矩阵、空债务账本、纯函数 `PlatformDecision` 与矩阵生成测试。

**"开发机就是 Tier B"这条事实已纠正**：本机是 Windows 10 IoT Enterprise 21H2 / `19044.7846`，不再是"没有目标版本机器"。只读探针已产出真机快照 `capabilities.json`，三条 B 档能力获得 `sampled` 证据（DWM backdrop 被拒、深色标题栏用属性 20、WebView2 存在），并确认经典单层任务栏结构（1 根 / 24 句柄 / 深度 3）。

地板仍为 **17763** 且 `provisional`（无探针证据）。**下一步不是再写闸门，而是补行为证据**：hide/restore 与托盘采集这两条会改动用户桌面，必须显式确认后单机执行；17763 / 18363 的差异仍需要别的机器或 VM。

---

## 1. 当前状态

| 项 | 状态 |
|---|---|
| 设计文档 | 完成（README / gate-plan / decisions 三份） |
| 实现代码 | **第 1–4 步静态部分完成**：`platform/floor.lock.json`、PE 解析器、收割脚本、`check-platform.ps1` 与构建接入、平台边界 lint（基线冻结，未收敛） |
| 矩阵与决策层 | **第 6 步完成（契约/静态层）**：行为矩阵、空债务账本与 schema、纯函数决策、矩阵生成测试、启动身份快照 |
| 探针 | **只读探针已实现并跑过真机**：`--platform-probe` 产出 `capabilities.json`（OsIdentity + 唯一指纹 + `collected_at` + 逐能力观测）；指纹不匹配或超 30 天拒绝使用。破坏性行为（hide/restore、托盘挂钩）**未执行** |
| 收割产物 | `os-surface.lock.json` 为 **unharvested**；收割脚本完成，真实目标 OS 数据待收割。注意：本机 19044 可直接用于收割 B 档数据 |
| 真机验证 | **开发机本身就是 Tier B**：Windows 10 IoT Enterprise 21H2 / 19044.7846。19044 上的单机观测已产生（窗口效果层），但单机单指纹按 §8 只能记 `sampled`，不足以升 `verified`，也不能外推到 17763/18363 |

---

## 2. 已核实事实

confidence 定义见 `gate-plan.md` §4.8：`verified` 真机证实 / `experimental` 有依据未实证 / `assumed` 推断。

### 2.1 代码级（读仓库文件得出，可直接复核）

| 事实 | 证据 | confidence |
|---|---|---|
| csproj 无目标版本：`<TargetFramework>net10.0-windows</TargetFramework>` | `src/MagicCommunity/MagicCommunity.csproj:4` | verified |
| 全仓零 `SupportedOSPlatform` / `NTDDI_VERSION` / `_WIN32_WINNT` 标注 | 全仓检索无匹配 | verified |
| `DllImport` 分散在 70+ 个文件 | 检索统计 | verified |
| 原生渲染器用 `ICompositorDesktopInterop::CreateDesktopWindowTarget`，共 8 处调用点 | `src/composition-trial/trial-ole.h:90` 等 | verified |
| `CompositionDesktopTrial.cs` 自述为 "Win32 / D2D / DirectWrite / Windows.UI.Composition" | `src/MagicCommunity/CompositionDesktopTrial.cs:33` | verified |
| Widget 通过 `@seelen-ui/lib` + `@tauri-apps/api` 通信，运行在 Tauri/Seelen 宿主内 | `widgets/desktop/grid-src.js:9-11` | verified |
| `NativeTaskbarLease` 是租约式隐藏/恢复 Explorer 任务栏，不渲染任务栏 | `src/MagicCommunity/NativeTaskbarLease.cs` | verified |
| `profiles/` 下只有 `seelen-toolbar` 与 `seelen-popups`，无 taskbar widget | 目录清点 | verified |
| fork 已有 `winver.rs`、`undocumented/mod.rs`、`telemetry.rs` 可供复用 | `experiments/native-host-patch/src/background/` | verified |

### 2.2 官方文档级（查询日 2026-12-04）

| 事实 | 来源 | confidence |
|---|---|---|
| .NET 10 支持矩阵只列 Win10 **21H2 / 1809 / 1607(LTSC/Enterprise)**，1507、1511 不在内 | https://learn.microsoft.com/dotnet/core/install/windows | verified |
| `windows-2019` runner 于 **2025-06-30 移除** | actions/runner-images#12045 | verified |
| 当前 Windows runner 标签仅 `windows-latest` / `windows-2025` / `windows-2025-vs2026` / `windows-2022` / `windows-11-arm` | https://docs.github.com/actions/how-tos/write-workflows/choose-where-workflows-run/choose-the-runner-for-a-job | verified |
| WebView2 支持的 OS 与 Microsoft Edge 一致，矩阵含 "Windows 10 Enterprise 2016 LTSC"(=14393)，SAC 侧下限更高 | https://learn.microsoft.com/deployedge/microsoft-edge-supported-operating-systems | **experimental**（二手转述，未逐字核对原文） |

### 2.3 仍属推断（`assumed`，禁止进默认路径）

| 推断 | 待核方式 |
|---|---|
| MSIX 最低要求 1709 | 查 MSIX 官方要求原文 |
| `CreateDesktopWindowTarget` 精确起始版本为 1809 | 用 `.winmd` 契约版本核对，或在 17763 上跑探针 |
| Seelen/Tauri 宿主自身的 OS 下限 | 查 Rust `windows` crate 与 Tauri 版本要求 |

### 2.4 19044 单机观测（2026-12-07，sampled）

本机 Windows 10 IoT Enterprise 21H2 / `19044.7846` / `IoTEnterpriseS` / x64，复用 Effects 指纹 `35f1d31dcc2bab4278d03752aab73d01ae26691670a79e8b287f90b95c2a3cb1`。离屏且不可见 HWND 上，DWM 属性 38（值 2）返回 `0x80070057`；深色标题栏属性 20（值 1）返回 `0x00000000`，属性 19（值 1）返回 `0x80070057`，仅证实 API 接受/拒绝，未验像素。注册表与已安装 PE 头检出 WebView2 `158.0.4370.61` / x64，未启动 Runtime。仅这三条 B 档行获得 `sampled`（backdrop available=false，dark-titlebar/WebView2=true），无 verified 提升。当前执行线程位于隔离 desktop，通过只读输入桌面 `Default` 枚举取得真实拓扑：1 个 `Shell_TrayWnd` 根（`0x20018`），完整子树 24 个句柄、最大深度 3，`TrayNotifyWnd`/`SysPager` 各 1 个、`ToolbarWindow32` 共 3 个；本次跳过窗口 0、callback_error=null，仅支持结构前置条件；已检查注册位置和仓库指针未检出 Seelen，**未启动验证**。hide/restore 与图标采集未执行，相关行不提升。完整原始结果见根目录 `capabilities.json`；指纹不匹配或超过 30 天的证据拒绝使用，不能据此宣称 Tier B 兼容已完成。

---

## 3. 待验证清单（探针必须覆盖）

| # | 断言 id | 要验什么 | 需要什么 | 状态（2026-12-07） |
|---|---|---|---|---|
| 1 | `dwm_backdrop_accepted` | `DWMWA_SYSTEMBACKDROP_TYPE` 在 17763/19045 的实际返回值 | 目标版本机器 | **19044 已测**：属性 38 被拒 `0x80070057`；17763 未测 |
| 2 | `dwm_dark_titlebar_attr` | 1909 深色标题栏属性号是 19 还是 20 | 18363 端口 | **19044 已测**：属性 20 接受 `0x00000000`、属性 19 拒绝 `0x80070057`；**1909 仍未回答**——19044 拒 19 不能推出 1909 用 19 |
| 3 | `taskbar_guard_hide_restore_roundtrip` | 经典单层 `Shell_TrayWnd` 上能否正确隐藏并恢复 | 18363 或 17763 | **结构前置已确认**（19044 单层 1 根 / 24 句柄 / 深度 3）；**行为未测**，会动用户桌面，需显式确认 |
| 4 | `tray_capture_sees_icons` | `WH_CALLWNDPROCRET` 挂钩在 `TrayNotifyWnd`/`SysPager` 结构上能否取到图标 | 18363 | **结构前置已确认**（`TrayNotifyWnd` 1、`SysPager` 1、`ToolbarWindow32` 3）；**挂钩行为未测** |
| 5 | `webview2_available` | 14393 上 WebView2 能否安装运行 | 14393 | **19044 已测**：Runtime `158.0.4370.61` / x64 存在；14393 未测 |
| 6 | `seelen_host_starts` | Seelen/Tauri 宿主在 1809 上能否启动 | 17763 | 19044 上已检查注册位置与仓库指针**未检出宿主**，未启动验证；不能据此说"宿主不可用"，也不能说"能启动" |

**没有 6 条实测之前，Tier B 只能承诺"不崩溃 + 核心文件操作可用"，观感类一律 `experimental`。**

注意区分两类"未测"：**读不到的**（需要别的 build）和**不敢做的**（hide/restore、托盘挂钩会改用户桌面）。前者等机器，后者等一句明确授权。

---

## 4. 待决策（有默认值，可带默认开工）

| # | 问题 | 当前默认 |
|---|---|---|
| 1 | 地板 17763 vs 14393 | **17763**（14393 需第三套渲染器） |
| 2 | WebView2 是否一等可选 | **是**（Plan B 阈值 16299） |
| 3 | Tier C 是否拉起 `taskbar-guard` | **不拉起**，记入账本 |
| 4 | 私有 ABI 采集器范围 | 先做导出差分 + 窗口枚举；vtable 白名单化后做 |
| 5 | 遥测默认值 | 手动导出为默认，自动上报默认关 |
| 6 | 尝鲜入口权限 | 仅预览通道，带 `expires` |

---

## 5. 下一步可执行动作（严格按依赖排序）

PowerShell 7 无内置 YAML 解析器，仓库不引入新依赖，因此地板和行为矩阵采用 JSON。

| 步 | 产出 | 依赖 | 预计 | 状态 |
|---|---|---|---|---|
| 1 | `platform/floor.lock.json` + 地板计算（`tools/dev/check-platform.ps1`） | 无 | 半天 | 静态部分完成 |
| 2 | 收割脚本 + `platform/os-surface.lock.json` | 实际收割需一台目标版本机器 | 1–2 天 | 静态部分完成；锁文件 unharvested，待真机收割 |
| 3 | PE 导入表检查器 + `tools/dev/check-platform.ps1`，接入 `build-preview.ps1` 的打包回执之前（开发期 warn，`CI=true` 时 fail；可用 `-SkipPlatformCheck`） | 步 1、2 | 半天 | 静态部分完成 |
| 4 | lint 边界：`src/MagicCommunity/Platform/**` 外禁止新增裸 `DllImport` / `LibraryImport` 与动态加载 | 步 3 | 1–2 天 | 静态部分完成（基线冻结，未收敛） |
| 5 | 探针 + `behavior-matrix.json` + `debt.json` | 一台目标版本机器（**本机 19044 即可覆盖 B 档只读部分**） | 3–5 天 | **只读探针部分完成**：`--platform-probe` 已产出 19044 真机快照，3 条 B 档行获得 `sampled`；破坏性行为探针（hide/restore、托盘挂钩）未做 |
| 6 | `PlatformDecision` + fixture 测试 + 矩阵生成测试 | 步 5 | 2–3 天 | 契约/静态层完成（含矩阵与账本骨架）；现有 Win11 调用路径保留，无 verified 提升 |

### 5.1 第 1 步可以直接落地的现成入口

```xml
<TargetFramework>net10.0-windows10.0.17763.0</TargetFramework>
<SupportedOSPlatformVersion>10.0.17763.0</SupportedOSPlatformVersion>
```

配合 CA1416 分析器，可让高于地板的 WinRT / Win32 调用在**编译期**报错。注意：首次开启会撞到大量告警，应逐文件启用并维护 suppression 清单逐批收敛。

---

## 6. 术语表

| 术语 | 含义 |
|---|---|
| **Tier** | 能力集档位，不是版本号区间。A 22000+ / B 17763–19045 / C 14393–17134(`reserved`) |
| **闸门** | `imports`（导入表比对）/ `surface`（导出锁文件）/ `probe`（探针）/ `ledger`（债务账本） |
| **地毯式** | 数据权威、不依赖采样（静态导出/契约） |
| **采样** | 依赖机器实测或社区提交，有选择性偏差（行为差异） |
| **stub** | 已实现但明确是临时方案，**必须由人显式标注**并写理由 |
| **human_set** | 配置项是否被人显式改过的一个布尔位；远程下发仅在 false 时允许 |
| **逃生阀** | 低档用户强开高档能力的 flag，失败后状态必须仍可用 |

---

## 7. 协作约定（给下一个 AI 会话）

1. **不修改 git 配置**。提交身份用 `git -c user.name=... -c user.email=...` 临时指定。
2. **不擅自 push**。推送前确认分支与远程，且不得 force-push `main`。
3. **事实性断言必须标 confidence**。代码级判断可以说"是"；OS 级判断只能说"待探针证实"。
4. **矩阵只放决策**。OS 表面、调用点、样本数是生成物，不得手写。
5. **不要把"临时方案"沉默地留下**。要么标 `stub` 并写理由，要么修掉。
6. **本项目不渲染任务栏**，任何"复现居中任务栏"的推论都是错的，先复核 `NativeTaskbarLease.cs`。
7. **构建前置不要去猜**：`tools/dotnet` 由 `tools/bootstrap_dotnet.ps1`（或 `.py`）落地；`artifacts/transition-frames-hd/` 缺了会直接 Error，可从 `resources/transitions/` 复制预构建的 `.frames` + manifest 顶上（半分辨率够编译，全分辨率需 ffmpeg）。
8. **AI 助手跑在独立 desktop 上**。实测执行线程在 `WinSta0\CodexSandboxDesktop-…`，裸 `EnumWindows` 枚举不到用户任务栏，必须通过只读 `OpenInputDesktop("Default")` 再枚举；这不是"任务栏不存在"。
9. **托管异常不能跨原生回调**。在 `EnumWindows` / `EnumChildWindows` 回调里 `throw`，会让 API 返回 FALSE 且 `GetLastError()==0`，极易被误读成"环境拒绝"。回调内一律捕获并计数。
10. **只读优先**：会改变用户可见状态的操作（hide/restore 任务栏、切换桌面、SetWindowPos）在探针里必须显式标注为"未执行"，不得为了补数据偷偷做。

---

## 8. 已知风险

| 风险 | 说明 |
|---|---|
| 单机不等于样本 | 现有 19044 观测全部来自一台 IoT Enterprise 机器、一个指纹；按 §8 只能 `sampled`。IoT Enterprise 组件子集比零售版更少，不能直接当通用 19045 结论 |
| 只读证据≠行为可用 | DWM 属性被接受、任务栏结构存在，都不等于 hide/restore 能正确往返、不等于托图标能被 Hook 采到 |
| 低档差异仍未覆盖 | 17763 / 18363 的行为结论一条都没有；`dwm_dark_titlebar_attr` 的 19 vs 20 之争仍未回答 |
| Evergreen 地板漂移 | WebView2 随 Edge 更新可能抬高下限，`floor.lock.json` 需 `drift_check: monthly` |
| 采样有偏 | 愿意提交报告的机器通常是"被折腾过"的，需用 `system_fingerprint` 分层 |

---

## 9. 文档地图

| 文件 | 回答什么 | 什么时候读 |
|---|---|---|
| `README.md` | 这是什么、结论速览、默认值 | 第一次进 |
| `gate-plan.md` | 为什么这样设计、怎么落地 | 要动手时 |
| `decisions.md` | 为什么否掉其他选项 | 想推翻某个结论时 |
| `HANDOVER.md`（本文） | 现在到哪、下一步做什么 | 隔一段时间回来时 |
| `../capabilities.json`（仓库根） | 本机真机能力快照：逐能力观测、HRESULT、唯一指纹、`collected_at` | 想引用"实测值"时 |
| `../../platform/behavior-matrix.json` | 能力 × 档位 × 状态 × confidence 的唯一权威矩阵 | 想知道某档允许什么时 |
| `../../platform/debt.json` | 显式缺口账本（谁认领、何时复审、缺了走哪个已注册回退） | 想"先凑一个实现"时 |
