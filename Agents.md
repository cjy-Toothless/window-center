# WindowCenter

维护 Windows 托盘窗口居中工具并保持手动热键（含可选的设置窗口自身居中）、自动居中、默认忽略通知区域托盘弹窗、屏幕点选排除、可选管理员启动、Fluent 设置界面和双版本发布可构建、可验证。

## 目录地图

- 从 `src/WindowCenter.Core/` 阅读纯逻辑：居中几何、窗口资格、通知区域弹窗识别（`NotificationAreaPopupDetector.cs`）、排除名单、自动状态机、快捷键和设置存储。
- 从 `src/WindowCenter.Core/` 的 `WindowPickPolicy.cs`、`ElevationPolicy.cs`、`ElevationLaunchArguments.cs` 阅读点选判定、管理员启动判定与重启参数构造。
- 从 `src/WindowCenter.App/Program.cs`、`TrayApplicationContext.cs` 阅读托盘宿主、设置事务、消息循环延迟初始化和退出清理。
- 从 `src/WindowCenter.App/Native/`、`Services/`、`Infrastructure/` 阅读 Win32 适配、放置核验、事件协调、热键、启动项、单实例、`ProcessElevation.cs`（令牌查询与 runas 重启）、`LaunchOptions.cs` 和日志。
- 从 `src/WindowCenter.App/UI/` 阅读主题、自绘控件、设置窗体、`WindowPicker.cs`（点选三窗口）和菜单工厂；资源在 `Assets/`。
- 从 `tests/WindowCenter.Tests/` 阅读 xUnit 测试；从 `tests/WindowCenter.Probe/` 运行真实跨进程窗口探针。
- 从 `dist/win-x64/` 取发布物，从 `docs/` 取实机截图，从 `README.md`、`CONTRIBUTING.md`、`CHANGELOG.md`、`LICENSE` 和 `.github/workflows/ci.yml` 阅读用户说明、贡献指南、版本历史、MIT 许可与公开 CI。

## 命令

- 运行 `dotnet restore WindowCenter.sln` 还原依赖。
- 在项目根运行 `dotnet build WindowCenter.sln -c Release --nologo --verbosity minimal` 构建全套项目，产物在各自 `bin/Release/`。
- 运行 `dotnet test tests/WindowCenter.Tests/WindowCenter.Tests.csproj -c Release --no-build --nologo --verbosity minimal`，要求退出码 0、424 项通过。
- 启动 `.\dist\win-x64\self-contained\WindowCenter.exe` 或 `.\dist\win-x64\framework-dependent\WindowCenter.exe`；附加 `--settings` 可直接打开设置。
- 运行 `dotnet publish src/WindowCenter.App/WindowCenter.App.csproj -c Release -r win-x64 --self-contained true --nologo --verbosity minimal -p:PublishSingleFile=true -p:PublishTrimmed=false -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o dist/win-x64/self-contained` 发布自包含版。
- 运行 `dotnet publish src/WindowCenter.App/WindowCenter.App.csproj -c Release -r win-x64 --self-contained false --nologo --verbosity minimal -p:PublishSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o dist/win-x64/framework-dependent` 发布精简依赖版。
- 运行 `.\tests\WindowCenter.Probe\bin\Release\net10.0-windows\WindowCenter.Probe.exe placement --out DataCache\window-center-probe\placement.json`、同程序的 `auto` 与 `oversized` 子命令验收真实窗口；要求各项 `passed=true`、退出码 0。
- 更新发布前运行 `.\tests\WindowCenter.Probe\bin\Release\net10.0-windows\WindowCenter.Probe.exe inspect --spawn` 自检探针环境。
- 运行同探针的 `elevation` 核对令牌状态与重启参数构造；`input --click left|right --x <物理x> --y <物理y>` 或 `input --key escape` 发送真实输入；`capture --image <png> --out <json>` 截取物理像素全屏用于自检。
- 运行同探针的 `--target ... --no-activate` 创建不抢前台的测试窗口，供点选 E2E 在拾取器激活后使用；验证普通自动居中时不要带 `--no-activate`，且用普通 `Start-Process` 启动（`-WindowStyle Hidden` 的目标不会被自动引擎当作新窗口处理）。
- 用 `--data-dir <目录> [--settings]` 以隔离设置与日志启动；核对真实 `%LOCALAPPDATA%\WindowCenter\settings.json` 哈希与 HKCU Run 值在测试前后不变。

## 代码约定

