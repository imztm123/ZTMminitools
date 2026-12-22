# 外部依赖说明

`src` 目录保留可编译工程源码，但**没有提交任何预编译 DLL**。构建前需要将已获授权的依赖放到本目录（`src/libs/`），并保留上游许可证与版权声明。

| 依赖 | 本地版本/大小 | 来源与许可证状态 | 源码情况 | 是否随本源码目录提交 |
|---|---|---|---|---|
| `DeepDungeon.MechanicRuntime.dll` | 1.0.0.0 / 约 61.4 MB | 基于上游发布的二进制进行局部反编译与修改。现有修改源码已全部公开，但上游完整对应源码尚未取得 | 现有修改源码已公开 | **否，构建阻塞项** |
| `OmenTools.dll` | 1.0.0.0 / 约 1.3 MB | OmenTools 预编译依赖；上游仓库/许可证未在工作区确认 | 无本地源码 | **否，需先确认授权** |
| `FFXIVClientStructs.Expansion.dll` | 1.0.0.0 / 约 1.9 MB | 本地预编译扩展；上游对应关系与授权未在工作区确认 | 无本地源码 | **否，需先确认授权** |
| `GuerrillaNtp.dll` | 3.1.0.0 / 约 27 KB | robertvazan/GuerrillaNtp；上游公开为 Apache-2.0 | 上游有源码 | 否；可从上游或 NuGet 获取并附许可证 |
| `TerraFX.Interop.Windows.dll` | 10.0.26100.6 / 约 27 MB | TerraFX.Interop.Windows；上游公开为 MIT | 上游有源码 | 否；可从上游或 NuGet 获取并附许可证 |
| `TinyPinyin.dll` | 1.1.0.0 / 约 40 KB | hstarorg/TinyPinyin.Net；上游公开为 MIT（Copyright (c) 2017 Jay.M.Hu） | 上游有源码 | 否；建议从上游确认版本并附许可证后获取 |

## 构建前处理

1. 先确认 `DeepDungeon.MechanicRuntime.dll`、`OmenTools.dll`、`FFXIVClientStructs.Expansion.dll` 的来源和分发授权；在确认前不要加入公开仓库。
2. 将获授权的 DLL 按上表文件名放入 `src/libs/`。
3. 构建环境需要安装 .NET 10 SDK 和 Dalamud 开发库。工程默认从 `$(APPDATA)\XIVLauncherCN\addon\Hooks\dev` 读取 Dalamud 库，也可以通过 `-p:DalamudLibPath=...` 指定路径。
4. 重新执行 `README.md` 中的 Release Rebuild 与测试命令。

当前仓库未复制上述二进制，因此干净检出后直接构建会因缺少这些引用而失败；这是公开源码仓库的预期状态。
