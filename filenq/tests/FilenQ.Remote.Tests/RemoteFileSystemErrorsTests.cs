// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>What a file manager makes of a failure of a remote operation. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class RemoteFileSystemErrorsTests
{
	private static readonly Dictionary<SftpFailureReason, Type> OperationDecisions = new()
	{
		[SftpFailureReason.NotFound] = typeof(FileNotFoundException),
		[SftpFailureReason.PermissionDenied] = typeof(UnauthorizedAccessException),
		[SftpFailureReason.AlreadyExists] = typeof(IOException),
		[SftpFailureReason.NotAFile] = typeof(IOException),
		[SftpFailureReason.NotADirectory] = typeof(FileNotFoundException),
		[SftpFailureReason.ConnectionLost] = typeof(IOException),
		[SftpFailureReason.OperationTimedOut] = typeof(TimeoutException),
		[SftpFailureReason.Conflict] = typeof(IOException),
		[SftpFailureReason.Unsupported] = typeof(NotSupportedException),
		[SftpFailureReason.Failure] = typeof(IOException),
	};

	private static readonly Dictionary<RemoteConnectionFailure, Type> ConnectionDecisions = new()
	{
		[RemoteConnectionFailure.InvalidProfile] = typeof(IOException),
		[RemoteConnectionFailure.NotSupported] = typeof(NotSupportedException),
		[RemoteConnectionFailure.HostKeyDeclined] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.HostKeyChanged] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.HostKeyPinMismatch] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.HostKeyStoreUnusable] = typeof(IOException),
		[RemoteConnectionFailure.SecretStoreFailed] = typeof(IOException),
		[RemoteConnectionFailure.AuthenticationFailed] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.KeyLoadFailed] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.AgentUnavailable] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.TooManyAttempts] = typeof(UnauthorizedAccessException),
		[RemoteConnectionFailure.ConnectionFailed] = typeof(IOException),
		[RemoteConnectionFailure.ConnectTimeout] = typeof(TimeoutException),
		[RemoteConnectionFailure.NoCommonAlgorithm] = typeof(NotSupportedException),
		[RemoteConnectionFailure.TerminalRefused] = typeof(NotSupportedException),
		[RemoteConnectionFailure.TunnelFailed] = typeof(IOException),
		[RemoteConnectionFailure.JumpHostFailed] = typeof(IOException),
	};

	[TestMethod]
	public void Every_reason_of_an_operation_failure_has_a_decision()
		=> CollectionAssert.AreEquivalent(Enum.GetValues<SftpFailureReason>(), OperationDecisions.Keys.ToList(), "a new reason needs a decision here and in RemoteFileSystemErrors");

	[TestMethod]
	public void Every_reason_of_a_connection_failure_has_a_decision()
		=> CollectionAssert.AreEquivalent(Enum.GetValues<RemoteConnectionFailure>(), ConnectionDecisions.Keys.ToList(), "a new reason needs a decision here and in RemoteFileSystemErrors");

	[TestMethod]
	public void An_operation_failure_becomes_the_failure_of_a_local_drive_that_means_the_same()
	{
		foreach ((SftpFailureReason reason, Type expected) in OperationDecisions)
		{
			SftpOperationException original = new(reason, $"message of {reason}", "/some/path");

			Exception result = RemoteFileSystemErrors.Translate(original);

			Assert.AreEqual(expected, result.GetType(), reason.ToString());
			Assert.AreEqual(original.Message, result.Message, $"{reason}: the words that are shown stay");
			Assert.AreSame(original, result.InnerException, $"{reason}: the original is kept");
		}
	}

	[TestMethod]
	public void A_connection_failure_becomes_the_failure_of_a_local_drive_that_means_the_same()
	{
		foreach ((RemoteConnectionFailure reason, Type expected) in ConnectionDecisions)
		{
			RemoteConnectionException original = new(reason, $"message of {reason}");

			Exception result = RemoteFileSystemErrors.Translate(original);

			Assert.AreEqual(expected, result.GetType(), reason.ToString());
			Assert.AreEqual(original.Message, result.Message, $"{reason}: the words that are shown stay");
			Assert.AreSame(original, result.InnerException, $"{reason}: the original is kept");
		}
	}

	[TestMethod]
	public void A_path_that_is_not_there_names_the_path_and_a_file_that_is_where_a_folder_is_needed_is_not_there_either()
	{
		foreach (SftpFailureReason reason in new[] { SftpFailureReason.NotFound, SftpFailureReason.NotADirectory })
		{
			FileNotFoundException result = (FileNotFoundException)RemoteFileSystemErrors.Translate(new SftpOperationException(reason, "gone", "/data/x"));

			Assert.AreEqual("/data/x", result.FileName, reason.ToString());
		}
	}

	[TestMethod]
	public void A_taken_name_is_the_only_failure_that_carries_the_code_for_a_name_that_exists()
	{
		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>())
		{
			Exception result = RemoteFileSystemErrors.Translate(new SftpOperationException(reason, "x", "/p"));

			if (reason is SftpFailureReason.AlreadyExists)
				Assert.AreEqual(RemoteFileSystemErrors.AlreadyExistsHResult, result.HResult);
			else
				Assert.AreNotEqual(RemoteFileSystemErrors.AlreadyExistsHResult, result.HResult, reason.ToString());
		}

		Assert.AreEqual(RemoteFileSystemErrors.AlreadyExistsHResult, Convert.ToInt32("800700B7", 16), "ERROR_ALREADY_EXISTS (0xB7) as an HRESULT of the Win32 facility");
	}

	[TestMethod]
	public void A_refusal_is_an_access_failure_whoever_refuses()
	{
		Assert.IsInstanceOfType<UnauthorizedAccessException>(RemoteFileSystemErrors.Translate(new SftpOperationException(SftpFailureReason.PermissionDenied, "no")));
		Assert.IsInstanceOfType<UnauthorizedAccessException>(RemoteFileSystemErrors.Translate(new RemoteConnectionException(RemoteConnectionFailure.AuthenticationFailed, "no")));
		Assert.IsInstanceOfType<UnauthorizedAccessException>(RemoteFileSystemErrors.Translate(new RemoteConnectionException(RemoteConnectionFailure.HostKeyChanged, "no")));
	}

	[TestMethod]
	public void Anything_else_is_not_touched()
	{
		Exception[] others =
		[
			new OperationCanceledException(),
			new TaskCanceledException(),
			new IOException("the local disk is full"),
			new UnauthorizedAccessException("a local file"),
			new FileNotFoundException("a local file"),
			new InvalidOperationException("a programming error"),
			new ArgumentException("a programming error"),
			new ObjectDisposedException("session"),
			new TimeoutException("somebody else's"),
			new NotSupportedException("somebody else's"),
		];

		foreach (Exception other in others)
			Assert.AreSame(other, RemoteFileSystemErrors.Translate(other), other.GetType().Name);
	}

	[TestMethod]
	public void A_failure_is_needed()
		=> Assert.Throws<ArgumentNullException>(() => RemoteFileSystemErrors.Translate(null!));

	[TestMethod]
	public void A_reason_that_does_not_exist_is_still_a_failure_with_the_message_of_the_original()
	{
		SftpOperationException operation = new((SftpFailureReason)999, "from the future");
		RemoteConnectionException connection = new((RemoteConnectionFailure)999, "from the future");

		Exception first = RemoteFileSystemErrors.Translate(operation);
		Exception second = RemoteFileSystemErrors.Translate(connection);

		Assert.AreEqual(typeof(IOException), first.GetType());
		Assert.AreEqual("from the future", first.Message);
		Assert.AreSame(operation, first.InnerException);
		Assert.AreEqual(typeof(IOException), second.GetType());
		Assert.AreEqual("from the future", second.Message);
		Assert.AreSame(connection, second.InnerException);
	}
}
