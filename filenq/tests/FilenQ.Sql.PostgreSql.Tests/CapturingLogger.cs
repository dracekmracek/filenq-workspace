// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Extensions.Logging;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>Records every message (and exception text) so tests can assert that nothing sensitive is logged.</summary>
internal sealed class CapturingLogger : ILogger
{
	private readonly List<string> _messages = [];

	public IReadOnlyList<string> Messages
	{
		get
		{
			lock (_messages)
				return _messages.ToArray();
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
			_messages.Add(text);
	}
}

/// <summary>
/// Cancels a token the moment the session reports the event with the given name. The session raises "reading result set" after its reader is
/// open and before the first row is read, which lets a test cancel at that exact point instead of hoping to hit the window.
/// </summary>
internal sealed class CancelingLogger(CancellationTokenSource source, string eventName) : ILogger
{
	public IDisposable? BeginScope<TState>(TState state)
		where TState : notnull
		=> null;

	public bool IsEnabled(LogLevel logLevel)
		=> true;

	public void Log<TState>(LogLevel logLevel, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		if (id.Name == eventName)
			source.Cancel();
	}
}