- 将窗口调用、WinEvent 钩子和计时器保留在创建它们的 UI 线程；需要异步续体时依赖 WinForms 同步上下文，不加 `ConfigureAwait(false)`。
- 等 `Application.Idle` 首次触发后再在 `TrayApplicationContext.InitializeHost()` 创建服务，保证托盘无主窗体时已安装正确的同步上下文。
- 将 Win32 P/Invoke 与坐标查询集中在 `Native/`，将阻塞风险封装为 `PlacementResult`，不让 UI 与设置窗体直接调用系统存储。
- 让 `SettingsForm` 只通过 `ISettingsHost` 读写；每次改动经 `Apply` 原子提交，任何失败都恢复旧设置并向用户显示内联消息。
- 保持 `WindowNative` 的进程名缓存只缓存仍存在的顶层窗口，并在完整枚举后清理消失句柄；不要把窗口标题或路径加入诊断。
- 使用 UTF-8 无 BOM 和 LF；新增 P/Invoke 用 Unicode 入口及适合 x64 的签名。
- 保持发布为未裁剪单文件；自包含版不要启用单文件压缩或 ReadyToRun，保留实测低工作集的发布参数。
- 让 `WindowPicker` 先用 `PrepareHandle()`/`InitializePosition()` 创建描边与提示面板的句柄，再显示并激活 Catcher；激活后只用 Win32 `ShowWindow(SW_SHOWNOACTIVATE)`/空 Region 控制这两个窗口，绝不调用 WinForms `Show()`/`Hide()`。
- 让 `ShowPicker` 先隐藏调用它的设置窗口，再显示并激活 Catcher；反过来会让 WinForms 立即把前台交给别的窗口，刚激活的 Catcher 随即收到 `Deactivate`。
- 让点下的窗口解析通过 `WindowNative.TryGetWindowUnderPoint(point, maskWindow, ...)` 传入 Catcher 句柄：查询瞬间在遮罩上挖 1×1 区域并调用 `WindowFromPoint`，结束后 `SetWindowRgn(NULL)` 恢复；不要退回只用矩形/Z 序判断（逐像素透明的置顶窗口会误判）。
- 只在用户启用了 `RunAsAdministrator` 且账户为 Limited 管理员令牌时用 `ShellExecuteExW(verb="runas")` 重启自身；子进程带 `--elevated`/`--wait-for-pid`，在创建单实例互斥器前等待父进程退出。标准账户禁用该选项，启动时把偏好归零。
- 用 `Mutex.OpenExisting` 的只读探测在请求提升前发现已有实例（提升实例的互斥器对普通探测返回拒绝访问时按“已存在”处理）。
- 只在 `AllowManualSelfCentering` 为真时向 `PlacementService.CenterAsync(hwnd, allowedManualOwnWindowHandle, token)` 传入当前设置窗体的句柄；`IntPtr.Zero` 和其他句柄一律排除。自动居中路径传零，点选 Catcher/Frame/Hint 不得获得手动自身授权。
- 让 `WindowNative` 在每次完整窗口枚举或单窗查询时读取 `Shell_TrayWnd`/`Shell_SecondaryTrayWnd` 下的 `TrayNotifyWnd` 实时物理矩形，用 `NotificationAreaPopupDetector` 设置 `WindowDescriptor.IsNotificationAreaPopup`；不要在 UI 或服务层重复几何判定。
- 将通知区域弹窗限定为可见、顶层、未 cloaked、具有瞬态样式，且沿任务栏长轴的中心落在通知区域内、短轴与通知区域相交或间隙不超过 24 逻辑像素（按 DPI 向上取整）的窗口；瞬态样式包括 `WS_EX_TOOLWINDOW`、`WS_EX_NOACTIVATE`，或 `WS_EX_TOPMOST` 且不带 `WS_EX_APPWINDOW` 与 `WS_SYSMENU`；不要按进程名整体排除 `explorer.exe`、`OneDrive.exe`、`QQ.exe` 等承载托盘菜单的应用，也不要仅凭窗口类名判定。
- 保持 `WindowEligibilityEvaluator` 在 `ShellSurface` 后、`ExcludedApplication` 及自动专用的 `ToolWindow`/`NoActivate` 之前返回 `NotificationAreaPopup`；自动、手动和手动自身授权都不得放行它，`WindowPickPolicy` 继续把它视为不可选择的系统表面。

## 边界

