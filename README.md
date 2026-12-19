<p align="center">
  <img src="docs/images/modeldock.png" width="76" alt="ModelDock 波形图标">
</p>

<h1 align="center">ModelDock</h1>

<p align="center">
  <strong>Windows 本地大模型管理器</strong><br>
  从导入第一份模型，到同时处理多路请求，一个窗口就能看清运行状态。
</p>

<p align="center">
  <img alt="版本 1.6.4" src="https://img.shields.io/badge/ModelDock-1.6.4-087767">
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-2563A6">
  <img alt=".NET 10 · WPF" src="https://img.shields.io/badge/.NET_10-WPF-6851A3">
</p>

<p align="center">
  <a href="https://github.com/66789x/ModelDock/releases/download/v1.6.4/ModelDock-1.6.4-win-x64.zip"><img src="docs/images/download-windows.svg" width="308" alt="下载 Windows x64 完整包"></a><br>
  <sub>v1.6.4　·　解压即用，自带 .NET 运行时</sub>
</p>

<p align="center">
  <a href="https://github.com/66789x/ModelDock/releases/tag/v1.6.4">版本介绍与升级包</a> ・
  <a href="#快速开始">快速开始</a> ・
  <a href="#引擎与模型">引擎与模型</a> ・
  <a href="使用说明.md">使用手册</a> ・
  <a href="docs/development.md">构建与测试</a>
</p>

![运行模型页，展示近 24 小时的生成速度、各路请求进度和运行配置](docs/images/dashboard.png)

<p align="center"><sub>运行页来自 1.6.4，其余配图为 1.6.0 示例。对话、硬件读数、速度和用量均为演示数据，实际性能取决于设备、模型与引擎。</sub></p>

## 快速开始

**1.6.4**　运行页直接显示每路上下文和对话输出上限。128K 自动配 32K，256K 自动配 64K，可以手动调整。跟随 CC Switch 时保留本地备用长度。图片理解和思考强度会按模型与引擎显示可用选项。绿色版启动时自动补建桌面快捷方式。

**首次使用**　[下载 Windows x64 完整包](https://github.com/66789x/ModelDock/releases/download/v1.6.4/ModelDock-1.6.4-win-x64.zip)，全部解压到可写目录。保留 `ModelDock.exe` 和同级的 `程序` 文件夹，双击 `ModelDock.exe` 启动。

**已有便携版**　先从托盘菜单选择「直接退出」，备份 `数据` 文件夹，下载 [升级包](https://github.com/66789x/ModelDock/releases/download/v1.6.4/ModelDock-1.6.4-win-x64-update.zip)，再按 [升级说明](https://github.com/66789x/ModelDock/releases/tag/v1.6.4) 覆盖程序文件。

> 完整包自带 .NET 运行时。模型权重、推理引擎和显卡驱动需要另外准备。GitHub 自动生成的 Source code 压缩包供开发者使用。

<details>
<summary>开发者选项 · 从源码构建</summary>

准备 Windows x64、Git 和 PowerShell 7。在可写目录中打开 PowerShell，执行以下命令。

```powershell
git clone https://github.com/66789x/ModelDock.git
cd ModelDock
pwsh -NoProfile -File .\源码\构建.ps1 -Publish -WithRuntime
.\构建\便携版\ModelDock.exe
```

首次构建会下载并校验项目专用的 .NET 10 SDK，保存在 `构建` 目录。详见[构建与测试](docs/development.md)。

</details>

### 第一次运行模型

1. **添加模型**　打开「模型仓库」，点「添加目录」扫描已有模型，或点「导入文件」选择单个模型。没有模型时可以使用「在线搜索」。
2. **选择引擎**　在「引擎管理」安装匹配的版本。已有引擎可在「本机版本」中更改目录，保留现有文件。
3. **开始对话**　在「运行模型」选择模型包和引擎，点「开始运行」。看到「已就绪」后点「打开对话」。

> 已有支持自定义 API 地址的客户端？在运行页底部复制 **本机 API** 和 **模型 ID**。默认端口下的基础地址为 `http://127.0.0.1:8080/v1`，模型 ID 以界面为准。

## 日常使用

| 模型对话 | 用量报表 |
| :--- | :--- |
| [![对话示例，包含文件夹结构和代码复制按钮](docs/images/chat.png)](docs/images/chat.png) | [![近 24 小时的输入、生成、缓存命中率与模型明细](docs/images/usage.png)](docs/images/usage.png) |
| 拖入文件或粘贴截图，按需使用本地 Whisper 语音输入。 | 按时段查看输入、生成和缓存命中率，导出 CSV 明细。 |

- **保存常用配置**　把模型、引擎版本、并发和上下文存为方案。点 ☆ 收藏后，可以直接从托盘切换。
- **检查运行瓶颈**　查看各路请求的首个 token 耗时、上下文占用和生成速度。在「性能对比」里比较两次测试。
- **释放显存**　默认空闲 4 小时后卸载模型。排队中、正在生成或无法确认空闲时，管理器会继续等待。

<details>
<summary><strong>托盘和悬浮监控怎么用？</strong></summary>

右键单击托盘图标，可以查看速度、复制接口地址或打开用量报表。点击主窗口右上角的「悬浮监控」可以在其他应用上方查看运行状态。

<img src="docs/images/tray.png" width="252" alt="托盘菜单，包含运行方案、复制 API 地址和停止模型等操作">

关闭窗口默认缩到托盘。如需结束程序，在托盘菜单中选择「直接退出」。

</details>

## 引擎与模型

| 推理引擎 | 模型格式 | 选择时注意 |
| :--- | :--- | :--- |
| [llama.cpp](https://github.com/ggml-org/llama.cpp) | GGUF | 按设备选择 CPU、CUDA 或 Vulkan。看图还需匹配的视觉组件。 |
| [Basalt](https://github.com/jesdga95/basalt) | Basalt 原生包 | 核对显卡、驱动和模型组件。动态视觉、推测解码取决于具体版本。 |
| [Strata](https://github.com/Niko1221/Strata) | Qwen4-35B-A3B q4-lite 专用包 | 确认分词器和配套文件齐全，首次准备缓存需要额外磁盘空间。 |
| [GUFO](https://github.com/gufo-org/gufo) | 支持的 GGUF 模型 | 适用于兼容的 AMD Strix Halo 设备，需同时核对模型系列和量化格式。 |

长任务建议从 **单路 128K 或 256K** 开始，并核对模型原生长度与内存余量。输出上限含思考和正文，外部 Agent 的请求上限由客户端配置。详见[运行方案](使用说明.md#运行方案)。

## 数据与隐私

模型服务仅监听本机回环地址。聊天正文保留在当前会话内存中，用量报表保存模型名称、引擎和计数。速度曲线在本机单独记录采样时间、速度和均速标记，按小时滚动保留约 26 小时。在线搜索、下载、检查更新会访问相应服务。可选的云端语音转写会在确认后上传本次录音。

提交问题前，请检查日志、截图和导出的测速记录，移除个人路径、密钥及私有仓库信息。模型和引擎的使用条件请参阅各自的许可。

## 开源许可

本项目的原创代码与文档采用 [零条款 BSD 许可（0BSD）](LICENSE)。任何人都可以免费或收费使用、复制、修改和分发，包括商用和闭源集成，无需署名。软件按原样提供，不附带担保。

便携包内的 .NET 运行时及其他第三方组件遵循各自的许可。相关声明见 `程序\运行时` 目录。

---

[完整使用手册](使用说明.md)　·　[源码结构与离线测试](docs/development.md)　·　[反馈问题](https://github.com/66789x/ModelDock/issues)
