# 参与贡献

感谢你愿意改进 WindowCenter。无论是问题反馈、文档修正还是代码贡献，都建议先阅读本页和 [Agents.md](Agents.md)。

## 反馈问题

- 通过仓库的 GitHub Issues 提交问题；先搜索已有 Issue，避免重复。
- 描述 Windows 版本、显示器数量与缩放、任务栏位置（底部、顶部或侧边、是否自动隐藏）以及可稳定复现的步骤。
- 说明使用的 WindowCenter 版本（发布文件属性中的文件版本）和目标程序名称；只在必要时附截图，并遮挡个人内容。
- 请勿上传管理员令牌、凭据、私人文档或窗口标题；本项目的诊断日志仅记录启动退出、快捷键失败与移动状态，不记录窗口标题、文档名或键盘输入。

## 开发与测试

需要 Windows x64、PowerShell 7 与 .NET SDK 10.0（开发时使用 10.0.405）。在仓库根目录执行：

```powershell
dotnet restore WindowCenter.sln
dotnet build WindowCenter.sln -c Release --nologo --verbosity minimal
dotnet test tests/WindowCenter.Tests/WindowCenter.Tests.csproj -c Release --no-build --nologo --verbosity minimal
```

Release 构建要求 0 个警告、0 个错误；单元测试要求 424 项通过。GitHub Actions 在 `windows-latest` 上执行同样的构建与测试。真实跨进程窗口探针需要交互式 Windows 桌面，适合在本地按 [Agents.md](Agents.md) 的验证标准执行。发布命令见 [README.md](README.md#从源码构建与发布)。

## 修改原则

- 保持改动聚焦，并为行为变化补充对应回归测试；修复缺陷时说明旧行为及根因。
- 遵循项目现有的 Win32、UI 线程、错误处理、原子设置提交与隐私边界；不要安装服务、驱动或全局输入钩子，不要注入其他进程、加入遥测或自动更新。
- 托盘弹窗按实时通知区域锚定和瞬态样式识别，不要改成具体进程名或窗口类白名单。
- 源码与文档使用 UTF-8 无 BOM 和 LF；`.gitignore` 已排除 `bin/`、`obj/`、`dist/` 与本地缓存，不要提交构建产物或凭据。

## 提交 Pull Request

- 从最新 `main` 创建主题分支，说明“改了什么、为什么、如何验证”，附实际执行的测试命令与结果。
- 确认 `git diff --check` 通过、工作树只包含预期文件，且未降低既有测试或验证范围。
- 提交 Pull Request 即表示你同意以本项目的 [MIT 许可证](LICENSE) 提供所贡献内容，并确认有权这样做。
