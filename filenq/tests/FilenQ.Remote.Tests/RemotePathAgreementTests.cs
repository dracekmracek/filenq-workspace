// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Ftp;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The three path helpers (the neutral one, and one each for SFTP and FTP) are written side by side, because each library stands on its own. What they have in common must stay the same, so
/// that a path means the same to the file manager whichever protocol it is on. These tests feed them the same generated paths and compare. What a protocol adds (the stricter names of FTP, the
/// absolute paths and the length limits that the checks of a session ask for) is deliberately not compared.
/// </summary>
[TestClass]
public sealed class RemotePathAgreementTests
{
	private const int GeneratedPaths = 4000;

	private static readonly string[] Pieces =
	[
		"/", "/", "//", ".", "..", "a", "b", "ab", "x y", "~", "-", "é", "\U0001F600", "\\", " ", "\0", "\n", "\u2028",
	];

	private static readonly string[] NameBoundaries =
	[
		new('a', 254),
		new('a', 255),
		new('a', 256),
		string.Concat(Enumerable.Repeat("é", 127)),
		string.Concat(Enumerable.Repeat("é", 127)) + "a",
		string.Concat(Enumerable.Repeat("é", 128)),
		"\U0001F600" + new string('a', 251),
		"\U0001F600" + new string('a', 252),
	];

	private static List<string> Samples { get; } = Generate();

	[TestMethod]
	public void The_limits_and_the_root_are_the_same()
	{
		Assert.HasCount(1, new HashSet<int> { RemotePaths.MaxPathBytes, SftpPath.MaxPathBytes, FtpPath.MaxPathBytes }, "the longest path");
		Assert.HasCount(1, new HashSet<int> { RemotePaths.MaxNameBytes, SftpPath.MaxNameBytes, FtpPath.MaxNameBytes }, "the longest name");
		Assert.HasCount(1, new HashSet<string> { RemotePaths.Root, SftpPath.Root, FtpPath.Root }, "the root");
	}

	[TestMethod]
	public void The_samples_cover_what_they_are_meant_to_cover()
	{
		Assert.IsGreaterThanOrEqualTo(GeneratedPaths, Samples.Count);
		Assert.Contains("", Samples, StringComparer.Ordinal);
		Assert.Contains("/", Samples, StringComparer.Ordinal);
		Assert.IsTrue(Samples.Any(static s => s.Contains("//", StringComparison.Ordinal)), "repeated separators");
		Assert.IsTrue(Samples.Any(static s => s.Contains("/./", StringComparison.Ordinal)), "dot segments");
		Assert.IsTrue(Samples.Any(static s => s.Contains("/../", StringComparison.Ordinal)), "dot-dot segments");
		Assert.IsTrue(Samples.Any(static s => s.Contains('\0', StringComparison.Ordinal)), "NUL");
		Assert.IsTrue(Samples.Any(static s => s.StartsWith('/')), "absolute paths");
		Assert.IsTrue(Samples.Any(static s => s.Length > 0 && s[0] != '/'), "relative paths");
	}

	[TestMethod]
	public void A_path_is_read_the_same_way_by_all_three()
	{
		List<string> disagreements = [];

		foreach (string path in Samples)
		{
			Compare("Normalize", path, RemotePaths.Normalize, SftpPath.Normalize, FtpPath.Normalize, disagreements);
			Compare("IsAbsolute", path, RemotePaths.IsAbsolute, SftpPath.IsAbsolute, FtpPath.IsAbsolute, disagreements);
			Compare("GetParent", path, RemotePaths.GetParent, SftpPath.GetParent, FtpPath.GetParent, disagreements);
			Compare("GetName", path, RemotePaths.GetName, SftpPath.GetName, FtpPath.GetName, disagreements);
		}

		Assert.IsEmpty(disagreements, string.Join(Environment.NewLine, disagreements.Take(10)));
	}

	[TestMethod]
	public void The_neutral_and_the_SFTP_helper_agree_which_names_are_valid_and_FTP_accepts_fewer()
	{
		List<string> disagreements = [];

		foreach (string name in Samples.Concat(NameBoundaries))
		{
			bool neutral = RemotePaths.IsValidName(name);
			bool sftp = SftpPath.IsValidName(name);
			bool ftp = FtpPath.IsValidName(name);

			if (neutral != sftp)
				disagreements.Add($"IsValidName({Show(name)}): neutral={neutral}, sftp={sftp}");

			if (ftp && !neutral)
				disagreements.Add($"IsValidName({Show(name)}): ftp accepts what neutral refuses");
		}

		Assert.IsEmpty(disagreements, string.Join(Environment.NewLine, disagreements.Take(10)));
		Assert.IsFalse(RemotePaths.IsValidName(null));
		Assert.IsFalse(SftpPath.IsValidName(null));
		Assert.IsFalse(FtpPath.IsValidName(null));
	}

