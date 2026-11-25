// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles.Sync;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>The masks that leave entries out of a synchronization: what they match and what they refuse to be.</summary>
[TestClass]
public sealed class SyncMaskTests
{
	[TestMethod]
	[DataRow("*.tmp", "a.tmp", true)]
	[DataRow("*.tmp", "A.TMP", true, DisplayName = "case does not matter")]
	[DataRow("*.tmp", ".tmp", true, DisplayName = "a star may be nothing")]
	[DataRow("*.tmp", "a.tmpx", false)]
	[DataRow("*.tmp", "tmp", false)]
	[DataRow("Thumbs.db", "thumbs.DB", true)]
	[DataRow("Thumbs.db", "Thumbs.dbx", false)]
	[DataRow("Thumbs.db", "xThumbs.db", false)]
	[DataRow("?.txt", "a.txt", true)]
	[DataRow("?.txt", "ab.txt", false)]
	[DataRow("?.txt", ".txt", false)]
	[DataRow("a*b", "ab", true)]
	[DataRow("a*b", "axxb", true)]
	[DataRow("a*b", "axxbc", false)]
	[DataRow("a*b", "a/b", false, DisplayName = "a star does not cross a slash")]
	[DataRow("a?b", "a/b", false, DisplayName = "a question mark is not a slash")]
	[DataRow("a**b", "a/x/b", true, DisplayName = "two stars cross slashes")]
	[DataRow("a**b", "ab", true)]
	[DataRow("docs/*.log", "docs/x.log", true)]
	[DataRow("docs/*.log", "docs/sub/x.log", false)]
	[DataRow("docs/**/x.log", "docs/sub/deeper/x.log", true)]
	[DataRow("docs/**/x.log", "docs/x.log", false, DisplayName = "the slashes of the mask are slashes of the path")]
	[DataRow("é*", "É.txt", true, DisplayName = "case of letters of other scripts too")]
	[DataRow("*", "anything", true)]
	[DataRow("*", "", true)]
	[DataRow("a", "", false)]
	public void A_mask_covers_the_whole_text_and_ignores_case(string mask, string text, bool expected)
		=> Assert.AreEqual(expected, SyncMasks.Compile(mask).Matches(text));

	[TestMethod]
	[Timeout(10_000)]
	public void A_mask_with_many_stars_cannot_make_the_match_slow()
	{
		SyncMask mask = SyncMasks.Compile("*a*a*a*a*a*a*a*a*a*a*a*a*a*b");

		Assert.IsFalse(mask.Matches(new string('a', 4000)));
		Assert.IsTrue(mask.Matches(new string('a', 4000) + "b"));
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("/")]
	[DataRow("//")]
	[DataRow("a\0b")]
	public void A_mask_that_is_empty_or_holds_a_nul_is_refused(string mask)
		=> _ = Assert.Throws<ArgumentException>(() => SyncMasks.Compile(mask));

	[TestMethod]
	public void A_mask_that_is_too_long_is_refused_and_one_at_the_limit_is_not()
	{
		_ = SyncMasks.Compile(new string('a', SyncOptions.MaxMaskLength));

		_ = Assert.Throws<ArgumentException>(() => SyncMasks.Compile(new string('a', SyncOptions.MaxMaskLength + 1)));
	}

	[TestMethod]
	public void Too_many_masks_are_refused_and_the_limit_is_not()
	{
		SyncMasks.Validate([.. Enumerable.Repeat("a", SyncOptions.MaxMasks)]);

		_ = Assert.Throws<ArgumentException>(() => SyncMasks.Validate([.. Enumerable.Repeat("a", SyncOptions.MaxMasks + 1)]));
	}

	[TestMethod]
	public void A_mask_without_a_slash_is_matched_against_the_name_at_any_depth()
	{
		SyncMaskSet masks = SyncMasks.Parse(["*.tmp"]);

		Assert.IsTrue(masks.IsExcluded("x.tmp", "x.tmp", isDirectory: false));
		Assert.IsTrue(masks.IsExcluded("a/b/x.tmp", "x.tmp", isDirectory: false));
		Assert.IsTrue(masks.IsExcluded("a.tmp", "a.tmp", isDirectory: true), "a folder with such a name is left out as well");
		Assert.IsFalse(masks.IsExcluded("a/x.txt", "x.txt", isDirectory: false));
	}

	[TestMethod]
	public void A_mask_that_ends_in_a_slash_is_for_folders_only()
	{
		SyncMaskSet masks = SyncMasks.Parse(["build/"]);

		Assert.IsTrue(masks.IsExcluded("build", "build", isDirectory: true));
		Assert.IsTrue(masks.IsExcluded("a/b/build", "build", isDirectory: true));
		Assert.IsFalse(masks.IsExcluded("build", "build", isDirectory: false), "a file named like the folder stays");
	}

	[TestMethod]
	public void A_mask_with_a_slash_is_a_path_from_the_synchronized_folder()
	{
		SyncMaskSet masks = SyncMasks.Parse(["docs/*.log", "/cache"]);

		Assert.IsTrue(masks.IsExcluded("docs/x.log", "x.log", isDirectory: false));
		Assert.IsFalse(masks.IsExcluded("other/docs/x.log", "x.log", isDirectory: false), "the path starts at the synchronized folder");
		Assert.IsFalse(masks.IsExcluded("docs/sub/x.log", "x.log", isDirectory: false));
		Assert.IsTrue(masks.IsExcluded("cache", "cache", isDirectory: true), "a leading slash anchors the mask at the synchronized folder");
		Assert.IsFalse(masks.IsExcluded("a/cache", "cache", isDirectory: true));
	}

	[TestMethod]
	public void Any_of_the_masks_leaves_an_entry_out_and_none_leaves_everything_in()
	{
		SyncMaskSet masks = SyncMasks.Parse(["*.tmp", "Thumbs.db"]);

		Assert.IsTrue(masks.IsExcluded("a/Thumbs.db", "Thumbs.db", isDirectory: false));
		Assert.IsTrue(masks.IsExcluded("a.tmp", "a.tmp", isDirectory: false));
		Assert.IsFalse(masks.IsExcluded("a.txt", "a.txt", isDirectory: false));
		Assert.IsFalse(SyncMaskSet.Empty.IsExcluded("a.tmp", "a.tmp", isDirectory: false));
	}
}
