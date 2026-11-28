// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Workspace.Binding;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class HostDirectoryTests
{
	[TestMethod]
	public void A_directory_finds_a_profile_by_its_identity_and_no_other()
	{
		HostProfile first = H.Host(1);
		HostProfile second = H.Host(2);
		HostDirectory directory = new([first, second]);

		Assert.AreEqual(2, directory.Count);
		Assert.IsTrue(directory.TryGet(H.G(1), out HostProfile? found1));
		Assert.AreSame(first, found1);
		Assert.IsTrue(directory.TryGet(H.G(2), out HostProfile? found2));
		Assert.AreSame(second, found2);
		Assert.IsFalse(directory.TryGet(H.G(3), out HostProfile? none));
		Assert.IsNull(none);
		Assert.IsFalse(directory.TryGet(Guid.Empty, out _));
	}

	[TestMethod]
	public void The_empty_directory_has_no_profiles()
	{
		Assert.AreEqual(0, HostDirectory.Empty.Count);
		Assert.IsFalse(HostDirectory.Empty.TryGet(H.G(1), out _));
		Assert.AreEqual(0, new HostDirectory([]).Count);
	}

	[TestMethod]
	public void A_directory_is_a_copy_of_the_list_that_it_was_made_from()
	{
		List<HostProfile> profiles = [H.Host(1)];
		HostDirectory directory = new(profiles);

		profiles.Add(H.Host(2));
		profiles.RemoveAt(0);

		Assert.AreEqual(1, directory.Count);
		Assert.IsTrue(directory.TryGet(H.G(1), out _));
		Assert.IsFalse(directory.TryGet(H.G(2), out _));
	}

	[TestMethod]
	public void Two_profiles_with_one_identity_are_refused_and_so_is_a_profile_without_one()
	{
		Assert.ThrowsExactly<ArgumentException>(() => new HostDirectory([H.Host(1), H.Host(1)]));
		Assert.ThrowsExactly<ArgumentException>(() => new HostDirectory([H.Host(1) with { Id = Guid.Empty }]));
	}

	[TestMethod]
	public void A_missing_list_and_a_missing_profile_are_refused()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => new HostDirectory(null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => new HostDirectory([H.Host(1), null!]));
	}
}
