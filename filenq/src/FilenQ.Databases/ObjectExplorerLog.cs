// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Databases;

/// <summary>
/// Log messages of an object explorer. Never logged: the name of a schema, a relation or a column, a comment, a definition, the text of a filter, what the server says in its
/// error messages. What was asked, how it ended, how many items it returned and how long it took are.
/// </summary>
internal static partial class ObjectExplorerLog
{
	[LoggerMessage(EventId = 517, Level = LogLevel.Debug, Message = "The explorer read {What}: {Outcome}, result used: {Used}, {Items} item(s), {ElapsedMilliseconds} ms.")]
	public static partial void RequestEnded(ILogger logger, string what, ObjectRequestOutcome outcome, bool used, int items, long elapsedMilliseconds);

	[LoggerMessage(EventId = 518, Level = LogLevel.Error, Message = "{What} failed with {ErrorType}; the details are not logged.")]
	public static partial void Unexpected(ILogger logger, string what, Type errorType);
}

/// <summary>How a request of an object explorer ended.</summary>
internal enum ObjectRequestOutcome
{
	/// <summary>The catalog answered.</summary>
	Succeeded,

	/// <summary>The request failed; the person is told in the words of <see cref="DatabaseFailureDescription.DescribeCatalog"/>.</summary>
	Failed,

	/// <summary>The explorer stopped the request because the answer was no longer wanted.</summary>
	Canceled,
}