	[TestMethod]
	public void The_boundary_of_a_name_is_in_the_same_place_for_all_three()
	{
		Assert.AreEqual(254, Encoding.UTF8.GetByteCount(NameBoundaries[0]));

		foreach (string name in NameBoundaries)
		{
			bool expected = Encoding.UTF8.GetByteCount(name) <= RemotePaths.MaxNameBytes;

			Assert.AreEqual(expected, RemotePaths.IsValidName(name), $"neutral: {Encoding.UTF8.GetByteCount(name)} bytes");
			Assert.AreEqual(expected, SftpPath.IsValidName(name), $"sftp: {Encoding.UTF8.GetByteCount(name)} bytes");
			Assert.AreEqual(expected, FtpPath.IsValidName(name), $"ftp: {Encoding.UTF8.GetByteCount(name)} bytes");
		}
	}

	[TestMethod]
	public void A_name_that_the_protocol_helpers_take_is_appended_in_the_same_way_by_the_neutral_one()
	{
		List<string> disagreements = [];
		string[] names = [.. Samples.Where(static s => s.Length < 12)];

		for (int i = 0; i < Samples.Count; i++)
		{
			string directory = Samples[i];
			string name = names[i % names.Length];

			string? sftp = Try(() => SftpPath.Combine(directory, name));
			string? ftp = Try(() => FtpPath.Combine(directory, name));
			string? neutral = Try(() => RemotePaths.Combine(directory, name));

			if (sftp is not null && sftp != neutral)
				disagreements.Add($"Combine({Show(directory)}, {Show(name)}): neutral={Show(neutral)}, sftp={Show(sftp)}");

			if (ftp is not null && ftp != neutral)
				disagreements.Add($"Combine({Show(directory)}, {Show(name)}): neutral={Show(neutral)}, ftp={Show(ftp)}");

			if (sftp is not null && ftp is not null && sftp != ftp)
				disagreements.Add($"Combine({Show(directory)}, {Show(name)}): sftp={Show(sftp)}, ftp={Show(ftp)}");
		}

		Assert.IsEmpty(disagreements, string.Join(Environment.NewLine, disagreements.Take(10)));
	}

	[TestMethod]
	public void A_missing_path_is_refused_in_the_same_way_by_all_three()
	{
		Assert.Throws<ArgumentNullException>(() => RemotePaths.Normalize(null!));
		Assert.Throws<ArgumentNullException>(() => SftpPath.Normalize(null!));
		Assert.Throws<ArgumentNullException>(() => FtpPath.Normalize(null!));
		Assert.Throws<ArgumentNullException>(() => RemotePaths.IsAbsolute(null!));
		Assert.Throws<ArgumentNullException>(() => SftpPath.IsAbsolute(null!));
		Assert.Throws<ArgumentNullException>(() => FtpPath.IsAbsolute(null!));
		Assert.Throws<ArgumentNullException>(() => RemotePaths.GetParent(null!));
		Assert.Throws<ArgumentNullException>(() => SftpPath.GetParent(null!));
		Assert.Throws<ArgumentNullException>(() => FtpPath.GetParent(null!));
		Assert.Throws<ArgumentNullException>(() => RemotePaths.GetName(null!));
		Assert.Throws<ArgumentNullException>(() => SftpPath.GetName(null!));
		Assert.Throws<ArgumentNullException>(() => FtpPath.GetName(null!));
		Assert.Throws<ArgumentNullException>(() => RemotePaths.Combine(null!, "a"));
		Assert.Throws<ArgumentNullException>(() => SftpPath.Combine(null!, "a"));
		Assert.Throws<ArgumentNullException>(() => FtpPath.Combine(null!, "a"));
	}

	private static void Compare<T>(string what, string input, Func<string, T> neutral, Func<string, T> sftp, Func<string, T> ftp, List<string> disagreements)
	{
		string fromNeutral = Outcome(neutral, input);
		string fromSftp = Outcome(sftp, input);
		string fromFtp = Outcome(ftp, input);

		if (fromNeutral != fromSftp || fromNeutral != fromFtp)
			disagreements.Add($"{what}({Show(input)}): neutral={fromNeutral}, sftp={fromSftp}, ftp={fromFtp}");
	}

	private static string Outcome<T>(Func<string, T> function, string input)
	{
		try
		{
			return Show(function(input));
		}
		catch (Exception ex)
		{
			return "throws " + ex.GetType().Name;
		}
	}

	private static string? Try(Func<string> function)
	{
		try
		{
			return function();
		}
		catch (ArgumentException)
		{
			return null;
		}
	}

	private static string Show(object? value)
		=> value switch
		{
			null => "null",
			string text => "\"" + text.Replace("\0", "\\0", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\u2028", "\\u2028", StringComparison.Ordinal) + "\"",
			_ => value.ToString() ?? "null",
		};

	private static List<string> Generate()
	{
		List<string> samples = ["", "/", "//", ".", "..", "./", "/.", "/..", "a", "/a", "a/", "/a/", "a//b", "/a/./b/../c", "...", "/ ", " /", "\\", "/a\\b"];
		Random random = new(20260124);

		while (samples.Count < GeneratedPaths)
		{
			StringBuilder path = new();
			int count = random.Next(1, 9);

			for (int i = 0; i < count; i++)
				_ = path.Append(Pieces[random.Next(Pieces.Length)]);

			samples.Add(path.ToString());
		}

		return samples;
	}
}
