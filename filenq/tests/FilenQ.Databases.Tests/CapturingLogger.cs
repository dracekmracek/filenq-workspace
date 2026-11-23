// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Tests;

/// <summary>Records every message (and exception text) so tests can assert that nothing sensitive is logged.</summary>
internal sealed class CapturingLogger : ILogger
{
	private readonly List<string> _messages = [];
	private readonly List<(LogLevel Level, int EventId, string Text)> _entries = [];

	public IReadOnlyList<string> Messages
	{
		get
		{
			lock (_messages)
				return _messages.ToArray();
		}
	}

	/// <summary>Every message with its level and event id, to assert at which level a message may be logged and that ids do not collide.</summary>
	public IReadOnlyList<(LogLevel Level, int EventId, string Text)> Entries
	{
		get
		{
			lock (_messages)
				return _entries.ToArray();
		}
	}

	public string AllText
		=> string.Join(Environment.NewLine, Messages);

	public IDisposable? BeginScope<TState>(TState state)
		where TState : notnull
		=> null;

	public bool IsEnabled(LogLevel logLevel)
		=> true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		string text = formatter(state, exception) + (exception is null ? string.Empty : Environment.NewLine + exception);

		lock (_messages)
		{
			_messages.Add(text);
			_entries.Add((logLevel, eventId.Id, text));
		}
	}
}
