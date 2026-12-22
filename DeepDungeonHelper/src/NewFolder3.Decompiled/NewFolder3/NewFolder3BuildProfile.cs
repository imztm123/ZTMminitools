using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal static class NewFolder3BuildProfile
{
	internal static NewFolder3BuildCapabilities Capabilities { get; } = ResolveCapabilities();

	internal static INewFolder3AccessGate CreateAccessGate(IDalamudPluginInterface pluginInterface, IPluginLog pluginLog)
	{
		ArgumentNullException.ThrowIfNull(pluginInterface, "pluginInterface");
		ArgumentNullException.ThrowIfNull(pluginLog, "pluginLog");
		NewFolder3AccessGateFactory createAccessGate = Capabilities.CreateAccessGate;
		if (createAccessGate != null)
		{
			return createAccessGate(pluginInterface, pluginLog);
		}
		return new NewFolder3AllowAllAccessGate();
	}

	internal static DetailedMapHostOptions CreateDetailedMapHostOptions()
	{
		NewFolder3BuildCapabilities capabilities = Capabilities;
		return new DetailedMapHostOptions(capabilities.DetailedMapCatalogEndpoint, capabilities.ContributesAnonymousEvidence, capabilities.DeleteCatalogsWhenDisabled, capabilities.SupportsControlledPtSurvey);
	}

	private static NewFolder3BuildCapabilities ResolveCapabilities()
	{
		return null ?? NewFolder3BuildCapabilities.PublicNoService;
	}
}
