using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.STD;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public sealed class NativeDeepDungeonLogMessageSource : IDisposable
{
	private static class MinHookActivationCompatibility
	{
		private const string ExpectedDalamudHookTypeName = "Dalamud.Hooking.Internal.MinHookHook`1";

		private const string UnderlyingHookFieldName = "minHookImpl";

		internal static void EnableUnderlyingHook<T>(Hook<T> hook, string hookName) where T : Delegate
		{
			Type type = hook.GetType();
			if (!string.Equals(hook.BackendName, "MinHook", StringComparison.Ordinal) || !type.IsGenericType || !string.Equals(type.GetGenericTypeDefinition().FullName, "Dalamud.Hooking.Internal.MinHookHook`1", StringComparison.Ordinal))
			{
				throw new InvalidOperationException($"[{"NativeDeepDungeonLogMessageSource"}] Hook {hookName} remained disabled, " + "but it does not match the verified CN Dalamud MinHook wrapper shape.");
			}
			FieldInfo field = type.GetField("minHookImpl", BindingFlags.Instance | BindingFlags.NonPublic);
			if (field == null || !field.IsPrivate || field.IsStatic)
			{
				throw new InvalidOperationException($"[{"NativeDeepDungeonLogMessageSource"}] Hook {hookName} remained disabled, but the verified private field '{"minHookImpl"}' was not found.");
			}
			object value = field.GetValue(hook);
			MethodInfo methodInfo = value?.GetType().GetMethod("Enable", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
			if (methodInfo == null)
			{
				throw new InvalidOperationException($"[{"NativeDeepDungeonLogMessageSource"}] Hook {hookName} remained disabled because the verified field '{"minHookImpl"}' did not expose a public parameterless Enable method.");
			}
			try
			{
				methodInfo.Invoke(value, null);
			}
			catch (Exception innerException)
			{
				throw new InvalidOperationException($"[{"NativeDeepDungeonLogMessageSource"}] Compatibility activation failed for hook {hookName}.", innerException);
			}
		}
	}

	private Hook<RaptureLogModule.Delegates.Update>? _updateHook;

	private readonly HashSet<nint> _seenLogMessageObjects = new HashSet<nint>();

	private bool _disposed;

	internal event Action<NativeDeepDungeonLogMessage>? MessageReceived;

	internal unsafe NativeDeepDungeonLogMessageSource(IGameInteropProvider gameInteropProvider)
	{
		ArgumentNullException.ThrowIfNull(gameInteropProvider, "gameInteropProvider");
		try
		{
			_updateHook = gameInteropProvider.HookFromAddress<RaptureLogModule.Delegates.Update>(RaptureLogModule.Addresses.Update.Value, UpdateDetour);
			EnableHook(_updateHook, "Update");
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			MessageReceived = null;
			DisposeHook(_updateHook, "Update");
			_updateHook = null;
			_seenLogMessageObjects.Clear();
		}
	}

	private unsafe void UpdateDetour(RaptureLogModule* module)
	{
		StdDeque<LogMessageQueueItem>.Enumerator enumerator;
		try
		{
			enumerator = module->LogMessageQueue.GetEnumerator();
			try
			{
				while (enumerator.MoveNext())
				{
					ref LogMessageQueueItem current = ref enumerator.Current;
					LogMessageQueueItem* item = (LogMessageQueueItem*)Unsafe.AsPointer(in current);
					if (!_seenLogMessageObjects.Contains((nint)item))
					{
						PublishQueueItem(ref current);
					}
				}
			}
			finally
			{
				((IDisposable)enumerator/*cast due to constrained. prefix*/).Dispose();
			}
		}
		catch (Exception exception)
		{
			LogDetourException("log message queue scan", exception);
		}
		try
		{
			_updateHook.Original(module);
		}
		catch (Exception exception2)
		{
			LogDetourException("Update original", exception2);
		}
		try
		{
			_seenLogMessageObjects.Clear();
			enumerator = module->LogMessageQueue.GetEnumerator();
			try
			{
				while (enumerator.MoveNext())
				{
					ref LogMessageQueueItem current2 = ref enumerator.Current;
					_seenLogMessageObjects.Add((nint)Unsafe.AsPointer(in current2));
				}
			}
			finally
			{
				((IDisposable)enumerator/*cast due to constrained. prefix*/).Dispose();
			}
		}
		catch (Exception exception3)
		{
			LogDetourException("log message queue dedup rebuild", exception3);
		}
	}

	private void PublishQueueItem(ref LogMessageQueueItem item)
	{
		switch (item.LogMessageId)
		{
		case 97u:
		case 914u:
		case 915u:
		case 916u:
		case 1479u:
		case 1533u:
		case 2609u:
		case 11665u:
		case 7222u:
		case 7256u:
		case 7272u:
		case 7273u:
		case 7274u:
            case 7279u: // Deep dungeon reward discovery, item in the first local number
            case 7280u:
		case 9208u:
		case 9209u:
		case 9217u:
		case 10287u:
		case 11251u:
		// Aetheryte teleport cancellation / refusal notices. The instant
		// teleport controller uses these to release its temporary state; they
		// do not need string/parameter payloads.
		case 4000u:
		case 1661u:
		case 1662u:
		case 1663u:
		case 1664u:
		case 1665u:
		case 1666u:
		case 1667u:
		case 1668u:
		case 1669u:
		case 1670u:
		case 1671u:
		case 1672u:
		{
			int count = item.Parameters.Count;
			uint value = ((count > 0) ? ((uint)item.Parameters[0].IntValue) : 0u);
			uint value2 = ((count > 1) ? ((uint)item.Parameters[1].IntValue) : 0u);
			Publish(new NativeDeepDungeonLogMessage(item.LogMessageId, value, value2, (byte)count));
			break;
		}
		}
	}

	private void Publish(NativeDeepDungeonLogMessage message)
	{
		if (!_disposed)
		{
			MessageReceived?.Invoke(message);
		}
	}

	private void DisposeHook<T>(Hook<T>? hook, string name) where T : Delegate
	{
		if (hook == null)
		{
			return;
		}
		try
		{
			hook.Dispose();
		}
		catch (Exception exception)
		{
			LogDetourException(name + " disposal", exception);
		}
	}

	private static void EnableHook<T>(Hook<T> hook, string name) where T : Delegate
	{
		hook.Enable();
		if (!hook.IsEnabled)
		{
			MinHookActivationCompatibility.EnableUnderlyingHook(hook, name);
			if (!hook.IsEnabled)
			{
				throw new InvalidOperationException($"[{"NativeDeepDungeonLogMessageSource"}] Hook {name} remained disabled after " + "the verified CN Dalamud MinHook compatibility activation.");
			}
		}
	}

	private static void LogDetourException(string operation, Exception exception)
	{
		try
		{
			Service.Log.Error($"[NativeDeepDungeonLogMessageSource] {operation} failed: {exception}");
		}
		catch
		{
		}
	}
}
