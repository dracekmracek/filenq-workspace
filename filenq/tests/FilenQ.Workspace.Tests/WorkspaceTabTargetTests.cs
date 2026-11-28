// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Tests;

/// <summary>The parameter that a workspace tab keeps with the saved tabs: what it says, and that a text that was edited or damaged is refused and never throws.</summary>
[TestClass]
public sealed class WorkspaceTabTargetTests
{
	private static readonly Guid Workspace = new("0a1b2c3d-0000-4000-8000-0123456789ab");
	private static readonly Guid Host = new("f0e1d2c3-1111-4222-8333-ba9876543210");

	[TestMethod]
	public void A_target_that_names_nothing_is_the_default_and_its_text_is_the_version_alone()
	{
		WorkspaceTabTarget target = WorkspaceTabTarget.Default;

		Assert.AreEqual(Guid.Empty, target.Workspace);
		Assert.AreEqual(Guid.Empty, target.Host);
		Assert.IsNull(target.Title);
		Assert.AreEqual("{\"v\":1}", target.Serialize());
		Assert.AreEqual(WorkspaceTabTarget.Default, new WorkspaceTabTarget());
	}

	[TestMethod]
	public void The_text_is_exact_and_holds_only_identities_and_the_title()
	{
		WorkspaceTabTarget target = new(Workspace, Host, "Main");

		Assert.AreEqual("{\"v\":1,\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\",\"host\":\"f0e1d2c3-1111-4222-8333-ba9876543210\",\"title\":\"Main\"}", target.Serialize());
		Assert.AreEqual("{\"v\":1,\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\"}", new WorkspaceTabTarget(Workspace).Serialize());
		Assert.AreEqual("{\"v\":1,\"host\":\"f0e1d2c3-1111-4222-8333-ba9876543210\"}", new WorkspaceTabTarget(host: Host).Serialize());
		Assert.AreEqual("{\"v\":1,\"title\":\"Main\"}", new WorkspaceTabTarget(title: "Main").Serialize());
	}

	[TestMethod]
	public void Every_target_reads_back_as_it_was_written()
	{
		string[] titles = ["Main", "Servery \u010Ce\u0161tina \u65E5\u672C\u8A9E", "with \"quotes\" and \\ backslash", "emoji \U0001F600 pair"];
		Guid[] ids = [Guid.Empty, Workspace, Host];

		foreach (Guid workspace in ids)
		{
			foreach (Guid host in ids)
			{
				foreach (string? title in titles.Append(null))
				{
					WorkspaceTabTarget written = new(workspace, host, title);

					Assert.IsTrue(WorkspaceTabTarget.TryParse(written.Serialize(), out WorkspaceTabTarget? read), written.Serialize());
					Assert.AreEqual(written, read);
				}
			}
		}
	}

	[TestMethod]
	public void The_title_is_cleaned_like_the_name_of_a_workspace_and_left_out_when_nothing_is_left()
	{
		Assert.AreEqual("a b", new WorkspaceTabTarget(title: "  a\tb ").Title);
		Assert.IsNull(new WorkspaceTabTarget(title: null).Title);
		Assert.IsNull(new WorkspaceTabTarget(title: string.Empty).Title);
		Assert.IsNull(new WorkspaceTabTarget(title: "   \t ").Title);
		Assert.AreEqual(WorkspaceLimits.MaxNameLength, new WorkspaceTabTarget(title: new string('x', 500)).Title!.Length);
		Assert.AreEqual("a\uFFFDb", new WorkspaceTabTarget(title: "a" + '\uD83D' + "b").Title, "Half of a pair is replaced, and not written as another character without a word.");
		Assert.AreEqual("{\"v\":1}", new WorkspaceTabTarget(title: "  ").Serialize());
	}

	[TestMethod]
	public void A_title_with_a_pair_at_the_cut_is_cut_before_the_pair()
	{
		string title = new string('a', WorkspaceLimits.MaxNameLength - 1) + "\U0001F600" + "z";

		string kept = new WorkspaceTabTarget(title: title).Title!;

		Assert.AreEqual(new string('a', WorkspaceLimits.MaxNameLength - 1), kept);
		Assert.IsTrue(WorkspaceTabTarget.TryParse(new WorkspaceTabTarget(title: title).Serialize(), out _));
	}

	[TestMethod]
	public void A_text_of_the_limit_is_read_and_a_longer_one_is_refused_before_it_is_parsed()
	{
		string head = "{\"v\":1,\"title\":\"";
		string tail = "\"}";
		string atLimit = head + new string('a', WorkspaceTabTarget.MaxTextChars - head.Length - tail.Length) + tail;
		string overLimit = head + new string('a', WorkspaceTabTarget.MaxTextChars - head.Length - tail.Length + 1) + tail;

		Assert.AreEqual(WorkspaceTabTarget.MaxTextChars, atLimit.Length);
		Assert.IsTrue(WorkspaceTabTarget.TryParse(atLimit, out WorkspaceTabTarget? target));
		Assert.AreEqual(WorkspaceLimits.MaxNameLength, target!.Title!.Length, "A title that was written by hand is cut like any other.");
		Assert.IsFalse(WorkspaceTabTarget.TryParse(overLimit, out _));
		Assert.AreEqual(512, WorkspaceTabTarget.MaxTextChars);
	}

