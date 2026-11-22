// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases;

/// <summary>
/// What a window tells the person when its connection is gone. A statement that ended because of it already says what the connection said, what became of the statement, what became
/// of the transaction and how to go on, so the notice shows that and not the same sentences twice.
/// </summary>
public static class SqlLostNotice
{
	/// <summary>The text of the notice of a window whose connection was lost.</summary>
	/// <param name="snapshot">The window, after the connection was lost.</param>
	/// <param name="endedRun">The statement that ended with the loss, when the window shows it for the first time; <see langword="null"/> otherwise.</param>
	public static string MessageFor(SqlWorkbenchSnapshot snapshot, SqlRun? endedRun)
	{
		ArgumentNullException.ThrowIfNull(snapshot);

		DatabaseFailureDescription? connection = snapshot.ConnectionFailure;
		DatabaseFailureDescription? failure = endedRun is { Outcome: SqlRunOutcome.Failed } ? endedRun.Failure : null;

		if (failure is null)
			return connection?.Message ?? string.Empty;

		if (connection is null
			|| string.IsNullOrEmpty(connection.Message)
			|| string.Equals(failure.Title, connection.Title, StringComparison.Ordinal)
			|| string.Equals(failure.Message, connection.Message, StringComparison.Ordinal))
		{
			return failure.Message;
		}

		return $"{connection.Message}{Environment.NewLine}{failure.Message}";
	}
}