- 禁止安装服务、驱动、全局输入钩子或向其他进程注入代码。
- 禁止在用户未启用“以管理员身份运行”时自动提权；启用时只能用 `ShellExecuteExW(verb="runas")` 重新启动自身，不得绕过 UIPI、静默写入更高权限或为其他程序提权。
- 禁止还原最大最小化窗口或擅自改变窗口大小。
- 禁止记录窗口标题、文档名、剪贴板、键盘输入或加入联网、遥测、自动更新。
- 禁止在取得确认前删除不属于本轮缓存的文件。
- 禁止把真实 Mica 客户区或未实跑的硬件、权限路径写成已验证。
- 禁止在设置应用失败后仍把内存设置更新为新值；回滚注册表启动项和旧快捷键。
- 禁止用进程名白名单/黑名单或单个右键菜单类名替代通知区域锚定与瞬态样式判定，禁止因此整体排除运行托盘图标的应用。
- 保留 `LICENSE` 的 MIT 版权与许可声明，公开分发二进制时随附该许可证。

## 验证标准

- 执行单元测试命令，确认失败 0、通过 424、退出码 0。
- 执行 Release 整包构建，确认 0 警告、0 错误、退出码 0。
- 执行探针 `placement`、`auto`、`oversized`，确认检查数分别 17、58、17 全部通过且退出码 0。
- 用真实右键打开任务栏通知区域中的网络、音量、电池和已安装托盘应用菜单（包括 QQNT 托盘状态菜单），确认隔离构建把它们标记为 `IsNotificationAreaPopup`、自动/手动资格均为 `NotificationAreaPopup`、`PlacementService.CenterAsync` 返回 `NotEligible` 且 `SetWindowPosAttempts=0`、DWM 可见矩形不变；把普通顶层窗口放在同一通知区域上方仍应自动居中，并用真实 `Ctrl+Alt+C` 确认手动居中设置窗口照常工作。
- 执行探针 `elevation`，确认 5/5 通过且退出码 0；用真实鼠标点击完成点选 E2E：加入、重复只提示不改 JSON、右键/Esc 取消、点任务栏保持点选且不改名单；点选后自动开启时被排除程序的新窗口不移动、非排除对照窗口被居中。
- 用 `--data-dir` 隔离设置复测管理员启动：开关触发父子进程切换且子进程 `elevated=True elevationType=2`、启动时自动提升、单实例提示不再触发提升；真实设置哈希与 HKCU Run 不变。
- 启动两个发布物并核对隔离 `%LOCALAPPDATA%\WindowCenter\logs\window-center.log` 出现“窗口居中已启动”；确认进程可响应。
- 实测自动模式，确认真实跨进程窗口的 DWM 可见矩形偏差 ≤1px、尺寸不变，并确认日志无警告。
- 用真实 Ctrl+Alt+C 验证“手动居中自身窗口”：关闭时先手动移到偏心位置的设置窗口不移动且日志为 `NotEligible`；开启后同一窗口经 `DwmGetWindowAttribute` 核验可见矩形偏差 `(0,0)`；再次关闭恢复不移动；开启状态下重启后开关仍为 true 且再次居中成功；点选遮罩为前台时即使开启也不移动，取消点选后设置窗恢复。
- 操作设置 UIA 开关、排除项、快捷键、启动项并检查设置 JSON；临时 HKCU Run 值在测试后必须不存在。
- 核对 `git status`、源码编码、发布体积和进程列表，清理 `DataCache` 中本轮临时文件。
- 发布 GitHub Release 时，从公开标签对应提交构建两个单文件版本，以含版本号的文件名上传，并核对 Release 附件的 SHA-256 与本地 `SHA256SUMS.txt` 一致。

## 已知坑

