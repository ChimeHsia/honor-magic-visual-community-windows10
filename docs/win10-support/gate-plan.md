# 闸门方案：能力契约 + 自动差异扫描

> 方案稿；第 1–4 步静态部分已实现（lint 基线冻结，边界未收敛），目标 OS surface 尚未收割，其余闸门待实现。相关源码位置均标注在文中，便于核对。

## 0. 核心反转

1. **二进制自己声明用了什么能力** —— PE 的 import + delay-import 表已由链接器枚举完毕，不需要读源码。
2. **目标 OS 有什么能力** —— 从 SDK 元数据、PE 导出表、API Set Schema 机械算出，不需要读文档。
3. **两者求差** —— 闸门阻断，缺口只能进"显式债务账本"，没有默认放行。

## 1. 地板：`required` 才算地板，`optional` 只进矩阵

PowerShell 7 无内置 YAML 解析器，仓库不引入新依赖，因此 `floor.lock.json` 与 `behavior-matrix.json` 采用 JSON。

`platform/floor.lock.json`（各组件另含 `source` 字段，见实际锁文件）：

```json
{
  "schema_version": 1,
  "declared_floor": 17763,
  "components": [
    { "id": "dotnet-runtime", "kind": "required", "min_build": 14393, "verified_by_probe": false },
    { "id": "windows-ui-composition", "kind": "required", "min_build": 17763, "verified_by_probe": false },
    { "id": "dcomp-d3d11", "kind": "required", "min_build": 9200, "verified_by_probe": false },
    { "id": "webview2-evergreen", "kind": "optional", "min_build": 0, "plan_b_floor": 16299, "drift_check": "monthly", "verified_by_probe": false }
  ]
}
```

`computed_floor` 由 `tools/dev/check-platform.ps1` 计算并写入报告，`declared_floor` 不得低于它。**只计算 required 且 `verified_by_probe: true` 的组件**；尚无 required 组件取得探针证据时，按全部 required 计算并标记 `provisional`。optional 永不抬高地板；补证据后重跑脚本，不在代码里硬编码版本门槛。

### 1.1 为什么下限是 17763 而不是 1607

原生渲染器不是通用 DComp，而是 WinRT `Windows.UI.Composition` 的桌面窗口目标，全仓 8 处调用点：

```90:90:src/composition-trial/trial-ole.h
auto &g=window.app.graphics;check_hresult(g.compositor.as<abiComposition::Desktop::ICompositorDesktopInterop>()->CreateDesktopWindowTarget(hwnd,FALSE,reinterpret_cast<abiComposition::Desktop::IDesktopWindowTarget**>(put_abi(target))));visual=g.compositor.CreateSpriteVisual();target.Root(visual);Move();
```

该 API 自 **1809 (17763)** 起可用。而 Widget 路径依赖 Seelen 宿主（Tauri + WebView2）。

**结论：在 14393–17134 上，两条渲染路径同时不可用。** 支持 1607 不是"多一轮验证"，而是"再写一套基于 legacy DComp 的渲染器"。故 Tier C 标 `reserved`，保留位置但不承诺。

### 1.2 地板按分发通道计算

```yaml
channels:
  portable-zip:  { floor: 17763 }
  oneclick-exe:  { floor: 17763 }
  msix:          { floor: 17763 }
```

MSIX 本身要求 1709，低于 17763，**不构成限制**。真正会抬地板的是 Windows App SDK（1809+），本项目用 WPF 不使用它。

## 2. Tier：不要让用户知道版本号

Tier 由**能力集**定义，不由版本号定义。1909 与 19045 能力集几乎相同，自动同档。

| Tier | 构建范围 | 渲染路径 | 承诺 |
|---|---|---|---|
| A | 22000+ | Widget + 原生 | 完整 Win11 观感 |
| B | 17763 – 19045（含 1909） | Widget + 原生 | 功能完整，观感朴素；**不崩溃 + 核心文件操作可用** |
| C | 14393 – 17134（`reserved`） | 需第三套渲染器 | 暂不承诺 |

落地方式：安装器首启跑探针，直接输出"你的机器 = Tier B"，而不是让用户查版本号。

