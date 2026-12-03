# CODEBUDDY.md This file provides guidance to CodeBuddy when working with code in this repository.

## 项目概览

Magic 视界社区版：Windows 11 x64 桌面社区项目，提供统一桌面网格、虚拟大文件夹、Windows 文件操作与通用拖放、顶栏弹窗，以及声明式卡片入口和管理。桌面宿主由自研 Win32/.NET 程序实现，桌面 Widget 使用 `@seelen-ui/lib` 2.8.4。项目优先级是**低占用、低延迟、低续航影响**。当前为预览阶段；自动化回执与真实 Windows 桌面验收分开记录。

原创代码采用 AGPL-3.0-only；第三方组件、HONOR 素材与商标适用各自许可，见 `NOTICE.md`、`THIRD-PARTY-NOTICES.md`。

## 环境与准备

需要 Windows x64、Node.js、.NET 10 SDK；原生组件还需 Visual Studio C++ 工具链与 Windows SDK。`tools/dotnet/dotnet.exe` 缺失时先运行 `tools/bootstrap_dotnet.py`。在隔离工作树开发时运行 `pwsh -File tools/dev/setup-worktree.ps1`，它会为 `tools/dotnet`、`experiments/p0/seelen-widget/node_modules`、`experiments/native-host-patch/node_modules` 建立共享 junction 并隔离产物。SDK、工具缓存、构建产物和用户运行数据均不入库。

## 常用命令

### 构建

- `pwsh -NoProfile -File tools/build-preview.ps1`：默认 Web 渲染主构建。依次执行 widget 打包、dotnet publish、guard 构建，再运行 `--self-test` 与 `--smoke`，写 `evidence/preview/<version>/build-receipt.json`。版本号取自 `src/MagicCommunity/AppController.cs` 的 `const string Version`；版本目录已存在会直接报错，需先改版本号。
- `pwsh -File tools/build-preview.ps1 -BuildOnly`：仅构建，跳过自检与冒烟，回执标记 `acceptance=build_only_manual_pending`、`testsRun=false`。
- `pwsh -File tools/build-preview.ps1 -Activate`：构建后调用 `tools/activate-version.ps1` 切换 `app.current.json` 固定入口（需主工作区 main 分支）。
- `pwsh -File tools/build-preview.ps1 -DesktopRenderer composition`：额外编译原生合成渲染器 `MagicDesktopComposition.exe`。
- `pwsh -File tools/build-preview.ps1 -NativeSystem`：集成独立原生后台；**必须**同时传 `-DesktopRenderer composition`，会复制 `MagicSystemNative.exe`、`MagicTrayCapture.dll`、`MagicTaskbarGuard.exe` 等及 `native-backend-build.json`。
- `node widgets/desktop/build.mjs`：单独打包桌面 Widget，用 esbuild-wasm 生成 `widgets/desktop/dist/index.js` 与 `dist/index.css`，并复制 metadata、卡片目录与入口 HTML。
- `pwsh -File tools/build-desktop-guard.ps1 [-OutputDirectory <dir>]`：用 MSVC 编译 `src/desktop-guard/desktop-guard.c` 为 `MagicDesktopGuard.exe`。
- `pwsh -File tools/build-composition-renderer.ps1 -OutputDirectory <dir>`：编译 `src/composition-trial/` 为 `MagicDesktopComposition.exe`（D3D11/D2D1/DWrite/DXGI）。
- `pwsh -File tools/dev/build-native-system.ps1 [-Integrated]`：编译 `src/system-native/*.cpp` 为 `MagicSystemNative.exe`，再调用 shell support 构建并写 `build.json`。分支受限。
- `pwsh -File tools/dev/build-native-shell-support.ps1`：编译托盘采集、任务栏守护、通知权限、原生入口、窗口操作等配套 EXE/DLL。

### 测试

所有自动化测试都是 `MagicCommunity.dll` 的 CLI 模式（`src/MagicCommunity/Program.cs` 分派）。单测试通用形式：

