// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// A page that a test looks at: it keeps every message that the host posted, and understands them as a page would, from the JSON text alone, so that a test
/// checks the wire format and not what the host believes it wrote.
/// </summary>
internal sealed class FakeSurface : ITerminalSurface
{
	private readonly object _gate = new();
	private readonly List<string> _messages = [];

	/// <summary>Runs inside every post, before the message is recorded: a test blocks here, or throws.</summary>
	public Func<string, CancellationToken, ValueTask>? OnPost { get; set; }

	/// <summary>Raised after a message was recorded, on the thread of the host.</summary>
	public event Action<string>? Posted;

	public IReadOnlyList<string> Messages
	{
		get
		{
			lock (_gate)
				return [.. _messages];
		}
	}

	/// <summary>The pieces of output, in the order that they were posted.</summary>
	public IReadOnlyList<OutputPiece> Pieces
	{
		get
		{
			List<OutputPiece> pieces = [];

			foreach (string message in Messages)
			{
				using JsonDocument document = JsonDocument.Parse(message);
				JsonElement root = document.RootElement;

				if (root.GetProperty("t").GetString() is "output")
					pieces.Add(new OutputPiece(root.GetProperty("s").GetInt64(), root.GetProperty("d").GetString()!));
			}

			return pieces;
		}
	}

	/// <summary>All the output that was posted, as one text.</summary>
	public string Text
		=> string.Concat(Pieces.Select(static piece => piece.Text));

	/// <summary>The end messages that were posted (at most one in a correct run).</summary>
	public IReadOnlyList<EndMessage> Ends
	{
		get
		{
			List<EndMessage> ends = [];

			foreach (string message in Messages)
			{
				using JsonDocument document = JsonDocument.Parse(message);
				JsonElement root = document.RootElement;

				if (root.GetProperty("t").GetString() is "end")
				{
					JsonElement code = root.GetProperty("c");

					ends.Add(new EndMessage(root.GetProperty("r").GetString()!, code.ValueKind is JsonValueKind.Number ? code.GetInt32() : null));
				}
			}

			return ends;
		}
	}

	public async ValueTask PostAsync(string message, CancellationToken cancellationToken)
	{
		if (OnPost is { } hook)
			await hook(message, cancellationToken).ConfigureAwait(false);

		lock (_gate)
			_messages.Add(message);

		Posted?.Invoke(message);
	}
}

/// <summary>A piece of output as the page reads it.</summary>
internal readonly record struct OutputPiece(long Sequence, string Text);

/// <summary>The end of the session as the page reads it.</summary>
internal sealed record EndMessage(string Reason, int? Code);