### 2.1 「居中任务栏」这个决策不成立

`NativeTaskbarLease.cs` 是租约式启停：拉起 `taskbar-guard`，通过 `--show` / `--hide` 事件对操作**Explorer 的任务栏**，并写 recovery journal 保证异常退出可还原。`profiles/` 下只有 `seelen-toolbar`（顶栏）与 `seelen-popups`，**没有 taskbar widget**。

因此"复现居中任务栏"成本为 0。真正需要探针验证的是两条：

| 待验证 | Win10 现实 | 断言 |
|---|---|---|
| guard 隐藏/恢复语义 | 经典单层 `Shell_TrayWnd` | `taskbar_guard_hide_restore_roundtrip` |
| 托盘采集（`WH_CALLWNDPROCRET` 挂钩） | `TrayNotifyWnd` / `SysPager` 结构 | `tray_capture_sees_icons` |

## 3. 三类差异与自动化边界

| 类别 | 例子 | 数据源 | 自动化 |
|---|---|---|---|
| 存在性/形状 | 符号、WinRT 契约版本、API Set 层级 | `.winmd`、`NTDDI_*`、导出表 | 全自动 |
| 行为 | 属性被接受却静默无效、默认值不同、拓扑差异 | 策展矩阵 + 探针 | 半自动 |
| 私有 ABI | 未公开接口、vtable 序、窗口类名 | 跨版本差分 | 不可文档化 |

### 3.1 文档不自动扫描，降级为引用

| 层 | 来源 | 方式 | 覆盖 |
|---|---|---|---|
| 元数据 | `.winmd`、`[SupportedOSPlatform]`、`NTDDI_*` | 全自动 | 存在性 + 最低版本 |
| 文档 | learn.microsoft.com | 人工引用，CI 只校验可达 | 行为说明 |
| 实测 | 探针 | 半自动 | 行为事实 |

"最低支持版本"在元数据里就有，不需要读文档。**不要自动解析文档内容**：散文歧义会产生假阴性，而假阴性比不扫更危险。文档的唯一位置是矩阵行的 `source` 字段。

## 4. 四道闸门

| 闸门 | 回答什么 | 数据来源 |
|---|---|---|
| `imports` | 我们用了什么 | 构建产物 import 表（自动、权威） |
| `surface` | 目标 OS 有没有 | 真机 `dumpbin /exports` 收割，入库 `os-surface.lock.json` |
| `probe` | 行为是否一致 | 探针在目标 OS 上的实测结果 |
| `ledger` | 缺口怎么处理 | 人写的债务账本，带 `acked_by` |

### 4.1 imports：链接器即枚举器（成本≈0）

- 解析每个导入 DLL 的 **API Set contract 层级**与导出符号，与 17763 / 19045 / 22621 求差。
- 抓最致命一类：**Win10 上 DLL 根本加载不起来**（缺导出），而非调用时返回错误。
- **堵逃生口**：目标是 `GetProcAddress` / `LoadLibrary` 只能在平台层动态加载入口内，每处携带 capability id；当前 lint 仅强制 `src/MagicCommunity/Platform/**` 边界及旧债基线，能力绑定待实现。
- 反向覆盖：WinRT 契约版本从产出程序集元数据读。

> 现状：70+ 文件裸 `DllImport`，全仓零 `SupportedOSPlatform` 标注，csproj 无 `TargetPlatformMinVersion`。

静态入口：`pwsh -NoProfile -File tools/dev/check-platform.ps1 -BuildPath <产物文件或目录> -TargetBuild 17763`；目录递归扫描 `.exe` / `.dll`，同时检查普通与延迟导入、名字与序号导入。`Get-PeImports.ps1` 保留完整 API Set 契约名及 `lN-N-N` 版本；当前只做精确契约/符号匹配，未收割的契约会失败，不推断其可用性。capability 归属为启发式提示；托管原生导入的二进制枚举、WinRT 元数据检查待后续实现。

