# DDH 区服依赖核验

默认 CN，旧参数 DDHGlobal=true 映射到 Global。海外构建的参考目录为 libs/<区域>/refs，可显式传入解压后的 DalamudLibPath。运行依赖放入 libs/<区域>，输出分区在 bin/<区域> 与 obj/<区域>。仅 CN 保留 libs 根目录兼容路径。常规海外构建保持阻塞，Global 另有下述独立离线候选。

## 来源与适用范围

- CN 1.0.3.4，API 15，.NET 10。参考程序集来自本机 XIVLauncherCN/addon/Hooks/dev。其余六个运行库逐字节核对了 [仓库内国服包](https://github.com/imztm123/ZTMminitools/blob/59bf20a38be44c4f039d0d6bc8e0797749cf2dad/DeepDungeonHelper/DeepDungeonHelper-v1.0.3.4.zip)。OmenTools 与 Expansion 的 AssemblyVersion 均为 1.0.0.0，包中没有足以还原上游分支、提交、原始构建命令和适用客户端 build 的证据。
- Global 1.0.3.5，API 15，.NET 10。[goatcorp/dalamud-distrib main 固定提交 766655698b591e6fbd8c179aa13ef89348941f19](https://raw.githubusercontent.com/goatcorp/dalamud-distrib/766655698b591e6fbd8c179aa13ef89348941f19/latest.zip)，SHA-256 180F92091CE4860DB43F8033E3A33C614D6BF57BD1CB6A9F8D1DE1B5EE6A114B。
- TW 测试清单 1.0.3.6，API 13，.NET 9。[ffxiv-tc-port/Dalamud v7.30.0.20](https://github.com/ffxiv-tc-port/Dalamud/releases/download/v7.30.0.20/latest.7z)，tag 指向 5634b265f7da37cfde69e14648aa6f0d0278d9ff，SHA-256 BAE54A8425D21AAE89022D4EA22B0D2C4B61C4A8FED64CC12E31B6B4FA8AF9DE。7.30 系列。两个公开包均只解压取参考 DLL，没有从源码构建。未确认两端玩家实际游戏 build。
- [OmenTools](https://github.com/AtmoOmen/OmenTools) 与 [Expansion](https://github.com/AtmoOmen/FFXIVClientStructs.Expansion) 指定上游匿名查询 404。仅找到候选 [OmenTools net8](https://github.com/yamiYori/OmenTools/tree/4598172f886d1a2da6a209b267f620e2f60022e8) 和 [Expansion net10](https://github.com/qnesp1987/FFXIVClientStructs.Expansion/tree/e14ebcc38fe91b396a834534f80bb27819fa3714)，未证明两者与任一目标客户端匹配，未编译或采用。
- 每端各缺 OmenTools.dll 和 FFXIVClientStructs.Expansion.dll 的对应 build、来源与哈希。核实后按区域固定 DDHOmenHash、DDHExpansionHash，并单独备齐下表国服运行库对应的本区版本。TW 还需要兼容 net9 的 DeepDungeon.MechanicRuntime 和 TerraFX.Interop.Windows，现有国服两者目标为 net10。台服包内有 TerraFX，须另验兼容。
- API13 元数据初筛发现 IChatMessage、XivChatRelationKind、IDutyStateEventArgs、IStatus、ISigScanner、ITargetManager、WindowSizeConstraints 等在 API15 使用的全名下不可用。台服 IChatGui.OnMessageDelegate 为 XivChatType、int、两个 ref SeString 和 ref bool。需另适配聊天、队伍身份、任务事件及类型引用，未完成源码移植。
- 首次真机检查日志 [DDH startup] 的 region、API、游戏版本、两个库 SHA 以及两次初始化是否返回。离线校验无法验证内存签名。

## 复核命令（从 src 执行，.NET SDK 10.0.405）

~~~powershell
dotnet build DeepDungeon.Decompiled/FsdInteractionChecks/FsdInteractionChecks.csproj -c Release --no-restore -t:Rebuild
dotnet msbuild NewFolder3.Decompiled/NewFolder3.csproj -t:CheckDDHRegion -p:DDHRegion=Global -p:DalamudLibPath=<解压后的国际服目录>
dotnet msbuild NewFolder3.Decompiled/NewFolder3.csproj -t:CheckDDHRegion -p:DDHRegion=TW -p:DalamudLibPath=<解压后的台服目录>
~~~

原始海外两组仅做预检，交叉引用时报 reference mismatch，正确参考包在缺少本区依赖时停止。不得沿用旧发行包。

区域 | 文件 | ProductVersion | SHA-256
--- | --- | --- | ---
CN | Dalamud.dll | 15.0.4.3+cef2d6e920e3231983ff6d00c9da66d5123044be | 8BDE26221B2E2E539BD1F0FDB5B25645798EA27822C4088CCA9DF82A6071E693
CN | Dalamud.Bindings.ImGui.dll | 1.0.0+cef2d6e920e3231983ff6d00c9da66d5123044be | 670E0DD6B9407D33DFA73D7CDDB7B9EAC09ABCEF788306AF5515CA16908A65D2
CN | FFXIVClientStructs.dll | 1.0.0+c8be7115dfbd94edd9a650f72cbfe0a79215f2cc | 67D7C5D30F179235F285577020F4D5AFFFEC210ECEA570D63E4933065737E109
CN | InteropGenerator.Runtime.dll | 1.0.0+c8be7115dfbd94edd9a650f72cbfe0a79215f2cc | D5FCA4D46E93FF78254ECE7BE879ED2058267D0986B3EA172378101CBF34AA33
CN | Lumina.dll | 8.0.1+3c3ef0be5c7cd5a2aaf2cc7c67fdd2cc5605ac28 | A0118AE221C48526C9A76D1F790A34EC142BBFFE9234B25137D70C837C2DE3F4
CN | Lumina.Excel.dll | 7.5.1 | C8ECA5100F153C5FBD3A3B47BDCA911C593C712F50935ACC98E409A23C638A81
CN | Mono.Cecil.dll | 0.11.3.0 | A4AC5E4D0D66DFFDAE43498E95AD502D042B0FC5C9D70264B9D4C88C3CC94955
TW | Dalamud.dll | 13.0.0.16+14d26714ef4a3d9f533d71f4d960f86d675f4934 | 6218BF178107737995BA1536128C0793FBA546A59D9E7815107D988008493D4D
TW | Dalamud.Bindings.ImGui.dll | 1.0.0+14d26714ef4a3d9f533d71f4d960f86d675f4934 | 6B38A505B064384322D936FC834C42CECAAFD55D10BDC8D8BB7F62D8B5BD9F38
TW | FFXIVClientStructs.dll | 0.0.6977+HEAD.294acf39.294acf39dca4557ca2fddb3591dc43e3dc75d7a1 | 2092164134C1EEE0DBFA9782CB5BC9564EE7DAC5F095EA2164846813A8AB7753
TW | InteropGenerator.Runtime.dll | 1.0.0+294acf39dca4557ca2fddb3591dc43e3dc75d7a1 | 1A166FFC20C02C38D88478A7CA826C293B69EDF9C2FBB803166141C04E9115DB
TW | Lumina.dll | 0.0.0-preview.0.387+bab698ac837547aa7d5a63db2eaa8d1c51202955 | 5DDBAAD56BA17A0DF3FC82EB49339FB44C9BC8B83D61B78D6FA8DA2AE7BC1D46
TW | Lumina.Excel.dll | 7.3.1+5a3f1d9ecbd9d0d66c573eed8b44bcecb1f97764 | 60F5B79864F634C766359E866EF29C690108B0F08061ACFE01E98F430143B9CF
TW | Mono.Cecil.dll | 0.11.3.0 | A4AC5E4D0D66DFFDAE43498E95AD502D042B0FC5C9D70264B9D4C88C3CC94955
Global | Dalamud.dll | 15.0.5.0+c8eef8d3a1ce7a854cec9182040ca6125fdbc69f | E54710239712FF4FA92D9A833250DD37CE1645B9A1BF70E07BDE08B2E9E5E083
Global | Dalamud.Bindings.ImGui.dll | 1.0.0+c8eef8d3a1ce7a854cec9182040ca6125fdbc69f | 69B2B4276E689B4914CF435A56E3B150F50BE871F3EC52368C904FD363B4CE80
Global | FFXIVClientStructs.dll | 1.0.0+1f97c64bc2a89ffae4b64cb3eb19551c1b2a708e | 1208DA6C5F2196BE3170207F968F36B16DC2B4E8461BD643903F4968551D5E6A
Global | InteropGenerator.Runtime.dll | 1.0.0+1f97c64bc2a89ffae4b64cb3eb19551c1b2a708e | 7989AEB60CC23F20181B5B2B21748D0E7F110A3F008507FA0C26058C7DB2AA0A
Global | Lumina.dll | 7.7.0+b92c0cbdb65c9e53b0ec5faafa83b2cc32aa9a7c | 0D7DEE91AB36DEC35C31049B7B6A195CFA480562759A3C71E1CDA4A433591D5D
Global | Lumina.Excel.dll | 7.5.1 | 8B494BC561E84C3055B1981F6ED85400BC6CD09AF7E4239F564A7D5BF0BE0A97
Global | Mono.Cecil.dll | 0.11.3.0 | 5B7FA28B912B2AFBD039365EFD69A31C4F728E5859EFB97C72058BEC8F73F72E
CN | DeepDungeon.MechanicRuntime.dll | 1.0.0 | C07C2B0E3A890621539E2DFFF7D1248FBCA66EA06E96B841E43A40AC906D790D
CN | FFXIVClientStructs.Expansion.dll | 1.0.0 | CD0A8D6CF3DBF04C49E9029C45194821D45D3B71B146B245A1BE32C979E47823
CN | GuerrillaNtp.dll | 3.1.0 | 2C083C720ECBC2224FC728132B971B38EBC30D787A443A490B855E9B04D0094F
CN | OmenTools.dll | 1.0.0 | 3D6AEA9A13CADE90FCA3D518FB527DDDB6300975B4FE09E62F09DE3B4EFC2FA7
CN | TerraFX.Interop.Windows.dll | 10.0.26100.6-rc1+7d3e679e74be9da3584b4d4c4689e10422cc485f | BD40445EBECE5AA98EEF4C625C168E434B703041E43BC5D492B7687F92ABE2FC
CN | TinyPinyin.dll | 1.1.0 | 3E7F3D65E7A5076CA823DCE496BC182A658EE72AACB23012E8C186A8E5AA2EDE

## Global DR 候选，仅限离线测试

在上述 Global 参数基础上加 -p:DDHGlobalDrTest=true 并用 -p:DDHLib 指向隔离目录。构建 FsdInteractionChecks.csproj -c Release -t:Rebuild。禁止将未经验证的候选作为正式发布。
- https://plugins.atmoomen.top/releases/DailyRoutines/2.3.3.1/latest.zip SHA256 EB337355148E89E6A6281837D8545C58396EECE21F770FC140EBD3C83D226145。OmenTools 3f81bf56e28c0733788d0e0bd6a73d0d930ad4b9，Expansion 8ea14a7f7797d1b9ca2ec37361ad90d966d9e64a，均取自 ProductVersion。由 DService 异步管理 Expansion。
- TerraFX 来自 NuGet TerraFX.Interop.Windows 10.0.26100.6 net10.0，机制库与既有 Global 1.0.3.5 相同。其余六项来自上述 DR ZIP。未核实对应提交的再分发条款和客户端签名。
- TW 研究包 https://plugins.atmoomen.top/releases/DailyRoutines/1.9.3.3/latest.zip SHA256 961AD54646E2FF725C479E0F29AAB088B7D7AFFCC44BBD53A11CD241E4255E08。OmenTools 23663006b5d653d9d3cab525527f5ecfad68e23d，SHA256 26F727E775FC98DB49F9821E978B265B70F98DB243E3A01A89E95FA4F96D3876。无独立 Expansion。机制库在台服参考包下 655 个所查成员引用有 57 个未解析。

Global 候选文件 | SHA256
--- | ---
DeepDungeon.MechanicRuntime.dll | c07c2b0e3a890621539e2dfff7d1248fbca66ea06e96b841e43a40ac906d790d
FFXIVClientStructs.Expansion.dll | 1aa86ee3955d3b03400c37e523a5fb09938c1e56f524de46745289e35738f5b1
GuerrillaNtp.dll | 2c083c720ecbc2224fc728132b971b38ebc30d787a443a490b855e9b04d0094f
Jeffijoe.MessageFormat.dll | d4b3af8a2efc4071dc36edbbbc8b04b9604c498bd882534ca0c1d3c5ec9bc355
Markdig.dll | 419844b384f1e7e285cb72ebe5976d047482c81a692e7b46a57a1d301d0cbaed
OmenTools.dll | 7f4e2caf6200d1207df170ca233aaa0ccad22cb107514bb000c36f1fe59128d5
TerraFX.Interop.Windows.dll | bd40445ebece5aa98eef4c625c168e434b703041e43bc5d492b7687f92abe2fc
TinyPinyin.dll | 3e7f3d65e7a5076ca823dce496bc182a658ee72aacb23012e8c186a8e5aa2ede