	[TestMethod]
	public void A_longest_target_that_this_build_writes_is_far_below_the_limit()
	{
		string longest = new WorkspaceTabTarget(Workspace, Host, new string('\u65E5', WorkspaceLimits.MaxNameLength)).Serialize();

		Assert.IsLessThan(WorkspaceTabTarget.MaxTextChars, longest.Length);
		Assert.IsTrue(WorkspaceTabTarget.TryParse(longest, out _));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\n")]
	[DataRow("not json")]
	[DataRow("null")]
	[DataRow("1")]
	[DataRow("\"text\"")]
	[DataRow("[]")]
	[DataRow("[1]")]
	[DataRow("{}")]
	[DataRow("{\"v\":1")]
	[DataRow("{\"v\":1}}")]
	[DataRow("{\"v\":1,}")]
	[DataRow("{\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\"}")]
	public void A_text_that_is_not_a_target_is_refused(string? text)
	{
		Assert.IsFalse(WorkspaceTabTarget.TryParse(text, out WorkspaceTabTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("{\"v\":0}")]
	[DataRow("{\"v\":2}")]
	[DataRow("{\"v\":-1}")]
	[DataRow("{\"v\":\"1\"}")]
	[DataRow("{\"v\":1.5}")]
	[DataRow("{\"v\":true}")]
	[DataRow("{\"v\":null}")]
	[DataRow("{\"v\":[1]}")]
	[DataRow("{\"v\":99999999999}")]
	public void A_version_that_is_not_this_one_is_refused(string text)
		=> Assert.IsFalse(WorkspaceTabTarget.TryParse(text, out _));

	[TestMethod]
	[DataRow("{\"v\":1,\"workspace\":1}")]
	[DataRow("{\"v\":1,\"workspace\":\"\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"not a guid\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"00000000-0000-0000-0000-000000000000\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"0a1b2c3d00004000800001234567 89ab\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"0a1b2c3d000040008000012345678 9ab\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"0a1b2c3d000040008000012345678 9\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"0a1b2c3d0000400080000123456789ab\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"{0a1b2c3d-0000-4000-8000-0123456789ab}\"}")]
	[DataRow("{\"v\":1,\"workspace\":\"(0a1b2c3d-0000-4000-8000-0123456789ab)\"}")]
	[DataRow("{\"v\":1,\"workspace\":[\"0a1b2c3d-0000-4000-8000-0123456789ab\"]}")]
	[DataRow("{\"v\":1,\"host\":false}")]
	[DataRow("{\"v\":1,\"host\":\"\"}")]
	[DataRow("{\"v\":1,\"host\":\"00000000-0000-0000-0000-000000000000\"}")]
	[DataRow("{\"v\":1,\"host\":{}}")]
	[DataRow("{\"v\":1,\"title\":1}")]
	[DataRow("{\"v\":1,\"title\":[\"a\"]}")]
	[DataRow("{\"v\":1,\"title\":{\"a\":1}}")]
	[DataRow("{\"v\":1,\"title\":true}")]
	public void An_identity_that_is_not_a_guid_in_its_one_form_and_a_title_that_is_not_text_are_refused(string text)
		=> Assert.IsFalse(WorkspaceTabTarget.TryParse(text, out _));

	[TestMethod]
	[DataRow("{\"v\":1,\"v\":1}")]
	[DataRow("{\"v\":1,\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\",\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\"}")]
	[DataRow("{\"v\":1,\"title\":\"a\",\"title\":\"b\"}")]
	[DataRow("{\"v\":1,\"host\":\"f0e1d2c3-1111-4222-8333-ba9876543210\",\"host\":\"f0e1d2c3-1111-4222-8333-ba9876543210\"}")]
	public void A_member_that_is_given_twice_makes_the_text_unreadable(string text)
		=> Assert.IsFalse(WorkspaceTabTarget.TryParse(text, out _));

	[TestMethod]
	public void A_title_that_is_half_of_a_surrogate_pair_makes_the_text_unreadable_and_never_throws()
	{
		Assert.IsFalse(WorkspaceTabTarget.TryParse("{\"v\":1,\"title\":\"a\\ud83db\"}", out _));
		Assert.IsFalse(WorkspaceTabTarget.TryParse("{\"v\":1,\"title\":\"\\ude00\"}", out _));
		Assert.IsFalse(WorkspaceTabTarget.TryParse("{\"v\":1,\"workspace\":\"\\ud83d\"}", out _));
		Assert.IsFalse(WorkspaceTabTarget.TryParse("{\"v\":1,\"\\ud83d\":1}", out _), "A name of a member that is half of a pair.");
		Assert.IsTrue(WorkspaceTabTarget.TryParse("{\"v\":1,\"title\":\"a\\ud83d\\ude00b\"}", out WorkspaceTabTarget? target), "A whole pair is text.");
		Assert.AreEqual("a\U0001F600b", target!.Title);
	}

	[TestMethod]
	public void A_member_that_is_not_known_is_left_out_so_that_a_newer_build_may_add_one()
	{
		Assert.IsTrue(WorkspaceTabTarget.TryParse("{\"v\":1,\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\",\"future\":{\"a\":[1,2]},\"zoom\":3}", out WorkspaceTabTarget? target));
		Assert.AreEqual(new WorkspaceTabTarget(Workspace), target);
	}

	[TestMethod]
	public void White_space_around_and_inside_the_text_and_capital_letters_in_an_identity_are_read()
	{
		Assert.IsTrue(WorkspaceTabTarget.TryParse("  \n{ \"v\" : 1 ,\n \"workspace\" : \"0A1B2C3D-0000-4000-8000-0123456789AB\" }\n ", out WorkspaceTabTarget? target));
		Assert.AreEqual(Workspace, target!.Workspace);
		Assert.AreEqual("{\"v\":1,\"workspace\":\"0a1b2c3d-0000-4000-8000-0123456789ab\"}", target.Serialize(), "It is written in the one form.");
	}

	[TestMethod]
	public void A_target_that_a_person_wrote_without_a_workspace_or_a_host_is_the_default_and_null_is_the_same_as_nothing()
	{
		Assert.IsTrue(WorkspaceTabTarget.TryParse("{\"v\":1}", out WorkspaceTabTarget? target));
		Assert.AreEqual(WorkspaceTabTarget.Default, target);
		Assert.IsTrue(WorkspaceTabTarget.TryParse("{\"v\":1,\"workspace\":null,\"host\":null,\"title\":null}", out target));
		Assert.AreEqual(WorkspaceTabTarget.Default, target);
		Assert.IsTrue(WorkspaceTabTarget.TryParse("{\"v\":1,\"title\":\"\"}", out target), "A title of nothing is no title.");
		Assert.AreEqual(WorkspaceTabTarget.Default, target);
	}

	[TestMethod]
	public void Texts_of_every_odd_kind_are_read_or_refused_and_never_throw()
	{
		Random random = new(20261128);
		string[] pieces =
		[
			"{", "}", "[", "]", "\"", ":", ",", "v", "1", "workspace", "host", "title", "0a1b2c3d-0000-4000-8000-0123456789ab", "\\u", "\\ud83d", "\\ude00", "null", "true", " ", "\n", "\u00E9", "\U0001F600", "99999999999999999999", "-", ".", "e5",
		];

		for (int run = 0; run < 5000; run++)
		{
			StringBuilder text = new();
			int count = random.Next(0, 24);

			for (int index = 0; index < count; index++)
				text.Append(pieces[random.Next(pieces.Length)]);

			try
			{
				if (WorkspaceTabTarget.TryParse(text.ToString(), out WorkspaceTabTarget? target))
				{
					Assert.IsNotNull(target);
					Assert.IsTrue(WorkspaceTabTarget.TryParse(target.Serialize(), out WorkspaceTabTarget? again), "What is written is read.");
					Assert.AreEqual(target, again);
				}
			}
			catch (Exception ex) when (ex is not AssertFailedException)
			{
				Assert.Fail($"Run {run} threw {ex.GetType().Name} for: {text}");
			}
		}
	}

	[TestMethod]
	public void Bytes_of_every_odd_kind_read_as_text_are_read_or_refused_and_never_throw()
	{
		Random random = new(7);

		for (int run = 0; run < 2000; run++)
		{
			byte[] bytes = new byte[random.Next(0, 200)];
			random.NextBytes(bytes);

			try
			{
				_ = WorkspaceTabTarget.TryParse(Encoding.UTF8.GetString(bytes), out _);
			}
			catch (Exception ex)
			{
				Assert.Fail($"Run {run} threw {ex.GetType().Name}.");
			}
		}
	}

	[TestMethod]
	public void Two_targets_with_the_same_parts_are_the_same_target()
	{
		Assert.AreEqual(new WorkspaceTabTarget(Workspace, Host, "a"), new WorkspaceTabTarget(Workspace, Host, "a"));
		Assert.AreNotEqual(new WorkspaceTabTarget(Workspace, Host, "a"), new WorkspaceTabTarget(Workspace, Host, "b"));
		Assert.AreNotEqual(new WorkspaceTabTarget(Workspace, Host), new WorkspaceTabTarget(Workspace));
		Assert.AreNotEqual(new WorkspaceTabTarget(Workspace, Host), new WorkspaceTabTarget(host: Host));
	}
}
