// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// What a listing already told about an item: size and modification time. The file manager asks for them once per listed item, so they are never
	/// fetched again from the server; an item that was not listed (a folder that was only opened by its address) has none and says so by the
	/// time that the file manager shows as empty.
	/// </summary>
	internal sealed partial class RemoteBasicProperties : BaseBasicProperties
	{
		private readonly ulong size;
		private readonly DateTimeOffset modified;

		public RemoteBasicProperties(RemoteEntry? entry)
		{
			size = entry is { IsDirectory: false, Size: > 0 and var length } ? (ulong)length : 0;
			modified = entry?.Modified is { } time ? ToDisplayTime(time) : DateTimeOffset.MinValue;
		}

		public override ulong Size
			=> size;

		/// <summary>The protocol has no creation time.</summary>
		public override DateTimeOffset DateCreated
			=> DateTimeOffset.MinValue;

		public override DateTimeOffset DateModified
			=> modified;

		/// <summary>A server that reports no time sends zero, which is the start of 1970; the file manager shows an unknown time as empty.</summary>
		public static DateTimeOffset ToDisplayTime(DateTimeOffset time)
			=> time <= DateTimeOffset.UnixEpoch ? DateTimeOffset.MinValue : time;
	}
}
