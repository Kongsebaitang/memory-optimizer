# 内存优化

免安装绿色版，最新版直接下载运行：
[![](https://img.shields.io/badge/-Download-blue?style=flat-square)](https://github.com/Kongsebaitang/memory-optimizer/releases/tag/v2.0.0)

一个**免安装**的 Windows 内存优化小工具：单文件，双击即用，不写注册表、不留后台服务、不加载驱动。

<p align="center">
  <img src="icon.png" width="140" alt="Memory Optimizer">
</p>

A portable Windows memory optimizer built on `NtSetSystemInformation`. Single-file WinForm app, no installer, no service, no driver.

---

## 特性

- **7 项系统级优化**，全部通过 `NtSetSystemInformation` 一次性下发，不逐进程折腾
- **权限自适应**：管理员运行走全量 7 项；普通用户自动降级为「进程工作集清理」，其余 6 项标记跳过，不会崩也不会假成功
- **全程可观测**：每一项都有独立耗时与结果，日志框实时滚动，可导出日志
- **零副作用**：不修改系统设置、不写注册表、不设置开机启动、不动电源计划
- **命令行可用**：支持 `--scope=` 选择优化项，适合丢进批处理或快捷方式
- **约 400 KB**，依赖 .NET Framework 4.x（Windows 10/11 自带，无需额外安装）

## 优化项

| # | 优化项 | 系统调用 | 权限要求 |
| --- | --- | --- | --- |
| 1 | 清空进程工作集 | `SystemMemoryListInformation=80` / `MemoryEmptyWorkingSets=2`；普通用户回退为逐进程 `EmptyWorkingSet` | 管理员=全量，普通用户=自身权限内进程 |
| 2 | 刷新系统文件缓存 | `SystemFileCacheInformationEx=81` + `SYSTEM_FILECACHE_INFORMATION`（`MaximumWorkingSet = MinimumWorkingSet = MAXUINT`） | 管理员 + `SeIncreaseQuotaPrivilege` |
| 3 | 清空已修改页面列表 | `SystemMemoryListInformation` / `MemoryFlushModifiedList=3` | 管理员 + `SeProfileSingleProcessPrivilege` |
| 4 | 清空待命内存列表 | `SystemMemoryListInformation` / `MemoryPurgeStandbyList=4` | 管理员 + `SeProfileSingleProcessPrivilege` |
| 5 | 清空低优先级待命列表 | `SystemMemoryListInformation` / `MemoryPurgeLowPriorityStandbyList=5` | 管理员 + `SeProfileSingleProcessPrivilege` |
| 6 | 注册表内存重整 | `SystemRegistryReconciliationInformation=155` | 管理员 |
| 7 | 合并物理内存 | `SystemCombinePhysicalMemoryInformation=130` + `MEMORY_COMBINE_INFORMATION_EX` | 管理员 |

权限通过 `RtlAdjustPrivilege` 动态开启，退出前不残留。

## 实测数据

测试机：Windows 11，32 GB 内存。

| 场景 | 结果 | 可用物理内存 | 耗时 |
| --- | --- | --- | --- |
| 管理员 · 首次全量 | 7/7 成功 | 21.4 GB → 26.6 GB（释放约 5.2 GB） | 8.1 s |
| 管理员 · 紧接第二次 | 7/7 成功 | 释放约 2.3 GB | 3.8 s |
| 普通用户 | 工作集清理 145/337 个进程，其余 6 项跳过 | 释放约 160 MB | 1.6 s |

第二次释放量明显变小是正常现象——待命列表在上一次已经被清空，短时间内没有新的可回收内容。

## 使用

最简用法：[点击这里下载](https://github.com/Kongsebaitang/memory-optimizer/releases/download/v2.0.0/MemoryOptimizer.exe) 后双击即可运行。

1. 下载 `MemoryOptimizer.exe`（或在本地用 `build.bat` 自行编译）
2. 双击运行 → 点击主按钮开始优化
3. 需要全量 7 项时，右键「以管理员身份运行」

命令行参数：

```bat
MemoryOptimizer.exe                      :: 正常启动 GUI
MemoryOptimizer.exe --memory             :: 启动后直接开始优化
MemoryOptimizer.exe --auto               :: 优化完成后自动退出
MemoryOptimizer.exe --scope=15           :: 只执行指定优化项（位掩码，见下表）
MemoryOptimizer.exe --log="opt.log"      :: 把结果写入日志文件
```

`--scope` 位掩码：

| 位 | 值 | 优化项 |
| --- | --- | --- |
| `1<<0` | 1 | 清空进程工作集 |
| `1<<1` | 2 | 刷新系统文件缓存 |
| `1<<2` | 4 | 清空已修改页面列表 |
| `1<<3` | 8 | 清空待命内存列表 |
| `1<<4` | 16 | 清空低优先级待命列表 |
| `1<<5` | 32 | 注册表内存重整 |
| `1<<6` | 64 | 合并物理内存 |
| - | 127 | 全部（默认） |

例：`--scope=15` = 第 1~4 项。

## 编译

不需要 Visual Studio，用系统自带的 .NET Framework 编译器即可：

```bat
build.bat
```

或手动执行：

```bat
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe ^
  /codepage:65001 /optimize+ /win32icon:icon.ico /win32manifest:app.manifest ^
  /out:MemoryOptimizer.exe ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  MemOptimizer.cs
```

## 文件

| 文件 | 说明 |
| --- | --- |
| `MemoryOptimizer.exe` | 已编译的免安装程序 |
| `MemOptimizer.cs` | 全部源码（单文件，含 UI 与内存引擎） |
| `app.manifest` | `asInvoker` + DPI 感知 + 长路径感知 |
| `icon.ico` | 程序图标（多尺寸，16~256） |
| `icon.png` | 程序图标位图（1024×1024，README 展示用） |
| `build.bat` | 一键编译脚本 |
| `screenshot.png` | 界面截图 |

## 免责声明

- 本项目仅调用 Windows 公开的系统内存管理接口，**不涉及内核驱动、不修改系统配置**，但它会清理系统缓存与待命内存列表。
- 清理后短时间内，系统与常用程序的缓存会失效，**首次打开程序可能略微变慢**，随后会自行重建，属正常现象。
- 请勿在内存紧张的关键任务（大型编译、渲染、数据库）进行中执行全量优化。
- 本项目按「现状」提供，仅供学习与研究使用，使用风险自负。

## License

[MIT](LICENSE)
