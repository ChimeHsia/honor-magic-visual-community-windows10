# 社区版窗口磨砂预览接入

范围是我们的 `CommunityWindow` 窗口。没有修改桌面图标、系统壁纸、任务栏或其他应用；没有宣称系统级材质一致。

## 开关

默认关闭。正常构建仍为 `0.5.1`，不会显示开关，也不会执行效果，即使偏好文件已写入 `"glassPreview": true`。

在用户给定的 build 命令后添加 `-p:CommunityPreview=true` 可构建 `0.5.1-preview`。预览版在「设置 → 外观 → 预览功能 → 窗口磨砂与圆角」中开关，保存至当前数据根的 `data/ui-preferences.json`，立即应用到已打开窗口，也应用到之后打开的窗口。关闭后会保存 `false`。

## 接入与回退

`CommunityWindow` 统一拥有一个效果 lease。各派生窗不接入效果；设置窗仅提供开关 UI。关闭路径不创建 lease，不调用区域 API，不覆写背景或布局、阴影。背景使用可移除的 WPF 动画覆盖，保留底层值及绑定；派生窗继续设置背景时也不需要另写适配。

通过只读 `IDesktopWallpaper` getter 获取每屏壁纸和物理坐标，支持 center/tile/stretch/fit/fill/span。将所有屏幕绘入壁纸 atlas，调用现有 `SelfDrawnGlass.Render` 后缓存。移动/缩放/DPI 消息只改变缓存视口；原生圆角按窗口实际 DPI 和尺寸重算，客户区增加 1 物理像素亮边。原生标题栏继续由 Windows 绘制。

每次从关闭切到开启时废弃旧缓存，避免关闭期间更换壁纸后使用旧图；开启时收到设置/显示器变化消息也会废弃缓存。缓存创建同步执行一次，超大虚拟桌面（超过 6400 万像素）会拒绝启用并回退。

准备完所有 WPF 资源后提交区域；任何异常会移除覆盖与亮边并恢复原生区域。该窗本轮启用进入失败状态，用户可关闭后重新开启重试。最小化时恢复，恢复显示后重新裁切和设置区域。关闭窗口前释放 lease。原有 `Platform/Effects` 文件没有修改。

## 复验

```powershell
pwsh -NoProfile -File tools/dev/check-glass-wired.ps1
```

默认使用主树 SDK 和 HD transition 资源，路径可通过脚本参数替换。脚本先构建正式版验证误开无效，再构建预览版拍图，最后执行三组既有测试和平台 lint。也可以在已有预览构建上直接运行 `--glass-wired-check --root <worktree> --report <json>`。

验证只在 `artifacts/glass-wired/<runId>/fixture` 写隔离偏好。设置窗的开启/关闭走实际 ToggleButton 点击及持久化路径。截图使用已显示窗口的 WPF visual，采用与 `ExportPage` 相同的 `RenderTargetBitmap` 机制，按实际 DPI 导出客户区；再依据实际 `GetWindowRgn` 回读清除区域外 alpha。没有绘制替代 UI 或合成背景。`PrintWindow` 在本机无法导出 WPF 内容，因此未用于最终证据。原生标题栏和窗口外 DWM 阴影不属于这些客户区截图。

关闭回退验证包括：

- `*-off.png` 与 `*-restored.png` 的尺寸、格式和所有像素字节完全相等。
- 原生区域种类/形状、`GWL_STYLE`、`GWL_EXSTYLE` 与开启前完全相同。
- 偏好重新读取为 `false`，效果 lease 已移除。
- 故障注入覆盖壁纸、模糊结果和区域提交后异常，验证相同像素和原生状态回退。
- 移动/缩放和最小化/恢复后仍应用成功，且模糊构建计数不增加。

## 本次证据

预览运行：`20261207-190159-501863`，正式版运行：`20261207-190131-b36623`。

四张要求的截图位于 `artifacts/glass-wired/20261207-190159-501863/`：

- `settings-off.png`
- `settings-on.png`
- `weather-info-off.png`
- `weather-info-on.png`

同目录还保留两张 `*-restored.png` 和 `report.json`。`artifacts/glass-wired-validation/` 中正式版、预览版、`window-effects-test`、`platform-decision-test`、`platform-probe-test` 均为 `allPass: true`。平台 lint 为 `passed: true`，357 个既有入口，新增 0，基线漂移 0。两种构建均成功，只有原有 CS4014 / SYSLIB0057 警告。

本机是 Windows 10 build 19044，只有一块实际显示器，窗口 DPI 为 120。本次验证了该显示器上的位置、尺寸及最小化/恢复，不把此结果描述为混合 DPI 跨屏验收。

本会话的主树 `.git/worktrees/.../index.lock` 写入被沙箱拒绝，无法推进当前 worktree 分支。因此提交保存在 `artifacts/glass-wired-commit/repo.git`，并导出 `glass-wired.bundle` 与 `glass-wired.patch`；父提交是本 worktree 原始 HEAD。没有修改原有 Git 配置、push 或 amend。工作树源码改动保留。

最担心的三个具体场景：

1. 从负坐标的 100% 副屏拖到 150% 主屏，同时窗口跨越两屏：消息顺序可能暴露裁切与区域更新的瞬时错位；本机没有这组硬件可实测。
2. 多块 4K 显示器首次开启或壁纸轮播失效缓存时：同步 atlas 构建可能造成可见停顿，或者分配/解码失败。后者会整体回退，前者仍需更大配置实测。
3. 驱动/窗口销毁竞态导致区域回读或恢复也失败：正常失败注入已验证可恢复，但若操作系统连恢复请求都拒绝，应用无法保证视觉立即复原；lease 记录失败，不把 API 失败描述成成功。