```
tools/dotnet/dotnet.exe versions/<version>/MagicCommunity.dll --root <root> --<flag> --report <report.json>
```

常用 flag：`--self-test`、`--smoke`（可加 `--render <png>`）、`--custom-card-test`、`--desktop-card-test`、`--desktop-refresh-test`、`--desktop-group-test`（可加 `--physical-fixtures`、`--allow-fixture-recycle`）、`--desktop-group-recycle-test`、`--clipboard-move-data-test`、`--desktop-creation-test`、`--desktop-multiselect-test`、`--desktop-menu-functional-test`、`--desktop-properties-test`、`--desktop-grid-settings-test`、`--display-recovery-test`、`--update-window-checks`、`--composition-trial-test`、`--context-menu-self-test`。探针类：`--jump-list-checks`、`--jump-list-probe --target`、`--apps-catalog-probe`、`--desktop-enumeration-probe`、`--native-desktop-probe`、`--context-menu-probe --target`。部分测试要求隔离的 fixture root 并强制 `--report`。

- `pwsh -NoProfile -File tools/dev/check-worktree.ps1`：隔离工作树全量检查，构建后依次跑 6 项测试并校验每项 `allPass=true`，写 `artifacts/check-<runId>/summary.json`。
- `pwsh -File tools/dev/check-worktree.ps1 -Browser`：额外运行浏览器端卡片管理/网格回归。
- `pwsh -File tools/dev/check-native-system.ps1 [-BuildOnly]`：构建原生后台 + `NativeSystemCheck.csproj`，用 `dumpbin /dependents` 断言无 webview/tauri/seelen/sluhk/MSVC 动态 CRT 依赖，并校验 `checks.json` 的 `allPass`。
- `pwsh -File tools/dev/check-community-system.ps1`：原生宿主 patch 的社区系统隔离检查（cargo check + sluhk + legacy）。
- `pwsh -File tools/dev/check-encodeck-integration.ps1`：编码卡集成检查，输出 `result.json`。

### Lint 与类型检查（仅 experiments/native-host-patch）

在 `experiments/native-host-patch/` 下执行：`deno lint`、`deno fmt`、`npm run type-check`（含 tsc、svelte-check、deno check）、`cargo check`。上游 `npm test` 脚本为空，不要指望它验证代码。禁止用 `cargo build --release` 做本地测试或类型检查，用 `cargo check`；只有需要二进制时才用 `cargo build`（debug）。

### 原生宿主 patch 开发

在 `experiments/native-host-patch/` 下：`npm install && npm run dev`（含 `preinstall` 构建 lib、`postinstall` 安装 lefthook）、`npm run tauri dev`、`npm run build:ui`；`npm run build:lib`（`cd libs/core && deno task build`）；`cd libs/core && deno task build:rs` 重新生成 Rust→TS 绑定。`npm run translate` 只在最终提交前运行，开发迭代期手动添加翻译。构建全部内嵌前端用 `node tools/review/build_integrated_frontends.mts <version> [output-dir]`；构建社区系统二进制用 `pwsh -File tools/dev/build-community-system.ps1 -FrontendReceipt <receipt.json>`。

### 分发与激活

- `pwsh -File tools/activate-version.ps1 -Version <version>`：校验回执与 SHA-256 后原子替换 `app.current.json`；`-ManualAcceptance` 配合 BuildOnly 回执。
- `pwsh -File tools/launch-magic.ps1 -CheckOnly`：校验固定入口。
- `pwsh -File tools/dev/build-oneclick-installer.ps1 -BaseDirectory <dir> -UpdateDirectory <dir> -OutputDirectory <dir>`：生成一键安装包（前置已签名的 bundle）。

## 架构与开发约定

### 主程序与前端

