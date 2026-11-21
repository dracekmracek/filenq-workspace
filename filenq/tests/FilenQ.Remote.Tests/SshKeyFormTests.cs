// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;

namespace FilenQ.Remote.Tests;

/// <summary>The form of the key generator without a screen: what it proposes, what it refuses and in which order. Pure logic: no disk, no clock.</summary>
[TestClass]
public sealed class SshKeyFormTests
{
	private static readonly string Folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "filenq-keys-form"));

	[TestMethod]
	public void A_new_form_proposes_an_Ed25519_key_with_the_name_that_ssh_keygen_proposes_and_no_passphrase()
	{
		SshKeyForm form = new();

		Assert.AreEqual(SshKeyKind.Ed25519, form.Kind);
		Assert.AreEqual("id_ed25519", form.FileName);
		Assert.AreEqual(string.Empty, form.Comment);
		Assert.AreEqual(string.Empty, form.Passphrase);
		Assert.AreEqual(string.Empty, form.PassphraseRepeat);
		Assert.IsNull(form.ChosenPassphrase);
		Assert.IsNull(form.Folder);
		Assert.IsNull(form.FileNameProblem);
	}

	[TestMethod]
	[DataRow(SshKeyKind.Ed25519, "id_ed25519")]
	[DataRow(SshKeyKind.Rsa3072, "id_rsa")]
	[DataRow(SshKeyKind.Rsa4096, "id_rsa")]
	[DataRow(SshKeyKind.EcdsaP256, "id_ecdsa")]
	[DataRow(SshKeyKind.EcdsaP384, "id_ecdsa")]
	[DataRow(SshKeyKind.EcdsaP521, "id_ecdsa")]
	public void The_name_follows_the_kind_until_a_name_is_typed_and_then_it_stays(SshKeyKind kind, string proposed)
	{
		SshKeyForm form = new() { Kind = kind };

		Assert.AreEqual(proposed, form.FileName);

		SshKeyKind other = kind is SshKeyKind.Ed25519 ? SshKeyKind.Rsa4096 : SshKeyKind.Ed25519;
		form.Kind = other;

		Assert.AreEqual(SshKeyGenerator.DefaultFileName(other), form.FileName, "the proposal follows the kind");

		form.FileName = "work_key";
		form.Kind = kind;

		Assert.AreEqual("work_key", form.FileName, "a typed name stays when the kind changes");
		Assert.AreEqual(kind, form.Kind);
	}

	[TestMethod]
	public void A_name_that_is_typed_empty_is_a_name_and_a_problem_and_no_longer_the_proposal()
	{
		SshKeyForm form = new() { Folder = Folder };

		form.FileName = string.Empty;

		Assert.AreEqual(string.Empty, form.FileName);
		Assert.AreEqual(SshKeyFileNameProblem.Empty, form.FileNameProblem);
		Assert.AreEqual(SshKeyFormProblem.FileName, form.Check());

		form.FileName = null!;

		Assert.AreEqual(string.Empty, form.FileName, "nothing is the same as an empty name");
	}

	[TestMethod]
	public void A_kind_that_does_not_exist_is_refused()
	{
		SshKeyForm form = new();

		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => form.Kind = (SshKeyKind)99);
		Assert.AreEqual(SshKeyKind.Ed25519, form.Kind, "the kind is as it was");
	}

	[TestMethod]
	public void A_form_that_is_filled_in_has_no_problem()
	{
		SshKeyForm form = Valid();

		Assert.AreEqual(SshKeyFormProblem.None, form.Check());

		form.Passphrase = "five5";
		form.PassphraseRepeat = "five5";

		Assert.AreEqual(SshKeyFormProblem.None, form.Check(), "a passphrase of the shortest length");
		Assert.AreEqual("five5", form.ChosenPassphrase);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("relative/folder")]
	[DataRow("keys")]
	public void Without_a_full_path_to_a_folder_there_is_nowhere_to_save_the_key(string? folder)
	{
		SshKeyForm form = Valid();

		form.Folder = folder;

		Assert.AreEqual(SshKeyFormProblem.NoFolder, form.Check());
	}

	[TestMethod]
	[DataRow("", SshKeyFileNameProblem.Empty)]
	[DataRow("   ", SshKeyFileNameProblem.Empty)]
	[DataRow("..", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("sub/key", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("id:rsa", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("key.", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("CON", SshKeyFileNameProblem.ReservedName)]
	[DataRow("work.pub", SshKeyFileNameProblem.LooksLikePublicKey)]
	public void A_name_that_the_file_check_refuses_is_a_problem_with_the_reason_of_the_check(string name, SshKeyFileNameProblem reason)
	{
		SshKeyForm form = Valid();

		form.FileName = name;

		Assert.AreEqual(SshKeyFormProblem.FileName, form.Check());
		Assert.AreEqual(reason, form.FileNameProblem);
		Assert.AreEqual(SshKeyFiles.CheckFileName(name), form.FileNameProblem, "the form says what the check says");
	}

	[TestMethod]
	public void A_comment_may_be_as_long_as_a_key_can_carry_and_not_longer()
	{
		SshKeyForm form = Valid();

		form.Comment = new string('c', 255);
		Assert.AreEqual(SshKeyFormProblem.None, form.Check());

		form.Comment = new string('c', 256);
		Assert.AreEqual(SshKeyFormProblem.CommentTooLong, form.Check());
	}

	[TestMethod]
	[DataRow("two\nlines")]
	[DataRow("tab\there")]
	[DataRow("nul\0")]
	[DataRow("\u007f")]
	public void A_comment_with_a_control_character_is_refused(string comment)
	{
		SshKeyForm form = Valid();

		form.Comment = comment;

		Assert.AreEqual(SshKeyFormProblem.CommentHasControlCharacter, form.Check());
	}

	[TestMethod]
	public void A_comment_with_letters_of_any_script_and_blanks_is_fine()
	{
		SshKeyForm form = Valid();

		form.Comment = "ýžčř 日本語 my laptop";

		Assert.AreEqual(SshKeyFormProblem.None, form.Check());
	}

	[TestMethod]
	[DataRow("a")]
	[DataRow("four")]
	public void A_passphrase_that_is_too_short_is_refused_also_when_it_was_typed_twice(string passphrase)
	{
		SshKeyForm form = Valid();

		form.Passphrase = passphrase;
		form.PassphraseRepeat = passphrase;

		Assert.AreEqual(SshKeyFormProblem.PassphraseTooShort, form.Check());
		Assert.AreEqual(passphrase, form.ChosenPassphrase, "what was typed is what is chosen, however short; the check is what says that it will not do");
	}

	[TestMethod]
	public void A_passphrase_must_be_typed_twice_the_same_and_the_blank_is_a_letter_of_it()
	{
		SshKeyForm form = Valid();

		form.Passphrase = "correct horse";
		form.PassphraseRepeat = "correct horse ";
		Assert.AreEqual(SshKeyFormProblem.PassphraseDiffers, form.Check());

		form.PassphraseRepeat = "Correct horse";
		Assert.AreEqual(SshKeyFormProblem.PassphraseDiffers, form.Check(), "the case counts");

		form.PassphraseRepeat = string.Empty;
		Assert.AreEqual(SshKeyFormProblem.PassphraseDiffers, form.Check(), "the repetition is not optional");

		form.PassphraseRepeat = "correct horse";
		Assert.AreEqual(SshKeyFormProblem.None, form.Check());
		Assert.AreEqual("correct horse", form.ChosenPassphrase);
	}

	[TestMethod]
	public void A_repetition_without_a_passphrase_is_not_the_same_as_none()
	{
		SshKeyForm form = Valid();

		form.PassphraseRepeat = "something";

		Assert.AreEqual(SshKeyFormProblem.PassphraseDiffers, form.Check());
		Assert.IsNull(form.ChosenPassphrase);
	}

	[TestMethod]
	public void The_form_names_the_first_problem_in_the_order_it_asks_for_things()
	{
		SshKeyForm form = new()
		{
			Folder = null,
			FileName = "bad:name",
			Comment = new string('c', 300),
			Passphrase = "abc",
			PassphraseRepeat = "xyz",
		};

		SshKeyFormProblem[] seen = new SshKeyFormProblem[6];
		seen[0] = form.Check();

		form.Folder = Folder;
		seen[1] = form.Check();

		form.FileName = "good";
		seen[2] = form.Check();

		form.Comment = "line\nbreak";
		seen[3] = form.Check();

		form.Comment = "ok";
		seen[4] = form.Check();

		form.Passphrase = "abcde";
		seen[5] = form.Check();

		CollectionAssert.AreEqual(
			new[]
			{
				SshKeyFormProblem.NoFolder,
				SshKeyFormProblem.FileName,
				SshKeyFormProblem.CommentTooLong,
				SshKeyFormProblem.CommentHasControlCharacter,
				SshKeyFormProblem.PassphraseTooShort,
				SshKeyFormProblem.PassphraseDiffers,
			},
			seen);
	}

	[TestMethod]
	public void A_free_name_is_the_name_itself_and_otherwise_the_name_with_the_first_number_that_is_free()
	{
		SshKeyForm form = new();
		HashSet<string> taken = [];

		Assert.AreEqual("id_ed25519", form.FreeFileName(taken.Contains));

		_ = taken.Add("id_ed25519");
		Assert.AreEqual("id_ed25519_2", form.FreeFileName(taken.Contains), "the private file is there");

		_ = taken.Remove("id_ed25519");
		_ = taken.Add("id_ed25519.pub");
		Assert.AreEqual("id_ed25519_2", form.FreeFileName(taken.Contains), "the public file alone is in the way too");

		_ = taken.Add("id_ed25519");
		_ = taken.Add("id_ed25519_2");
		Assert.AreEqual("id_ed25519_3", form.FreeFileName(taken.Contains), "a number that is taken is skipped");

		_ = taken.Remove("id_ed25519_2");
		_ = taken.Add("id_ed25519_2.pub");
		Assert.AreEqual("id_ed25519_3", form.FreeFileName(taken.Contains), "also by its public file");

		form.FileName = "work";
		Assert.AreEqual("work", form.FreeFileName(taken.Contains), "it starts from the name that is typed");
		Assert.AreEqual("work", form.FileName, "the form itself is not changed");
	}

	[TestMethod]
	public void When_all_the_numbers_are_taken_the_name_comes_back_and_the_number_one_thousand_is_the_last_that_is_tried()
	{
		SshKeyForm form = new();
		List<string> asked = [];

		string name = form.FreeFileName(candidate =>
		{
			asked.Add(candidate);
			return true;
		});

		Assert.AreEqual("id_ed25519", name, "the name comes back and saving it fails without replacing anything");
		Assert.HasCount(1000, asked, "the name, and the numbers from 2 to 1000");
		Assert.AreEqual("id_ed25519", asked[0]);
		Assert.AreEqual("id_ed25519_2", asked[1]);
		Assert.AreEqual("id_ed25519_1000", asked[^1]);

		Assert.AreEqual("id_ed25519_1000", form.FreeFileName(candidate => candidate is not ("id_ed25519_1000" or "id_ed25519_1000.pub")), "the number 1000 can still be the free one");
		Assert.AreEqual("id_ed25519", form.FreeFileName(candidate => candidate is not "id_ed25519_1000"), "a number whose private file is free but whose public file is not does not count");
		Assert.ThrowsExactly<ArgumentNullException>(() => form.FreeFileName(null!));
	}

	[TestMethod]
	public void The_default_comment_is_the_user_at_the_computer_without_control_characters_and_not_too_long()
	{
		Assert.AreEqual("alice@workstation", SshKeyForm.DefaultComment("alice", "workstation"));
		Assert.AreEqual("alice@work station", SshKeyForm.DefaultComment("  alice ", " work station "));
		Assert.AreEqual("alice@pc", SshKeyForm.DefaultComment("ali\nce", "p\tc"));
		Assert.AreEqual("alice", SshKeyForm.DefaultComment("alice", null));
		Assert.AreEqual("alice", SshKeyForm.DefaultComment("alice", " \n "));
		Assert.AreEqual("workstation", SshKeyForm.DefaultComment(null, "workstation"));
		Assert.AreEqual(string.Empty, SshKeyForm.DefaultComment(null, null));
		Assert.AreEqual(string.Empty, SshKeyForm.DefaultComment("\u0001", "\u0002"));

		string longest = SshKeyForm.DefaultComment(new string('u', 200), new string('m', 200));

		Assert.AreEqual(255, longest.Length);
		Assert.StartsWith(new string('u', 200) + "@", longest, StringComparison.Ordinal);
		Assert.AreEqual(string.Empty, new SshKeyForm().Comment, "the form itself starts without a comment: the screen proposes one");
	}

	[TestMethod]
	public void The_default_comment_of_this_computer_is_a_comment_that_the_generator_accepts()
	{
		string comment = SshKeyForm.DefaultComment();

		Assert.AreEqual(SshKeyForm.DefaultComment(Environment.UserName, Environment.MachineName), comment, "the user and the computer that this runs on, and nobody else");
		Assert.IsLessThanOrEqualTo(SshKeyGenerator.MaxCommentLength, comment.Length);
		Assert.IsFalse(comment.Any(char.IsControl));
	}

	private static SshKeyForm Valid()
		=> new() { Folder = Folder, Comment = "alice@workstation" };
}
