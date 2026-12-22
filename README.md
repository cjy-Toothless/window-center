# 窗口居中（WindowCenter）

让 Windows 窗口出现在你正在看的屏幕中央：按一次全局热键，或让新弹出的普通窗口自己归位。

[![CI](https://github.com/cjy-Toothless/window-center/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/cjy-Toothless/window-center/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/10.0)

| 自动居中关闭 | 自动居中开启 |
|:---:|:---:|
| ![深色模式设置窗口，自动居中关闭](docs/settings-dark.png) | ![深色模式设置窗口，自动居中开启](docs/settings-dark-auto.png) |

## 这是什么

一个常驻系统托盘的轻量原生工具，使用 C#、.NET 10 和 WinForms 编写，不安装服务或驱动、不注入其他程序。

- 手动：`Ctrl+Alt+C` 居中当前前台窗口，也可从托盘菜单触发；默认跳过本工具自己的窗口。
- 自动：默认关闭；开启后，新出现或从隐藏恢复可见的普通窗口在位置稳定后自动居中。
- 托盘弹窗保护：默认忽略任务栏通知区域图标的右键菜单与托盘浮层，系统的网络/音量/电池菜单和应用的托盘菜单都不会被居中。
- 目标屏幕：鼠标指针所在显示器的可用工作区，不含任务栏；多屏坐标和 Per-Monitor V2 DPI 换算使用物理像素。
- 排除：可按程序名排除；也可点“从屏幕选择”，直接在屏幕上点击要排除的窗口。排除同时作用于自动与手动。
- 权限：默认以普通权限运行；可在设置中开启“以管理员身份运行”，启动时以管理员令牌重新运行本程序（Windows 可能显示 UAC 提示）。
- 手动自身居中：默认关闭；开启后可用手动热键或托盘把本工具的设置窗口也居中，自动居中与点选器始终不移动自身。
- 外观：跟随系统浅色/深色和强调色的 Fluent 卡片界面；高对比度回退到系统颜色。

当前版本为 `1.3.1`，发布说明见 [GitHub Releases](https://github.com/cjy-Toothless/window-center/releases/tag/v1.3.1)，完整版本历史见 [更新日志](CHANGELOG.md)。当前版本已在 Windows 11 专业版 Build 26300、150% 缩放的单个显示器上实机验证。

## 下载与快速开始

前往 [GitHub Releases](https://github.com/cjy-Toothless/window-center/releases/latest) 下载。`v1.3.1` 提供两个版本，功能相同，均为 Windows x64 单文件程序：

| 版本 | 下载 | 体积 | 运行要求 |
|---|---|---:|---|
| 自包含版（推荐） | [WindowCenter-1.3.1-win-x64-self-contained.exe](https://github.com/cjy-Toothless/window-center/releases/download/v1.3.1/WindowCenter-1.3.1-win-x64-self-contained.exe) | 103.13 MiB | Windows x64，无需另装 .NET |
| 精简依赖版 | [WindowCenter-1.3.1-win-x64-framework-dependent.exe](https://github.com/cjy-Toothless/window-center/releases/download/v1.3.1/WindowCenter-1.3.1-win-x64-framework-dependent.exe) | 0.59 MiB | Windows x64，需要 [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/download/dotnet/10.0) |

每个发布文件的 SHA-256 记录在同页的 [SHA256SUMS.txt](https://github.com/cjy-Toothless/window-center/releases/download/v1.3.1/SHA256SUMS.txt)；MIT 许可证随发布附件提供，也在本仓库的 [LICENSE](LICENSE) 中。下载后可直接运行，不显示主窗口，只在任务栏通知区域出现图标：

```powershell
# 启动后常驻托盘（也可换成精简依赖版的文件名）
.\WindowCenter-1.3.1-win-x64-self-contained.exe

# 启动并直接打开设置窗口
.\WindowCenter-1.3.1-win-x64-self-contained.exe --settings

# 可选：核对下载文件与发布页 SHA256SUMS.txt 中的哈希是否一致
(Get-FileHash .\WindowCenter-1.3.1-win-x64-self-contained.exe -Algorithm SHA256).Hash
```

程序未做数字签名，首次运行可能出现 SmartScreen 提示；请只运行你信任来源的构建产物。两个版本的功能与设置文件格式一致，可从源码自行构建，命令见[从源码构建与发布](#从源码构建与发布)。

## 使用

- 按 `Ctrl+Alt+C` 居中当前前台窗口；已居中时不重复写入位置。默认不移动本工具设置窗口，可在设置中开启“手动居中自身窗口”。
- 左键单击托盘图标打开设置；右键菜单提供“居中当前窗口”“自动居中”“设置…”和“退出”。
- 在设置的“快捷键”框内点击后直接按新组合键，必须包含 `Ctrl` 或 `Alt`，可加 `Shift` 和一个普通键（`A-Z`、`0-9`、`F1-F24`）。按 `Esc` 取消；冲突时保留旧热键并内联说明；“恢复默认”回到 `Ctrl+Alt+C`。
- 打开“自动居中”后，它只处理此后新出现或从隐藏变为可见的窗口，不追溯移动已有窗口。窗口需稳定约 120 ms；从出现起约 800 ms 内未能稳定则跳过。最小化/最大化还原、切换虚拟桌面不会重新触发。
- 自动模式开启期间，重新显示的窗口会按真正执行时的鼠标所在屏幕再居中一次；之后你手动挪走或缩小它，工具不会追着改回去。
- 任务栏通知区域里的图标右键菜单和托盘浮层默认不参与居中，无需加入排除名单：包括网络、音量、电池等系统菜单，以及 QQ、DeepSeek Harness、Clash Verge、Steam、OneDrive、搜狗输入法等应用的托盘菜单。只忽略贴在通知区域弹出的瞬态窗口，不排除对应应用，所以同一应用的主窗口仍会正常居中；手动与自动规则一致。
- 在“排除的应用”中输入程序名或完整路径，例如 `Taskmgr.exe`，点击“添加”或按 Enter；重复项和通配符会被拒绝。排除名单同时阻止自动和手动居中。
- 也可以点“排除的应用”右上角的“从屏幕选择”：设置窗口会隐藏并进入点选态（整屏轻微变暗、鼠标变成准星），移动鼠标时顶部提示会显示将要加入的进程名并用强调色描边标出目标窗口；左键点击确认加入，右键或 `Esc` 取消。这一次点击由拾取器消费，不会传给目标窗口。桌面、任务栏等系统界面、读不到程序名的窗口（通常是管理员权限窗口）和已在名单中的程序只提示、不写入。排除按进程映像名生效，同一程序的所有窗口都会受影响；若多个应用共用同一宿主进程，它们会被一起排除。
- “以管理员身份运行”默认关闭。开启时程序保存偏好并立即请求以管理员身份重新启动（设置窗口会重新打开）；下次启动时也会自动请求提升。已经以管理员运行时关闭该开关只影响下次启动，当前进程不会降权。标准账户无法使用该选项（开关禁用）。与“登录 Windows 时启动”同时开启时，登录后同样会触发提升请求；默认 UAC 策略下会看到 UAC 提示，策略不同可能静默提升或被拒绝；被拒绝时按普通权限继续运行并提示。管理员令牌只用于本程序自身，不改变对更高权限（例如系统进程）窗口的限制。
- “手动居中自身窗口”默认关闭。关闭时，热键和托盘的手动入口都会跳过本工具设置窗口并提示“目标窗口属于本工具自身。”；开启后，只有手动触发的热键或托盘“居中当前窗口”可以居中设置窗口，设置随保存即时生效并跨重启保留。自动居中仍不会移动本工具，点选遮罩、描边、提示面板等其他自身窗口也始终跳过；本工具仍在排除名单中时同样不会居中。
- “登录 Windows 时启动”默认关闭；开启后只写入当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，取消后删除该启动值，不需要管理员权限。
- 退出请使用托盘菜单“退出”，不要只关闭设置窗口；关闭设置后程序仍在托盘运行。

### 居中规则

- 每个轴独立：某轴窗口不大于工作区时居中，允许 1 个物理像素的整数取整差；某轴大于工作区时保留尺寸，把可见前缘对齐工作区前缘，让标题栏和左侧仍可操作。
- 只用 DWM 可见边框计算视觉位置，通过 `SetWindowPos` 只改位置，不改变大小、Z 顺序、焦点或窗口状态。
- 可见边界在 Windows 10/11 有不可见缩放边框和圆角时以 DWM 扩展边框为准；任务栏在任意一边时使用查询到的工作区。
- 不自动还原最大化或最小化窗口，不自动缩小超大窗口，不把窗口固定为置顶。
- 程序默认以普通权限运行。目标窗口以管理员身份运行时，Windows 的 UIPI 会阻止移动；工具会提示权限原因，可在设置中开启“以管理员身份运行”后再试（见上）。本工具不会在未启用该选项时提权，也不会绕过 UIPI 或访问比自身权限更高的窗口。
- 桌面试图、任务栏、开始菜单、通知、提示气泡等系统表面始终跳过。自动模式额外跳过工具窗口和不可激活窗口。
- 通知区域弹窗按“贴着实时通知区域 + 瞬态弹出样式”识别：瞬态样式包括工具窗口、不可激活，或置顶且不带“强制显示任务栏按钮”与系统菜单标志的临时弹出形态。识别不依赖进程名或窗口类白名单，避免把运行托盘图标的应用主窗口一并跳过。它不属于可选的程序排除项，也不会被“从屏幕选择”当作可排除程序；普通窗口即使摆在通知区域上方，只要不是这类瞬态弹窗，仍可正常居中。
- 自身进程始终退出自动居中；手动热键/托盘默认也跳过自身，仅在开启“手动居中自身窗口”后放行当前的设置窗口句柄，而且仍受排除名单与可见、非最小化、非最大化等通用条件约束。
- 锁屏、睡眠时暂停自动处理，恢复时重建基线；显示布局或工作区改变时取消旧待办并重建基线。相关分支只有代码与单元/静态验证，见“已知边界”。

### 设置、日志与隐私

设置位于 `%LOCALAPPDATA%\WindowCenter\settings.json`，UTF-8 无 BOM，保存时使用同目录临时文件原子替换。损坏或非法配置会先备份为同目录的 `settings.json.invalid-*.bak`，再恢复安全默认值。

诊断日志位于 `%LOCALAPPDATA%\WindowCenter\logs\`，单个文件约 512 KiB、保留少量轮转文件，只包含启动退出、快捷键失败、移动状态等诊断信息，不记录窗口标题、文档名、剪贴板或键盘输入。没有联网、遥测或自动更新。

可选参数 `--data-dir <目录>` 让本次运行的设置与日志改放在指定目录，仅用于便携或隔离诊断；它不写入登录启动项，登录启动仍使用默认数据目录。

卸载：从托盘退出，删除使用的 exe；关闭“登录 Windows 时启动”后删除 `%LOCALAPPDATA%\WindowCenter` 即可。程序没有安装包，也不写系统目录。

## 主题与界面

设置页约 520 个逻辑像素宽，使用自绘的圆角卡片、开关、按钮、快捷键录入器和列表，不依赖第三方 UI 库。它跟随 Windows 的应用浅色/深色、系统强调色、动画和透明效果偏好；通过 WCAG 相对亮度审计调整文字与填充对比度。高对比度调色板使用系统颜色；自定义控件带有 UIA 角色、名称、说明与键盘操作。

点选态使用三个只属于本工具的置顶小窗口（全屏遮罩、窗口描边、顶部提示面板），不安装全局输入钩子、不注入输入，也不读取窗口标题；高对比度下不降低屏幕亮度。

**Mica 说明**：标题栏深色属性、窗口圆角等 DWM 能力已接入，但当前 GDI/WinForms 客户区在本机没有呈现系统设置那种真实 Mica 材质。为避免出现透明穿帮和可读性下降，本版客户区采用不透明实色 Fluent 卡片回退，不声称已实现真实 Mica 材质。要获得真实 Mica 客户区需改用 WinUI/WinAppSDK 和 DirectComposition 渲染路径。

## 本机实测资源

以下为发布产物在 Windows 11、150% 缩放、单显示器（工作区 2560×1528 物理像素）上的实测值，**不是跨机器保证**。每个场景在新的隔离 `LOCALAPPDATA` 下启动，等待 2.5 秒后连续采样 20 秒；“自动开启”场景空闲且无新窗口。

| 版本 | 模式 | 工作集平均 / 末值 (MiB) | 私有内存末值 (MiB) | 单核等效 CPU | 预热启动至就绪 (ms) |
|---|---|---:|---:|---:|---:|
| 自包含 | 自动关 | 50.30 / 50.30 | 11.34 | 0.00% | 184.8 |
| 自包含 | 自动开 | 58.04 / 59.87 | 17.39 | 0.309% | 246.7 |
| 精简依赖 | 自动关 | 48.90 / 48.90 | 10.80 | 0.00% | 196.9 |
| 精简依赖 | 自动开 | 56.71 / 58.52 | 16.96 | 0.232% | 247.7 |

解读与未达项：

- 两个版本四种场景的工作集都低于 80 MiB 预算；自动关闭时没有周期计时器，20 秒内 CPU 时间增量为 0。
- 自动开启相对自动关闭的平均工作集增量约 7.7–7.8 MiB，高于原先设想的约 5 MiB 增量预算；这部分包含事件监视、低频核对及首次 JIT/运行库工作页。
- 自动开启的单核等效空闲 CPU 约 0.23%–0.31%，略高于 0.2% 预算，占整机总 CPU 约 0.007%–0.01%。先前另一次 15 秒采样曾为 0.10%–0.31%，存在 Windows 计时粒度波动；这里如实报告较长的最终采样。
- 自包含首次冷启动受单文件解包和系统扫描影响可能达到数秒；上表是随后预热启动。精简版更小但不是免运行时版本。
- 上表是 1.0.0 的空闲场景测量；1.1.0–1.3.1 未新增空闲计时器或常驻窗口，点选遮罩只在点选期间存在，其瞬时开销未计入空闲资源表。1.3.0 的通知区域识别复用现有窗口快照采集，只增加任务栏/通知区域矩形查询，1.3.1 仅补充瞬态样式字段，均未单独测量其开销。

连续两轮各创建、显示并关闭 1000 个独立的真实 WinForms 顶层窗口（每轮约 42 秒，自动模式始终开启）：

| 采样点 | 工作集 (MiB) | 私有内存 (MiB) | 句柄 | GDI 对象 | USER 对象 |
|---|---:|---:|---:|---:|---:|
| 压测前 | 56.16 | 14.00 | 362 | 14 | 18 |
| 第一轮 1000 窗后 | 72.71 | 28.38 | 365 | 14 | 18 |
| 第二轮 1000 窗后 | 71.72 | 27.53 | 364 | 14 | 18 |

第一轮后工作集与托管堆高水位上升，但第二轮没有继续增长且略有回落；GDI/USER 对象数完全不变，句柄仅增加 2–3 个，日志无警告。结论是本次压力下没有观察到持续泄漏，不把首轮的一次性高水位描述成“完全无内存增长”。

## 已知边界与未验证项

- 当前机器只有一块显示器。多显示器、负坐标、混合 DPI 和跨屏 DPI 补正已有算法测试与代码实现，但真实跨不同 DPI 显示器的补正未实机验证。
- 通知区域弹窗识别在本机实测了 Windows 11 的网络、音量、电池，以及 QQNT 9.9.37、DeepSeek Harness、Clash Verge、Steam、OneDrive、搜狗输入法的托盘菜单；其他 Windows 版本、托盘应用、输入法、顶部/侧边任务栏、自动隐藏和多显示器未逐一实机验证，横竖任务栏的几何判定仅由单元测试覆盖。识别针对锚定通知区域且带工具窗口、不可激活或置顶无应用窗口/系统菜单样式的瞬态窗口；普通主窗口不会被当作此类弹窗，但极少数置顶、无系统菜单且无任务栏按钮的自绘普通窗口若恰好摆在通知区域上方，也可能被一并跳过。
- Windows 10、远程桌面、关闭透明效果或非合成环境、真实系统高对比度模式、真实强调色/动画偏好切换没有在最终宿主上逐一实机验证；调色板对比度和浅/深主题切换由预览宿主自检覆盖。
- 真实锁屏/解锁、睡眠/恢复、分辨率或工作区切换路径未实际触发验证。
- 受 UIPI 保护的提权目标无法在普通权限下实测成功或拒绝后的真实 UI 流程；代码按 Win32 错误 5 给出权限提示。
- 管理员模式在本机（UAC 策略 `ConsentPromptBehaviorAdmin=0`，静默提升）实测通过：开关触发重启、启动时自动提升、单实例、令牌/日志/隔离设置均核对。标准账户、会弹出 UAC 的默认策略、用户取消提升后的回退分支、登录时的提升，以及以管理员运行时通过普通权限自动化读取设置窗口（本机 CUA 只允许截屏）未实机验证。
- 点选态的描边按窗口矩形与 DWM 可见边框绘制，不跟随异形窗口轮廓；在拾取层之上的其它置顶窗口会先收到点击，此时可改用输入框。真实多显示器/混合 DPI 下的点选描边、提示定位与跨屏坐标未实机验证。
- 未实际点按本工具自身托盘图标的物理左键/右键：设置入口通过 `--settings` 启动并完成了真实 UIA 操作，托盘菜单由同一 `ThemeMenuFactory` 的预览和宿主构建覆盖；全局热键、设置保存、真实目标窗口移动均已实机验证。其他应用的托盘图标右键菜单已用真实输入实机验证。
- 真实 Mica 客户区未实现，见上文说明。

## 从源码构建与发布

需要 Windows x64 和 .NET SDK 10.0（开发时使用 10.0.405）。以下命令均在仓库根目录的 PowerShell 中执行，并且已随本次发布实跑。

```powershell
dotnet restore WindowCenter.sln
dotnet build WindowCenter.sln -c Release --nologo --verbosity minimal
dotnet test tests/WindowCenter.Tests/WindowCenter.Tests.csproj -c Release --no-build --nologo --verbosity minimal
```

Release 构建要求 0 个警告、0 个错误；单元测试要求 424 项全部通过。本地开发构建位于 `src/WindowCenter.App/bin/Release/net10.0-windows/WindowCenter.exe`。真实窗口探针需要交互式 Windows 桌面，运行方式见 [Agents.md](Agents.md)；公开仓库的 [CI](.github/workflows/ci.yml) 在 `windows-latest` 上执行 Release 构建和单元测试。

发布两个单文件版本到本地 `dist/win-x64/`（该目录被 Git 忽略）：

```powershell
dotnet publish src/WindowCenter.App/WindowCenter.App.csproj -c Release -r win-x64 --self-contained true --nologo --verbosity minimal -p:PublishSingleFile=true -p:PublishTrimmed=false -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o dist/win-x64/self-contained
dotnet publish src/WindowCenter.App/WindowCenter.App.csproj -c Release -r win-x64 --self-contained false --nologo --verbosity minimal -p:PublishSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o dist/win-x64/framework-dependent
```

自包含版约 103.13 MiB，精简依赖版约 0.59 MiB。GitHub Release 附件在本地发布物基础上加版本号重命名，并附带 SHA-256 校验文件和 MIT 许可证。源码结构、编码约定、验证标准与排障注意见 [Agents.md](Agents.md)。

## 参与贡献

欢迎通过 GitHub Issue 反馈问题、通过 Pull Request 改进代码或文档。提交前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)；请勿在 Issue 或日志中公开凭证、文档内容或其他敏感信息。

## 许可证

本项目以 [MIT 许可证](LICENSE) 开源，Copyright © 2026 cjy-Toothless。你可以使用、复制、修改、合并、发布、分发、再许可和销售本软件，但需保留版权与许可声明。软件按“现状”提供，不含任何担保。使用的 .NET 运行时和自带 WinForms 组件遵循其各自许可。
