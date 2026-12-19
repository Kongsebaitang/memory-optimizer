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
- 优化前端设计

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

## 行为
- 非管理员运行时，勾选系统级项会提示「所选项目需要管理员权限。以管理员身份重启并执行 / 仅执行免权限项」，选择重启即 UAC 提权重启并以相同位掩码继续。
- 逐项日志：每项成功/失败都会写明原因（含 Win32 错误码）。
- 防重入：优化进行中再次触发会被忽略，按钮同时置为不可用。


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
