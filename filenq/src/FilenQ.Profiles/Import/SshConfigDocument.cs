// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;

namespace FilenQ.Profiles.Import;

/// <summary>One statement of an OpenSSH client configuration, with the file and the line that it comes from.</summary>
internal abstract record SshConfigStatement(string Path, int Line);

/// <summary><c>Host pattern…</c>: what follows applies to the hosts that match one of the patterns and none of the negated ones (<c>!pattern</c>).</summary>
internal sealed record HostStatement(string Path, int Line, ImmutableArray<string> Patterns) : SshConfigStatement(Path, Line);

/// <summary><c>Match criteria…</c>: what follows applies when the criteria hold.</summary>
internal sealed record MatchStatement(string Path, int Line, ImmutableArray<string> Criteria) : SshConfigStatement(Path, Line)
{
	/// <summary><c>Match all</c> always holds. Every other criterion needs a connection (the user, the address that the name leads to, a command that is run) and is not evaluated.</summary>
	public bool IsAll
		=> Criteria.Length == 1 && string.Equals(Criteria[0], "all", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Any other keyword, in lower case, with its arguments.</summary>
internal sealed record DirectiveStatement(string Path, int Line, string Keyword, ImmutableArray<string> Arguments) : SshConfigStatement(Path, Line);

/// <summary><c>Include</c>: the files that the patterns name, read in place. Which files they are does not depend on the host.</summary>
internal sealed record IncludeStatement(string Path, int Line, ImmutableArray<SshConfigDocument> Documents) : SshConfigStatement(Path, Line);

internal sealed record SshConfigDocument(string Path, ImmutableArray<SshConfigStatement> Statements);

/// <summary>Reads an OpenSSH client configuration and the files that it includes. It reads; it never decides what a host gets (<see cref="SshConfigResolver"/>) and never writes.</summary>
internal sealed class SshConfigParser(IImportFileSystem files, string home)
{
	/// <summary>The depth that OpenSSH allows for files that include files.</summary>
	public const int MaxIncludeDepth = 16;

	/// <summary>The most files that one read takes in, the first one included.</summary>
	public const int MaxDocuments = 200;

	/// <summary>The most statements that one read takes in; a configuration of a person is a few hundred.</summary>
	public const int MaxStatements = 50_000;

	private readonly List<ImportNote> _notes = [];
	private int _documents;
	private int _statements;

	/// <summary>The relative path of an <c>Include</c> in the configuration of a user is relative to this folder.</summary>
	private string IncludeFolder { get; } = Path.Combine(home, ".ssh");

	public ImmutableArray<ImportNote> Notes
		=> [.. _notes];

	/// <summary>Reads the file; <see langword="null"/> when there is none.</summary>
	public SshConfigDocument? ReadFile(string path)
	{
		byte[]? bytes = files.ReadFile(path);

		return bytes is null ? null : Parse(path, ImportText.Decode(bytes), depth: 0);
	}

	public SshConfigDocument Parse(string path, string text, int depth)
	{
		_documents++;

		ImmutableArray<SshConfigStatement>.Builder statements = ImmutableArray.CreateBuilder<SshConfigStatement>();
		int lineNumber = 0;

		foreach (string rawLine in text.Split('\n'))
		{
			lineNumber++;

			if (!SshConfigText.TryRead(rawLine, out SshConfigLine line, out string? problem))
			{
				if (problem is not null)
					_notes.Add(new ImportNote(ImportNoteKind.Information, string.Create(CultureInfo.InvariantCulture, $"Line {lineNumber} of {path} was not understood and was left out: {problem}")));

				continue;
			}

			if (++_statements > MaxStatements)
			{
				_notes.Add(new ImportNote(ImportNoteKind.Warning, string.Create(CultureInfo.InvariantCulture, $"{path} has more than {MaxStatements} statements; the rest was not read.")));
				break;
			}

			string keyword = line.Keyword.ToLowerInvariant();

			switch (keyword)
			{
				case "host":
					if (line.Arguments.Length > 0)
						statements.Add(new HostStatement(path, lineNumber, line.Arguments));

					break;

				case "match":
					statements.Add(new MatchStatement(path, lineNumber, line.Arguments));
					break;

				case "include":
					statements.Add(new IncludeStatement(path, lineNumber, ReadIncludes(path, lineNumber, line.Arguments, depth)));
					break;

				default:
					statements.Add(new DirectiveStatement(path, lineNumber, keyword, line.Arguments));
					break;
			}
		}

		return new SshConfigDocument(path, statements.ToImmutable());
	}

	private ImmutableArray<SshConfigDocument> ReadIncludes(string path, int lineNumber, ImmutableArray<string> patterns, int depth)
	{
		if (depth + 1 > MaxIncludeDepth)
		{
			_notes.Add(new ImportNote(ImportNoteKind.Warning, string.Create(CultureInfo.InvariantCulture, $"The Include at line {lineNumber} of {path} was not followed: files include files more than {MaxIncludeDepth} deep.")));

			return [];
		}

		ImmutableArray<SshConfigDocument>.Builder documents = ImmutableArray.CreateBuilder<SshConfigDocument>();

		foreach (string pattern in patterns)
		{
			string expanded = SshConfigPaths.ExpandHome(pattern, home);
			string full = Path.IsPathRooted(expanded) ? expanded : Path.Combine(IncludeFolder, expanded);

			foreach (string included in SshConfigPaths.Expand(files, full))
			{
				if (_documents >= MaxDocuments)
				{
					_notes.Add(new ImportNote(ImportNoteKind.Warning, string.Create(CultureInfo.InvariantCulture, $"More than {MaxDocuments} files were read; {included} and what follows were not.")));

					return documents.ToImmutable();
				}

				byte[]? bytes = files.ReadFile(included);

				if (bytes is null)
				{
					_notes.Add(new ImportNote(ImportNoteKind.Information, string.Create(CultureInfo.InvariantCulture, $"{included}, included at line {lineNumber} of {path}, could not be read.")));
					continue;
				}

				documents.Add(Parse(included, ImportText.Decode(bytes), depth + 1));
			}
		}

		return documents.ToImmutable();
	}
}