平台边界 lint 已落地：`pwsh -NoProfile -File tools/dev/check-platform-lint.ps1`，仅允许 `src/MagicCommunity/Platform/**`，扫描其余 C# 源码的 `DllImport` / `LibraryImport` 及四类动态入口（不扫描 bin/obj）。
`platform/dllimport-baseline.json` 按具体文件、符号、类别及出现次数冻结旧债，基线只减不增；行号仅定位，新增违规或旧条目消失均退出 1，收敛后本地显式 `-RefreshBaseline` 删除失效条目并输出新增/删除 diff，CI 禁止刷新。
主检查在 imports 比对前运行 lint，将 JSON 写入同一 `report.json` 的 `lint` 段；本地 warn，`CI` 已设置且非 `false` 时 fail，与 imports 一致；独立 `-SelfTest` 使用三个临时假样本。
这是词法检查（不是 C# 语义分析，不能解析别名；插值字符串保守扫描），基线冻结不等于边界已收敛，也不表示平台层已隔离或能力契约已补齐。

### 4.2 surface：锁文件

`platform/os-surface.lock.json` 包含：每构建 × 相关 DLL 的导出名集合、API Set 契约层级、关键 CLSID/IID 注册情况。回归面从"上机跑一遍看现象"变成"一次文本 diff 审阅"。

已实现部分采用 `schema_version: 1`、`status: unharvested|harvested`、`builds[]`；每个快照记录 `build` / `ubr` / `architecture` / `harvested_at` / `modules[]`，模块含 `name` / `file_version` / `exports[]`（`name`、`ordinal`、`forwarder`）。在目标 OS 运行 `pwsh -NoProfile -Command '& ./tools/platform/New-OsSurface.ps1 -Dll kernel32.dll,user32.dll,dwmapi.dll'`，需 VS 开发者 shell 的 `dumpbin.exe` 或指定 `-DumpbinPath`。同 build/architecture 的再次收割替换整个快照，须传完整 DLL 清单；其他快照保留。API Set Schema 到宿主的映射、CLSID/IID 收割尚未实现。

缺失或 `unharvested` 的 surface 在本地 warn 并退出 0，`CI` 已设置且非 `false` 时退出 1；有数据时必须提供产物且命中目标 build/architecture，避免空扫描误通过。报告位于 `artifacts/platform-check/<runId>/report.json`。构建入口在产物生成及原有自检后、打包回执前检查：本地非阻断，`CI=true` 时阻断，`-SkipPlatformCheck` 可跳过。

### 4.3 probe：唯一真相源

`platform-probe.exe` → `capabilities.json`：可加载的 DLL/符号、可实例化的 COM 类、DWM 属性的实际返回值、任务栏/托盘拓扑、DPI 行为、右键菜单实际路径。

三重用途：闸门 oracle；**探针即规格**（先有探针再移植）；安装器前置检查 + 用户报障附件。

### 4.4 ledger：显式债务账本

失败条件：① 用到但未登记；② `review_by` 过期；③ `on_missing` 不是已注册方案；④ 缺 `acked_by`。

第三条是封死"catch 住就算处理了"的关键。

### 4.5 私有 ABI：三种采集器，防三种不同失效

| 采集器 | 防什么 | 手段 | 成本 | 漏掉的后果 |
|---|---|---|---|---|
| 导出/序号差分 | 签名变了 | `dumpbin /exports` 求差 | 极低（复用 surface） | 静默算错 |
| vtable 快照 | **顺序变了** | 探针取 vtable，记方法数 + 前 N 个方法 RVA 偏移哈希 | 最高，需白名单 | 崩溃且难复现 |
| 窗口/消息快照 | 结构变了 | 枚举类名与父子层级；消息 ID 探测 | 低（枚举）/ 高（消息） | `FindWindow` 找不到 → 静默失效 |

三者不可互相替代。优先级：导出差分与窗口枚举先做，vtable 白名单化后做，消息探测最后。

人的字段只有 `owner` / `ticket` / `reason` / `review_by`，其余由采集器填。调用点标 `[PrivateAbi("id")]`，analyzer 拒绝未注册 id。

### 4.6 逃生阀：flag 是「声明式升级尝试」

允许用户在低档强开高档效果，但必须满足：

