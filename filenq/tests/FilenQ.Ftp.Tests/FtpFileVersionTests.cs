// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpFileVersionTests
{
	private static readonly DateTimeOffset s_time = new(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);

	private static FtpEntry Entry(long? size, DateTimeOffset? modified, bool exact)
		=> new() { Name = "a.bin", FullPath = "/a.bin", Kind = FtpEntryKind.File, Size = size, Modified = modified, IsModifiedExact = exact };

	[TestMethod]
	public void A_listing_with_a_size_and_a_time_gives_a_version_that_says_how_far_it_can_be_trusted()
	{
		Assert.AreEqual(new FtpFileVersion(10, s_time, IsExact: true), FtpFileVersion.Of(Entry(10, s_time, exact: true)));
		Assert.AreEqual(new FtpFileVersion(10, s_time, IsExact: false), FtpFileVersion.Of(Entry(10, s_time, exact: false)));
	}

	[TestMethod]
	public void A_listing_without_a_size_or_without_a_time_gives_no_version()
	{
		Assert.IsNull(FtpFileVersion.Of(Entry(null, s_time, exact: true)));
		Assert.IsNull(FtpFileVersion.Of(Entry(10, null, exact: true)));
		Assert.IsNull(FtpFileVersion.Of(Entry(null, null, exact: false)));
	}

	[TestMethod]
	public void A_missing_listing_is_refused()
		=> Assert.Throws<ArgumentNullException>(() => FtpFileVersion.Of(null!));

	[TestMethod]
	public void The_same_size_and_time_of_the_same_kind_match()
		=> Assert.IsTrue(new FtpFileVersion(10, s_time, true).Matches(new FtpFileVersion(10, s_time, true)));

	[TestMethod]
	public void The_same_instant_in_another_offset_matches()
		=> Assert.IsTrue(new FtpFileVersion(10, s_time, true).Matches(new FtpFileVersion(10, s_time.ToOffset(TimeSpan.FromHours(5)), true)));

	[TestMethod]
	public void Another_size_does_not_match()
		=> Assert.IsFalse(new FtpFileVersion(10, s_time, true).Matches(new FtpFileVersion(11, s_time, true)));

	[TestMethod]
	public void A_time_a_second_later_does_not_match()
		=> Assert.IsFalse(new FtpFileVersion(10, s_time, true).Matches(new FtpFileVersion(10, s_time.AddSeconds(1), true)));

	[TestMethod]
	public void A_time_that_is_exact_is_never_compared_to_one_that_is_not()
	{
		Assert.IsFalse(new FtpFileVersion(10, s_time, true).Matches(new FtpFileVersion(10, s_time, false)));
		Assert.IsFalse(new FtpFileVersion(10, s_time, false).Matches(new FtpFileVersion(10, s_time, true)));
	}
}
