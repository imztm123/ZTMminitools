#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// CRED_TYPE_GENERIC, local machine persistence, scoped to the Windows logon user.
internal sealed class RemoteCredentials(string prefix = "DeepDungeonHelper/Notifications/")
{
	internal static bool Valid(RemoteChannel channel, string key)
	{
		if (channel == RemoteChannel.Discord)
			return key.Length <= 256 && System.Text.RegularExpressions.Regex.IsMatch(key,
				@"\Ahttps://discord\.com/api/webhooks/[0-9]{15,22}/[a-zA-Z0-9._-]{32,180}\z");
		if (key.Length is < 12 or > 256) return false;
		foreach (var c in key)
			if (!char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') return false;
		return channel switch
		{
			RemoteChannel.ServerChan => key.StartsWith("SCT", StringComparison.Ordinal),
			RemoteChannel.PushPlus => !key.StartsWith("sct", StringComparison.OrdinalIgnoreCase),
			_ => false
		};
	}

	internal unsafe bool Save(RemoteChannel channel, string key)
	{
		if (!Valid(channel, key)) return false;
		var bytes = Encoding.UTF8.GetBytes(key);
		try
		{
			fixed (byte* data = bytes)
			{
				var entry = new Credential { Type = 1, Target = prefix + channel, User = "DDH",
					Size = (uint)bytes.Length, Blob = (nint)data, Persist = 2 };
				return CredWriteW(ref entry, 0);
			}
		}
		catch { return false; }
		finally { CryptographicOperations.ZeroMemory(bytes); }
	}

	internal bool Exists(RemoteChannel channel)
	{
		try
		{
			if (!CredReadW(prefix + channel, 1, 0, out var ptr)) return false;
			CredFree(ptr);
			return true;
		}
		catch { return false; }
	}

	internal string? Read(RemoteChannel channel)
	{
		if (!CredReadW(prefix + channel, 1, 0, out var ptr)) return null;
		try
		{
			var entry = Marshal.PtrToStructure<Credential>(ptr);
			if (entry.Size is 0 or > 256 || entry.Blob == 0) return null;
			return Marshal.PtrToStringUTF8(entry.Blob, (int)entry.Size);
		}
		finally { CredFree(ptr); }
	}

	internal bool Delete(RemoteChannel channel)
	{
		try { return CredDeleteW(prefix + channel, 1, 0) || Marshal.GetLastWin32Error() == 1168; }
		catch { return false; }
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct Credential
	{
		public uint Flags, Type;
		public string? Target, Comment;
		public System.Runtime.InteropServices.ComTypes.FILETIME Written;
		public uint Size;
		public nint Blob;
		public uint Persist, Count;
		public nint Attributes;
		public string? Alias, User;
	}

	[DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern bool CredWriteW(ref Credential entry, uint flags);
	[DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern bool CredReadW(string target, uint type, uint flags, out nint entry);
	[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CredDeleteW(string target, uint type, uint flags);
	[DllImport("advapi32.dll")] private static extern void CredFree(nint entry);
}
