// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Tests;

/// <summary>Which files from a server are opened as they are, which only in an editor and which not at all.</summary>
[TestClass]
public sealed class RemoteOpenPolicyTests
{
	[TestMethod]
	[DataRow("report.pdf")]
	[DataRow("notes.txt")]
	[DataRow("Makefile")]
	[DataRow("archive.tar.gz")]
	[DataRow("image.PNG")]
	[DataRow("config.json")]
	[DataRow("page.html")]
	[DataRow("sheet.xlsm")]
	[DataRow(".bashrc")]
	[DataRow(".env")]
	[DataRow("no-extension")]
	[DataRow("")]
	public void Ordinary_files_are_documents(string name)
		=> Assert.AreEqual(RemoteOpenKind.Document, RemoteOpenPolicy.Classify(name));

	[TestMethod]
	[DataRow("setup.exe")]
	[DataRow("SETUP.EXE")]
	[DataRow("tool.com")]
	[DataRow("screensaver.scr")]
	[DataRow("package.msi")]
	[DataRow("link.lnk")]
	[DataRow("site.url")]
	[DataRow("app.msix")]
	[DataRow("lib.dll")]
	[DataRow("help.chm")]
	[DataRow("session.rdp")]
	[DataRow("tool.jar")]
	public void Programs_installers_and_shortcuts_are_never_opened_from_a_server(string name)
		=> Assert.AreEqual(RemoteOpenKind.Program, RemoteOpenPolicy.Classify(name));

	[TestMethod]
	[DataRow("deploy.sh")]
	[DataRow("run.bat")]
	[DataRow("RUN.CMD")]
	[DataRow("task.ps1")]
	[DataRow("macro.vbs")]
	[DataRow("script.js")]
	[DataRow("tool.py")]
	[DataRow("add.reg")]
	[DataRow("page.hta")]
	[DataRow("job.wsf")]
	public void Scripts_are_opened_in_an_editor_and_never_run(string name)
		=> Assert.AreEqual(RemoteOpenKind.Script, RemoteOpenPolicy.Classify(name));

	[TestMethod]
	[DataRow("setup.exe.", RemoteOpenKind.Program)]
	[DataRow("setup.exe ", RemoteOpenKind.Program)]
	[DataRow("setup.exe . .", RemoteOpenKind.Program)]
	[DataRow("deploy.sh.", RemoteOpenKind.Script)]
	[DataRow("setup.exe.txt", RemoteOpenKind.Document)]
	[DataRow("setup.txt.exe", RemoteOpenKind.Program)]
	[DataRow("invoice.pdf.exe", RemoteOpenKind.Program)]
	[DataRow("invoice.pdf.lnk", RemoteOpenKind.Program)]
	[DataRow("exe", RemoteOpenKind.Document)]
	[DataRow(".exe", RemoteOpenKind.Program)]
	public void The_name_is_read_the_way_windows_reads_it(string name, RemoteOpenKind expected)
		=> Assert.AreEqual(expected, RemoteOpenPolicy.Classify(name), name);

	[TestMethod]
	public void A_missing_name_is_refused()
		=> Assert.Throws<ArgumentNullException>(() => RemoteOpenPolicy.Classify(null!));
}
