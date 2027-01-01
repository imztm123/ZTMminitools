// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Permissions;

[assembly: InternalsVisibleTo("FsdInteractionChecks")]
[assembly: AssemblyCompany("LeftEarbud")]
[assembly: AssemblyConfiguration("Release")]
[assembly: AssemblyDescription("深宫引路人 · 深层迷宫探索助手")]
#if DDH_TW
[assembly: AssemblyFileVersion("1.0.5.3")]
#elif DDH_GLOBAL
[assembly: AssemblyFileVersion("1.0.6.1")]
#else
[assembly: AssemblyFileVersion("1.0.5.10")]
#endif
#if DDH_TW
[assembly: AssemblyInformationalVersion("1.0.5.3")]
#elif DDH_GLOBAL
[assembly: AssemblyInformationalVersion("1.0.6.1")]
#else
[assembly: AssemblyInformationalVersion("1.0.5.10")]
#endif
[assembly: AssemblyMetadata("ReleaseDate", "2027-01-01")]
[assembly: AssemblyProduct("DeepDungeonHelper")]
[assembly: AssemblyTitle("DeepDungeonHelper")]
[assembly: TargetPlatform("Windows7.0")]
[assembly: SupportedOSPlatform("Windows7.0")]
#if DDH_TW
[assembly: AssemblyVersion("1.0.5.3")]
#elif DDH_GLOBAL
[assembly: AssemblyVersion("1.0.6.1")]
#else
[assembly: AssemblyVersion("1.0.5.10")]
#endif