1. **失败后的状态必须可用**。装饰类（材质、圆角、贴靠布局）天然满足——没有就是没有；功能类（沉浸式菜单）必须退到已认证实现，否则不给开关。
2. **flag 是能力集覆盖**（`caps.override = {...}`），仍走唯一的 `PlatformDecision.Resolve`，不许散落成几十个 `if`。
3. **每次尝试必须留痕**：`{capability, build, ubr, attempted, result, fallback_used}`。

矩阵需 `kind: cosmetic | functional` 字段，闸门按 kind 施加不同规则。**所有 `cosmetic` 项可批量获得尝鲜入口**（仅预览通道），无需逐个开发 UI。尝鲜项必须带 `expires`，到期未转正自动关闭。

### 4.7 沉默也是数据

1. **让安装器替用户发言**：首启上报"构建号 + 落档"，不依赖用户主动联系。
2. **零也是结论**：账本条目带 `review_by`；窗口内该档安装数为 0 → 自动退档，避免永久悬空。
3. **两条隐私路径**：默认手动导出 `capabilities.json`（零联网）；可选自动上报（默认关，只报构建号/档位/能力结果）。

### 4.8 三层信心

| 值 | 含义 | 允许位置 |
|---|---|---|
| `verified` | 真机探针通过 | 默认路径 |
| `experimental` | 有依据未实证 | 仅 flag 之后 |
| `assumed` | 推断（含模型记忆） | **禁止出现在任何路径** |

区分两类判断：「本项目不渲染任务栏」是代码级判断（可读代码证实）；「Win10 经典任务栏结构与 Win11 不同」是 OS 级判断（只能探针证实）。后者不得以肯定语气进默认路径。

### 4.9 探针机必须自我暴露偏差

单台定制、全补丁、单一机型只能当**地板探针机**，不能当代表性样本。探针须记录 `system_fingerprint`：构建号 + UBR + 是否 shell 替换 + 是否加载非微软签名模块。

设计成"跑一次管半年"：一次运行产出 JSON 入库，闸门反复比对，不需要该机常在线。

## 5. 防静默吞异常

1. **单一咽喉**：能力在启动时一次性解析，产出 `capability report`，无法被局部 catch 掩埋。
2. **方案必须注册**：`PlatformDecision.Resolve(caps, request) -> Action` 纯函数；返回 `Unsupported` 且矩阵无对应项 → 闸门失败。
3. **catch 白名单 lint**：平台层外的 `catch` 不许吞 `Platform*Exception`；平台层内的必须 `Caps.RecordDegraded(capId)`。
4. **动态加载令牌化**：`Caps.Load("dwmapi.dll")` 返回令牌，`null` 不可直接用，必须 `.OrFallback(id)` —— 把"忘了判断"变成类型错误。

## 6. 回归削减

1. **把 OS 差异变成纯函数**：用 fixture 能力集（`17763` / `19045` / `22621`）跑单元测试，**不需要 VM**。
2. **测试由矩阵生成**：矩阵每行 → 一个契约测试；加档位时测试数量涨、编写量不涨。
3. **在地板 OS 上开发**：让受限路径成为日常路径。
4. **差分回放**：私有面用快照哈希跨版本 diff，只在收割时跑。

## 7. 成本阶梯与 CI 可行性

| 档 | 内容 | 基建 |
|---|---|---|
| **L0** | 手工收割 + JSON 入库；`check-platform.ps1` 挂在 `build-preview.ps1` 前 | 零 |
| **L1** | 探针在真机/VM 上跑，`capabilities.json` 入库 | 一台目标版本机器 |
| **L2** | CI 自动重跑 | 暂不做 |

### 7.1 托管 runner 的真实能力

- 当前 Windows 标签只有 `windows-latest` / `windows-2025` / `windows-2025-vs2026` / `windows-2022` / `windows-11-arm`。
- **`windows-2019`（17763）已于 2025-06-30 移除**。
- **`windows-2022` 是 Server 2022 = 20348，不是 Win11**；`windows-2025` = 26100。

三重不匹配：Session 0 非交互（无 shell/任务栏/托盘）、无 GPU（WARP）、Server SKU（shell 组件子集）。结论：

- **比对**（纯函数、只读 JSON）可放托管 runner；
- **收割**（需真实桌面会话）只能真机。

