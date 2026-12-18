# 从源码构建 ModelDock

[返回首页](../README.md)　·　[使用手册](../使用说明.md)

## 本地构建

使用 **Windows x64 和 PowerShell 7**，在仓库根目录执行命令。项目使用 C#、.NET 10 和 WPF，托盘图标使用 Windows Forms。

```powershell
# 编译 Release
pwsh -NoProfile -File .\源码\构建.ps1

# 生成含桌面运行时的便携目录
pwsh -NoProfile -File .\源码\构建.ps1 -Publish -WithRuntime

# 启动便携版
.\构建\便携版\ModelDock.exe
```

[构建脚本](../源码/构建.ps1) 优先使用 `构建\dotnet\dotnet.exe`。首次构建会按 [SDK 清单](../源码/SDK.json) 从 Microsoft 下载 Windows x64 SDK，核验 SHA-512 后解压。SDK、临时文件、NuGet 缓存和构建输出都放在项目的 `构建` 目录中。脚本设置的环境变量只在对应 PowerShell 进程及子进程内生效。

**离线准备**　可将与清单匹配的 SDK 压缩包预先放到 `构建\sdk.zip`，再执行同一命令。若提示校验失败，核对文件版本、长度和摘要后再试。

## 离线回归

先完成一次本地构建，准备好项目 SDK。两组测试会在 Windows 桌面会话中运行 WPF 控件，不需要安装推理引擎或下载模型。

```powershell
pwsh -NoProfile -File .\测试\模型库\运行测试.ps1
pwsh -NoProfile -File .\测试\对话\离线验收.ps1
```

| 测试 | 主要覆盖 | 输出位置 |
| --- | --- | --- |
| [模型库](../测试/模型库) | 示例权重扫描、分卷与附件、模拟下载、断点恢复、队列持久化和界面布局 | `构建\测试-模型库` |
| [对话](../测试/对话) | 本机模拟服务、流式响应、文件解析、聊天界面和性能对比布局 | `构建\测试-对话` |

查看每条命令的退出码，成功时为 `0`。模型库测试可额外传入 `-Network` 访问在线服务。默认离线测试无法验证真实 GPU 兼容性、在线仓库可用性或模型吞吐量。

## 源码导览

| 入口 | 职责 |
| --- | --- |
| [Program.cs](../源码/Program.cs) · [Shell.xaml.cs](../源码/Shell.xaml.cs) | 启动、配置恢复、窗口导航、运行状态和模型切换 |
| [Contracts.cs](../源码/Contracts.cs) | 默认目录、模型包、引擎、运行方案和监控快照 |
| [Library](../源码/Library) | 模型索引、在线搜索、分卷识别与下载校验 |
| [Engines](../源码/Engines) | 引擎检测、安装、启动参数、进程管理和计量 |
| [Workloads](../源码/Workloads) | 内置对话、附件、Markdown 和性能对比 |
| [Voice](../源码/Voice) · [Usage](../源码/Usage) | 麦克风与语音转写、用量记录和报表 |
| [Theme.xaml](../源码/Theme.xaml) · [MenuTheme.xaml](../源码/MenuTheme.xaml) | 共享控件和菜单样式 |

## 生成分发包

在干净的工作目录运行 [发布脚本](../源码/发布.ps1)。它会核对项目版本号，遇到已有同版本目录时停止，避免覆盖旧文件。

```powershell
pwsh -NoProfile -File .\源码\发布.ps1
```

脚本在 `发布版本\V<版本号>` 生成完整包、升级包、使用说明和 SHA-256 校验清单。完整包包含桌面运行时，升级包要求目标目录已有匹配运行时。

分发前请检查压缩包，只包含程序和所需运行时。单独保管本机配置、聊天附件、下载缓存、日志和测速明细。请遵守各依赖项的许可要求。
