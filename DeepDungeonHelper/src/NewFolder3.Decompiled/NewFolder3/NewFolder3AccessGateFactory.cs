using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace NewFolder3;

internal delegate INewFolder3AccessGate NewFolder3AccessGateFactory(IDalamudPluginInterface pluginInterface, IPluginLog pluginLog);