**比对不需要 1909，只有收割需要。** 1909 的数据是一次性产出的静态 JSON，入库即可。

### 7.2 自托管不是免费午餐

成本从钱换成：可用性（机器停机即门禁失效）、可归因性（定制环境污染结论）、**安全**（跑 PR 等于让陌生代码在本机执行，本项目还要操作 Explorer/任务栏）、隔离（跑坏的是自己的桌面）。

**结论：不要用自托管做门禁，用本地 VM 做收割。** VM 可快照、可回滚、可重复，恰好解决"定制化污染"与"跑坏了"两个问题。VM 内无 GPU，性能与动画时序不作数，但"API 是否存在 / 是否返回 `E_INVALIDARG` / 窗口结构"类判定有效。

无 VM 时的替代：社区志愿者跑脚本回报（是**采样**，非地毯式覆盖）、云 VM 按小时租、或只做静态部分。

## 8. 状态机与自动排期

每行（capability × tier）只能处于六态之一：

| 状态 | 含义 | 谁标 |
|---|---|---|
| `unimplemented` | 无实现也无替代 | 闸门推导 |
| `stub` | 有代码但明确是临时方案 | **人必须显式标**并写 reason |
| `implemented` | 理论最终版，无实证 | 闸门推导 |
| `sampled` | 有实证但样本少 | 闸门推导 |
| `verified` | 有实证且样本够 | 闸门推导 |
| `retired` | 已退役 | 人标 |

`stub` 必须由人主动承认，否则"临时方案"会永远留在代码里。允许标 stub，但不允许沉默地留着。

排序：状态权重 → 影响档位数 → 调用点数 → `review_by` 距今。输出为构建 artifact 表格 + 为 `unimplemented` 项自动开 issue（带坐标）。

**升级门槛**：同一 build 环（17763 / 18363 / 19044 / 22621）各有 ≥3 个不同 `system_fingerprint` 样本且结论一致，才允许从 `experimental` 升 `verified`。

**矩阵规模 = 实际引用的能力数 × 档位数**，与 Windows 功能数量无关。

## 9. 落地顺序

| 步 | 内容 | 成本 |
|---|---|---|
| 1 | `floor.lock.json` + 地板计算脚本 | 半天 |
| 2 | 收割脚本 + `os-surface.lock.json` | 1–2 天 |
| 3 | 导入表检查器 + `check-platform.ps1` 前置 | 半天 |
| 4 | lint 边界（禁止裸 `DllImport` / 动态加载） | 1–2 天 |
| 5 | 探针 + 矩阵 + 账本 + 私有面采集器 | 3–5 天 |
| 6 | `PlatformDecision` + fixture 测试 + 矩阵生成测试 | 2–3 天 |

第 1–3 步不依赖 VM、不依赖 AI、不依赖 CI。

## 10. 可照抄的现成方案

| 问题 | 现成机制 | 成本 |
|---|---|---|
| 编译期挡住高于地板的 WinRT API | `<TargetFramework>net10.0-windows10.0.17763.0</TargetFramework>` + `<SupportedOSPlatformVersion>10.0.17763.0</SupportedOSPlatformVersion>` | 零 |
| 编译期挡住高于地板的 Win32 API | `[SupportedOSPlatform]` + CA1416 平台兼容性分析器 | 零（需先补标注） |
| API 表面锁文件 | Android Metalava 的 `api.txt` 模式：表面变更必须显式进 diff | 模式照抄 |
| 尝鲜开关 | Chrome Origin Trials / k8s feature gate：默认关 + 显式开启 + 到期自动关闭 | 模式照抄 |
| 缺口分派 | `CODEOWNERS` + 自动开 issue | 零 |

首次开启 TFM 版本会撞到一堵墙，应逐文件启用 + 维护 suppression 清单并逐批收敛，避免一次性多罪并罚。

## 11. 社区参与者的学习成本

只需要理解一句话：**"想先凑一个不完善的实现，就在矩阵里标 `stub` 并写理由。"**

其余由生成器与 CI 自动完成。新人不学也能提交代码，只是其提交会以 `unimplemented` / `stub` 出现在报告里。
