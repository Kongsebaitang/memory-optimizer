---
AIGC:
    Label: "1"
    ContentProducer: 001191440300708461136T1XGW3
    ProduceID: 0f81728a84d12e3e8ff896a2fb7baa6f_3023fa0efb9011f1a15652540072b1e8
    ReservedCode1: +O+9Hmc8KshbXKswaz1mihkxNkTS3lZW6lSktTj0ZF21w7qaJl/M/72WCML3qJcAlEr4BbTB7XEHzxU2X2pHoVsMKK9O66MLOV+3FCrcIAn98tQwf5Yv9tvORHEeboVVFGnQ+TWqQuUvOvcbReD7AyWEy/K0qY4iJfUqbFmGEeLV0QEVWB8Q0cG1E0Q=
    ContentPropagator: 001191440300708461136T1XGW3
    PropagateID: 0f81728a84d12e3e8ff896a2fb7baa6f_3023fa0efb9011f1a15652540072b1e8
    ReservedCode2: +O+9Hmc8KshbXKswaz1mihkxNkTS3lZW6lSktTj0ZF21w7qaJl/M/72WCML3qJcAlEr4BbTB7XEHzxU2X2pHoVsMKK9O66MLOV+3FCrcIAn98tQwf5Yv9tvORHEeboVVFGnQ+TWqQuUvOvcbReD7AyWEy/K0qY4iJfUqbFmGEeLV0QEVWB8Q0cG1E0Q=
---



﻿---
AIGC:
    Label: "1"
    ContentProducer: 001191440300708461136T1XGW3
    ProduceID: 0f81728a84d12e3e8ff896a2fb7baa6f_c4f6907af91c11f1b4df52540072b1e8
    ReservedCode1: RoW6qkeC0t1Is7mREgaQtEmUl0jFPn16fbE7ALHI5vubO/9mOOf+dpYO5QjlmxJuKsbhu1AeTDoyb3cimSb2KxhXndmUyN6Mn/G9pHyu/5KjmT1+0caW+zA7v9jS0Pvwniw26z1cUCtwAI7HM/g9xZW7DqwR9h+aLlv4N8i16+Yr1KVeYx67yqs0KPw=
    ContentPropagator: 001191440300708461136T1XGW3
    PropagateID: 0f81728a84d12e3e8ff896a2fb7baa6f_c4f6907af91c11f1b4df52540072b1e8
    ReservedCode2: RoW6qkeC0t1Is7mREgaQtEmUl0jFPn16fbE7ALHI5vubO/9mOOf+dpYO5QjlmxJuKsbhu1AeTDoyb3cimSb2KxhXndmUyN6Mn/G9pHyu/5KjmT1+0caW+zA7v9jS0Pvwniw26z1cUCtwAI7HM/g9xZW7DqwR9h+aLlv4N8i16+Yr1KVeYx67yqs0KPw=
---


<p align="center"><img src="icon.png" width="140" alt="Memory Optimizer"></p>

# 内存优化 v3.0（单文件免安装 · 7 项 · HTML/WebView2 界面）

一个免安装的 Windows 内存优化小工具，围绕系统级内存管理接口实现 7 项优化。界面为 HTML + WebView2 承载（"朱砂账本"风格），优化引擎为原生 .NET Framework 实现。

**v3.0 起为单文件版本**：WebView2 的 3 个依赖组件已内嵌进 exe，下载一个 `MemoryOptimizer.exe` 即可直接运行，不再需要单独分发 DLL。

## 下载