`src/MagicCommunity`（.NET 10 WPF `WinExe`，x64）是唯一主程序与编排中心。`Program.cs` 按 CLI flag 分派启动、测试、探针与试用模式；命名管道实现单实例。核心子系统：`AppController`、`DesktopBridge`（文件枚举/布局/菜单/拖放/图标接管的 Win32 桥）、`CompositionDesktopRuntime`（D3D 合成与原生弹窗）、`CustomCardLibrary`、`NativeSystemClient`，自动化检查内嵌为 `*Tests.cs`。csproj 嵌入 `widgets/desktop/dist/*` 与资源，改动前注意 `RequireHdTransitionFrames` 前置条件。

`widgets/desktop` 以 `grid-src.js` 为入口，`.mjs` 模块按页面、卡片、菜单、拖放、选择分工；`build.mjs` 打包 JS 与共享 CSS。Widget 经 `@seelen-ui/lib` 2.8.4 与宿主通信，版本锁定在 `experiments/p0/seelen-widget/package-lock.json`。配置与资源在 `profiles/`、`resources/`、`assets/`、`examples/`。

### 三条隔离路线

桌面宿主、独立原生后台（`src/system-native/` 及 `src/tray-capture/` 等配套 EXE/DLL）、fork 的原生宿主（`experiments/native-host-patch/`）严格隔离，不能互相兜底。

- 独立后台**只用 C++ 标准库与 Windows SDK/API**，禁止引用 Seelen/Tauri/WebView2/上游 Hook。Shell 托盘与音频私有 ABI 只能分别在 `tray-shell-compat.cpp`、`audio-policy-compat.cpp` 声明并标注风险；托盘图标采集用自有 DLL 的 `WH_CALLWNDPROCRET` 定向挂钩，共享资源有硬上限，不得点击他人图标或隐藏任务栏。迁移按实际实现报告，不以健康检查或协议名宣布完成。
- `experiments/native-host-patch` 是 Seelen UI 2.8.9 社区 fork（Rust/Tauri + Svelte/React + Deno `libs/core`，含 `community-system` feature 与 `sluhk.dll`）。其 `AGENTS.md` 为硬性契约：锁顺序 CLI → DATA → EVENT；系统模块采用 `application.rs`（单例 + 内部事件）+ `infrastructure.rs`（命令 + 桥接）惰性注册模式，业务逻辑不得直接 `emit_to_webviews`；命令统一在 `libs/core/src/handlers/commands.rs` 用 `slu_commands_declaration!` 声明，处理器是 `Handlers` 的普通方法，绝不手写 `#[tauri::command]`，改后运行 `deno task build:rs`；用户资源优先于系统资源（HKCU 优于 HKLM）；WinRT 事件用带 `Drop` 的包装器并保存 token。
- UI 只用设计 token，极简扁平、自动明暗，强调色取用户 Windows 强调色，状态色仅表意；无外框 `border`，`outline` 仅用于焦点/状态，颜色不硬编码，弱化文字用 `--slu-std-fg-*` 而非 `opacity`。Widget 视觉放默认主题，半透明仅限工具栏/Dock/堆叠栏；改 UI 前读 `documentation/design-system.md`。跨 Widget 异步共享状态用 `LazySignal`（先注册监听，最后 `.init()`）。Svelte 5 禁止 `use:action`/`export let`/`$:`/`createEventDispatcher`/`<slot>`，`$state` 须用类 getter 封装。Rust 文件项顺序：常量 → 主类型与事件 → impl → 子类型 → 工具函数 → 测试；Serde 标签枚举用命名变体。

### 工具与验收

`tools/*.ps1` 覆盖构建、版本激活、安装与诊断；`tools/dotnet/`、`artifacts/`、`versions/`、`evidence/`、`data/`、`runtime/` 不入库。`docs/` 只有发布说明，权威约束在 `README.md`、两处 `AGENTS.md` 与 `tools/dev/*` 脚本。自动化回执（self-test、smoke、worktree/native check）不等于真实桌面验收：回执标记 `acceptance='automated_only_manual_pending'`，未覆盖真实拖拽、多 DPI 与用户状态。CI 在 release 事件运行 `python3 tools/write-update-manifest.py --fetch --output updates/update.json`。