- 在 `Application.Run` 前直接 `new` 服务会让自动居中续体在线程池恢复并报“当前不在 UI 线程上，不能执行窗口调用”；必须使用延迟初始化版本。
- 在 PowerShell 或非 DPI 感知进程里调用 `SetWindowPos` 会被系统缩放坐标；用 Probe 的独立 DWM/PInvoke 读数或 PerMonitorV2 应用测试，别把缩放误判成产品偏移。
- 用 `Start-Process` 启动控制台探针会另开 Windows Terminal，而自动模式会把它当普通新窗口处理并可能记录无害失败；探针验收用 `-NoNewWindow` 或独立预期。
- 自包含单文件启用压缩或 ReadyToRun 的试验版工作集更高或启动不稳定；最终采用未压缩、未 ReadyToRun 的自包含单文件。
- 精简版发布设置 `EnableCompressionInSingleFile=true` 会报 `NETSDK1176`，框架依赖发布不要启用该压缩属性。
- WinForms 的 `Control.AccessibleName`/`AccessibleDescription` 不是 virtual，不要 override 它们；通过属性赋值和无障碍对象实现。
- GDI WinForms 请求 DWM Mica 属性成功不代表真实材质出现；本机探测到客户区不呈现 Mica，因此保留实色回退并如实说明。
- 在 WinForms 中，向已激活的 Catcher 显示一个 `ShowWithoutActivation` 的置顶 Form（或首次 `Show()` 时才创建它的句柄）会触发 Catcher 的 `Deactivate`；点选器改为预创建句柄并用 `ShowWindow(SW_SHOWNOACTIVATE)` 显示 Frame/Hint，Frame 隐藏时用空 Region 而不是 `Hide()`。
- `WindowFromPoint` 会跳过逐像素透明或带 Region 的置顶分层窗口（如 NVIDIA Overlay），而单纯按 Z 序+矩形枚举会把它们误判为可点窗口；必须先对遮罩做 1 像素窗形挖孔再调用 `WindowFromPoint`。
- 测试 `--target` 用 `Start-Process -WindowStyle Hidden` 启动时，窗口显示不会触发自动引擎的新窗口路径；验证自动居中改用普通启动。点选 E2E 中目标创建后不要再用 CUA 激活别的窗口，否则 DSH 等窗口会盖住目标，Windows 的 Z 序会改变。
- 以管理员运行时，普通权限的 CUA 对该设置窗口只允许截图（`PERMISSION_DENIED`）；验证令牌、日志和隔离设置文件，不要依赖 UIA。
- CUA 的窗口级按键不会发送系统全局热键；验证真实注册热键用独立进程调用 `user32!keybd_event` 或 `SendInput` 按 Ctrl、Alt、C 的按下/抬起，并先激活设置窗口或确认 `GetForegroundWindow` 为该窗体。
- “手动居中自身窗口”的授权必须绑定设置窗体的具体 HWND；不要以 `IsOwnProcess` 整体放行，否则点选器全屏 Catcher 也会被手动热键移动。`AllowManualSelfCentering` 为设置偏好字段，`WindowCenterSettings.CurrentVersion`（JSON schema version）仍为 1。
- PowerShell 是 DPI 不感知进程，`GetWindowRect` 等返回逻辑像素；物理像素坐标一律以 PerMonitorV2 探针或先调用 `SetProcessDpiAwarenessContext` 的进程输出为准。
- 托盘右键弹窗没有统一类名或进程：Windows 11 网络/音量/电池是 `explorer.exe` 的 `Xaml_WindowedPopupClass`，应用可能是 `#32768`、Chromium/Electron 菜单窗口、`SDL_app`、`OneDriveReactNativeWin32WindowClass`、输入法自绘窗口等；必须按通知区域锚定与瞬态样式识别，测试数据见 `NotificationAreaPopupTests.cs`。
- QQNT 托盘状态菜单会复用普通 `Chrome_WidgetWin_1` 窗口，显示后先贴到托盘并加 `WS_EX_TOPMOST`，既无 `WS_EX_TOOLWINDOW` 也无 `WS_EX_NOACTIVATE`，还去掉了 `WS_SYSMENU`；不要按进程名或类名补丁处理，应使用置顶且无 `WS_EX_APPWINDOW`/`WS_SYSMENU` 的瞬态样式规则。它可能先在被旧版移到的屏幕中心短暂可见再自行锚定，自动引擎必须在该窗口锚定变更为弹窗后取消原待办，避免按旧坐标移动。
- 任务栏弹窗 `TrayNotifyWnd` 是 `Shell_TrayWnd` 的子窗口，不是顶层窗口；`DwmGetWindowAttribute` 读取它会返回无效句柄，需在其上只用按 PerMonitorV2 取得的 `GetWindowRect`，次级任务栏可能还需枚举后代。
- 传统托盘弹窗多同时带工具窗口或不可激活样式，旧自动策略会跳过；但 QQNT 的 Electron 菜单两样都没有，旧 1.3.0 自动引擎实测将其移到了屏幕中心。回归时必须经真实自动引擎或 `PlacementService.CenterAsync`/手动资格确认返回 `NotificationAreaPopup`，不能只凭“自动模式没移动”宣称规则生效。
- 菜单打开时发送真实 `Ctrl+Alt+C` 中的修饰键可能先让菜单关闭或把前台还给主窗口；验证托盘弹窗本身用其稳定 HWND 调用 `PlacementService`/资格判定，验证真实热键则用会保持前台且能接收组合键的普通窗口或设置窗口。