直接下载单文件版：[MemoryOptimizer.exe](https://github.com/Kongsebaitang/memory-optimizer/releases/download/v3.0/MemoryOptimizer.exe)（免安装，双击即用，无需附带任何 DLL）。

历史版本：见 [Releases](https://github.com/Kongsebaitang/memory-optimizer/releases)。

## 更新日志

### v3.0
- 优化前端设计：界面改为 HTML + WebView2 渲染的"朱砂账本"风格（米纸底纹、账本网格、SVG 占用曲线、印章式徽标），无边框圆角窗体与自定义标题条。
- 界面数值全部来自后端真实系统调用，移除全部模拟数据（模拟释放量、模拟耗时、模拟定时器）。
- 新增窗口高度自适应：按内容实际高度贴合窗体，内容超出工作区时按比例缩放，保证整页可见且无滚动条。
- 打包方式改为单文件：`WebView2Loader.dll`、`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll` 以嵌入资源放入 exe，运行时自动释放到 `%LOCALAPPDATA%\MemOptimizer\runtime\3351\` 并通过 `CoreWebView2Environment.SetLoaderDllFolderPath` 指定加载路径。
- 7 项优化全部实机验证：管理员全量运行 7/7 项成功。

## 文件
| 文件 | 说明 |
| --- | --- |
| `MemoryOptimizer.exe` | 主程序，单文件免安装（.NET Framework 4.x，x64，需系统已安装 WebView2 运行时） |
| `MemOptimizer.cs` | 完整源码（第 1~517 行为原生优化引擎，其后为 WebView2 宿主、消息桥与内嵌组件释放逻辑），可用 csc 重新编译 |
| `ui.html` | 界面源码（编译时已作为嵌入资源打进 exe，此文件仅作查看/修改留档） |
| `build.bat` | 一键编译脚本（含嵌入资源、图标、manifest 与 x64 平台参数） |
| `icon.ico` / `icon.png` | 程序图标（exe 使用 .ico） |
| `screenshots/` | 实机运行截图（空闲、执行中、完成、非管理员、单文件版） |
| `README.md` | 本说明 |

> v3.0 不再需要与 exe 同目录放置任何 DLL；系统若缺少 WebView2 Runtime，可从微软官网安装 Evergreen 运行时（Win11 通常自带）。

## 优化项（7 项）
| # | 优化项 | 系统调用 | 权限要求 |
| --- | --- | --- | --- |
| 1 | 清空进程工作集 | `NtSetSystemInformation(SystemMemoryListInformation=80, MemoryEmptyWorkingSets=2)`；普通用户回退为逐进程 `EmptyWorkingSet` | 管理员为全量，普通用户仅自身权限内进程 |
| 2 | 刷新系统文件缓存 | `SystemFileCacheInformationEx=81` + `SYSTEM_FILECACHE_INFORMATION(MaximumWorkingSet=MinimumWorkingSet=MAXUINT)` | 管理员 + `SeIncreaseQuotaPrivilege` |
| 3 | 清空已修改页面列表 | `SystemMemoryListInformation` / `MemoryFlushModifiedList=3` | 管理员 + `SeProfileSingleProcessPrivilege` |
| 4 | 清空待命内存列表 | `SystemMemoryListInformation` / `MemoryPurgeStandbyList=4` | 管理员 + `SeProfileSingleProcessPrivilege` |
| 5 | 清空低优先级待命列表 | `SystemMemoryListInformation` / `MemoryPurgeLowPriorityStandbyList=5` | 管理员 + `SeProfileSingleProcessPrivilege` |
| 6 | 注册表内存重整 | `SystemRegistryReconciliationInformation=155` | 管理员 |
| 7 | 合并物理内存块 | `SystemCombinePhysicalMemoryInformation=130` + `MEMORY_COMBINE_INFORMATION_EX` | 管理员 |

实现要点：统一走 `NtSetSystemInformation`，不使用 `EmptyWorkingSet` / `SetSystemFileCacheSize` 作为主路径；权限申请使用 `RtlAdjustPrivilege`；用 `SemaphoreSlim` 保证同一时刻只执行一次优化。

## 界面与行为
- 界面为单页 HTML（朱砂红/金色账本风：米纸底纹、账本网格、SVG 占用曲线、印章式徽标），由 WebView2 承载渲染；编译时 `ui.html` 以嵌入资源（`MemOpt.ui.html`）打包，运行时 `NavigateToString` 加载，不需要外部页面文件。
- 窗口为无边框圆角窗体，顶部有一条与整体风格一致的标题条「内存优化 · MEMORY OPTIMIZER」，支持拖动窗口、最小化、关闭。
- 界面所有数值均来自后端真实系统调用，无任何模拟数据：
  - 内存占用率、已用/可用/总量：宿主每 1 秒（可切换 1s / 3s / 5s）推送一次真实 `GlobalMemoryStatusEx` 数据；
  - 7 项勾选与位掩码 `1/2/4/8/16/32/64` 一一对应；
  - 每项执行结果、逐项日志、释放量、优化前后可用内存、成功项数、耗时，全部取自引擎本次运行的真实返回值；
  - 右上角徽标 `IDLE` / `RUNNING` / `SUCCESS` 与底部权限标识（管理员/普通用户）由后端状态驱动。
- 7 个优化项可自由勾选，默认全选。
- 非管理员运行时，勾选系统级项会提示「所选项目需要管理员权限。以管理员身份重启并执行 / 仅执行免权限项」，选择重启即 UAC 提权重启并以相同位掩码继续。
- 逐项日志：每项成功/失败都会写明原因（含 Win32 错误码）。
- 防重入：优化进行中再次触发会被忽略，按钮同时置为不可用。

## 单文件运行时机制
1. 程序启动时先执行 `RuntimeBoot.Init()`（在任何 WebView2 类型被 JIT 之前）。
2. 把内嵌的 3 个组件释放到 `%LOCALAPPDATA%\MemOptimizer\runtime\3351\`；已存在且大小一致时跳过写入，不反复覆盖。
3. 注册 `AppDomain.AssemblyResolve`，从释放目录（失败则直接取嵌入资源字节）加载两个托管 DLL。
4. 调用 `CoreWebView2Environment.SetLoaderDllFolderPath(释放目录)`，让 native 加载器从该目录定位 `WebView2Loader.dll`。
5. 之后才创建 `CoreWebView2Environment` 并 `EnsureCoreWebView2Async`。

## 实测结果（v3.0）
- 单文件版空目录验收（目录内只有 exe，无任何 DLL）：界面正常渲染，内存数据来自真实系统。
- 单文件版管理员全量运行（`--scope=127`）：7/7 项成功，可用物理内存 23.3 GB → 26.7 GB，耗时 6.7 秒，界面显示释放 3.4 GB。
- 早期多文件版实测：23.2 GB → 27.2 GB（5.7 秒）、16.6 GB → 24.9 GB（12.5 秒）；释放量随机器当前负载浮动。
- 非管理员启动：界面正常渲染，底部提示「所选项目需要管理员权限。以管理员身份重启并执行 / 仅执行免权限项」，可一键 UAC 提权。
- 界面数值与 `--log` 输出日志逐条一致，无模拟数据残留。

## 使用
1. 双击 `MemoryOptimizer.exe`（无需安装，无需附带 DLL）。
2. 底部显示当前权限；普通用户遇到管理员项时可按提示一键以管理员身份重启。
3. 勾选优化项，点「开始内存优化」。

### 命令行参数
| 参数 | 说明 |
| --- | --- |
| `--memory` / `-m` / `/memory` | 启动即自动优化一次 |
| `--scope=N` | 指定位掩码，1=工作集、2=文件缓存、4=已修改列表、8=待命列表、16=低优先级待命、32=注册表重整、64=物理内存合并，组合相加；默认 127（全选） |
| `--auto` / `-a` | 静默模式不弹结果框，执行完直接退出（适合脚本/计划任务） |
| `--log=路径` | 把运行日志同时写入指定文件（UTF-8） |

示例（管理员下静默全量执行并记录日志）：
`MemoryOptimizer.exe --memory --auto --log=D:\mem.log`

## 编译
需要 .NET Framework 4.x 自带的 csc（`%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe`）。先把 WebView2 SDK 的 3 个组件放进 `lib\` 目录（`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll` 取 `lib\net462`；`WebView2Loader.dll` 取 `runtimes\win-x64\native`），然后直接运行 `build.bat`：

```bat
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 ^
  /win32icon:icon.ico /win32manifest:app.manifest /out:MemoryOptimizer.exe ^
  /resource:ui.html,MemOpt.ui.html ^
  /resource:lib\Microsoft.Web.WebView2.Core.dll,MemOpt.Microsoft.Web.WebView2.Core.dll ^
  /resource:lib\Microsoft.Web.WebView2.WinForms.dll,MemOpt.Microsoft.Web.WebView2.WinForms.dll ^
  /resource:lib\WebView2Loader.dll,MemOpt.WebView2Loader.dll ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:lib\Microsoft.Web.WebView2.Core.dll /r:lib\Microsoft.Web.WebView2.WinForms.dll ^
  MemOptimizer.cs
```

## 说明
- 释放量按优化前后系统可用物理内存差值统计；工作集被清空后程序会按需重新读入，属正常现象。
- 第 6、7 项依赖系统内核支持，部分 Windows 版本会返回拒绝执行，日志会如实记录，不影响其余项目。
- 建议不要在游戏运行中进行优化，可能引起短暂卡顿。
- 仅供个人学习与系统维护使用，请自行评估风险。

*（内容由AI生成，仅供参考）*
