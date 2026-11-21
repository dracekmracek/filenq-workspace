// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Frozen;

namespace FilenQ.Remote;

/// <summary>What opening a file that came from a server would do on this computer.</summary>
public enum RemoteOpenKind
{
	/// <summary>The program that is registered for the kind of file shows or edits it.</summary>
	Document,

	/// <summary>The file is a script: the shell would run it with an interpreter, which a person who double-clicks a file on a server does not expect. It is opened in an editor, never run.</summary>
	Script,

	/// <summary>The file is a program, an installer or a shortcut: opening it would run it, and it is not run from a server.</summary>
	Program,
}

/// <summary>
/// Which files from a server are opened as they are and which are not. A file manager that opens a file runs it when it is a program or a script; for a file on this
/// computer that is what the person asked for, but a file on a server is far more often edited than run, and what a server holds is not trusted by this computer.
/// </summary>
public static class RemoteOpenPolicy
{
	private static readonly FrozenSet<string> Programs = new[]
	{
		".exe", ".com", ".scr", ".pif", ".msi", ".msp", ".mst", ".cpl", ".msc", ".jar", ".lnk", ".url", ".appx", ".appxbundle", ".msix", ".msixbundle",
		".appinstaller", ".application", ".appref-ms", ".gadget", ".inf", ".scf", ".library-ms", ".search-ms", ".settingcontent-ms", ".theme", ".themepack",
		".diagcab", ".sct", ".dll", ".sys", ".drv", ".ocx", ".chm", ".hlp", ".rdp", ".iqy", ".slk", ".xbap",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	private static readonly FrozenSet<string> Scripts = new[]
	{
		".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".reg", ".hta", ".py", ".pyw", ".pyz",
		".pl", ".rb", ".php", ".sh", ".bash", ".zsh", ".lua", ".tcl", ".ahk", ".au3", ".wsc", ".ws", ".vb", ".msh", ".msh1", ".msh2", ".mshxml", ".msh1xml", ".msh2xml",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// What opening <paramref name="fileName"/> would do. Windows ignores dots and spaces at the end of a name and takes the last extension, so the name is read the same way
	/// (<c>setup.exe.</c> is a program, <c>setup.exe.txt</c> is a document).
	/// </summary>
	public static RemoteOpenKind Classify(string fileName)
	{
		ArgumentNullException.ThrowIfNull(fileName);

		string extension = Path.GetExtension(fileName.TrimEnd(' ', '.'));

		if (Programs.Contains(extension))
			return RemoteOpenKind.Program;

		return Scripts.Contains(extension) ? RemoteOpenKind.Script : RemoteOpenKind.Document;
	}
}
