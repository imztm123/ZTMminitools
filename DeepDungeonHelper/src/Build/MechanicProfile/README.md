# DDH 机制库构建与回退

构建 DDH 时保留各区服的完整 `$(DDHLib)/DeepDungeon.MechanicRuntime.dll`。开发者维护完整源码或原始依赖，精简只发生在构建目录。不要将精简后的 DLL 写回 libs 或作为下一次裁剪的输入。

## 两种构建

保留原命令上的区服、引用目录、依赖验证与版本参数，增加以下属性即可。可直接构建 NewFolder3，也可构建 FsdInteractionChecks 进行整体验证。

| 属性 | 行为 |
|---|---|
| `-p:DDHMechanicProfile=B` | 默认。保留原输出目录。工具读取当前区服完整库，在本目录 obj 下生成副本，三个引用方共用该副本。 |
| `-p:DDHMechanicProfile=Full` | 不运行裁剪工具，保留原有 API 15 Core 引用绑定和 API 13 直接引用。输出在各项目 `bin/Full/<区服>/<配置>/<框架>/`，中间目录也独立。 |

以 src 为当前目录，下列命令使用已按原项目要求配置的国服依赖。若依赖另有存放位置，继续传入 `-p:DDHLib=...` 和 `-p:DalamudLibPath=...`。

```powershell
dotnet build NewFolder3.Decompiled/NewFolder3.csproj -c Release -p:DDHRegion=CN -p:DDHMechanicProfile=B
dotnet build NewFolder3.Decompiled/NewFolder3.csproj -c Release -p:DDHRegion=CN -p:DDHMechanicProfile=Full
```

打包请从所选配置的 NewFolder3 输出目录取机制库，按实际区服的发布清单取其余文件。不要再次从原依赖目录覆盖机制库。构建工具、测试基线、策略文件和收据不随插件分发。台服启用启动诊断时会记录所选构建的机制库哈希。恢复已发布的版本也可直接使用对应区服原整包。

## 范围与保护

- `ProfileB.json` 仅列出核对过的候选命名空间和地图区域。保留所有 DDH 自定义类型、深宫目录、通用注册逻辑、动作定义、循环支持以及海德林、变身、配置迁移等共用依赖。特殊战斗 Q1FinalVerse 也保留。
- `Dependencies.cs` 从保留类型递归检查基类、接口、泛型、特性、字段、方法、局部变量和指令直接引用。命中已排除的类型时连同嵌套类型保留。运行时拼出的字符串、约定发现和外部调用仍须人工核对。
- 已审查的候选名单按完整顶层类型名排序后以 LF 拼接，对 UTF-8 字节取 SHA-256。名单变化会拒绝 B 构建。先核实变化，运行 Full、检查引用和回放，再修改策略及 ReviewedTypeSet。不要把输出提示的签名直接填回去。
- 地图按区域号筛选，保留索引中仍有引用的位图以及保留区域下未列入索引的位图。索引结构不合法、缺少被引用的地图或区服 API 不匹配时失败。未知区域默认保留。
- 新宫应先接入完整库。更新 DDH 的地宫目录、楼层分类、世界状态、数据源、机制和导航，补充 KeepTerritories。若上游用了其他类别的共享模块或通过反射发现的类型，检查 KeepBranches 和 KeepTypes。新模块须编入当前注册器实际扫描的程序集。
- 测试工程的 `MechanicProfile.baseline.txt` 是原四宫最低要求。追加经核验的新增条目，不要删掉旧记录来规避回归。完整检查 B 与 Full，核验 DLL、地图、OID、CFC、首领工厂和状态机、安装包内容。版本更新还需验证各端真实游戏数据与各自宿主的兼容性。

## 依赖来源

当前 DDH 用区服专属预编译程序集。工具通过各端 Dalamud 自带的 Mono.Cecil 处理未签名的托管依赖，原版程序集及声明保留。台服现有 MechanicRuntime 目录是 API 13 的完整源码快照；国服与国际服应保持 API 15 原始依赖。未来取得匹配的完整源码后，可在源码侧复现同一清单，并先做双配置验证。正式分发前仍须核对上游来源和第三方声明。
