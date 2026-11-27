// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Ssh;

/// <summary>One question of the server in a round of <see cref="KeyboardInteractiveAuthentication"/>, as it is shown: the text has been cleaned (see <see cref="KeyboardInteractiveRequest"/>).</summary>
/// <param name="Text">What the server asks, for example <c>Password: </c> or <c>Verification code: </c>.</param>
/// <param name="Echo">Whether the answer may be shown while it is typed. <see langword="false"/> for a password or a code that must not be seen.</param>
public sealed record KeyboardInteractivePrompt(string Text, bool Echo);

/// <summary>
/// What a server asks in one round of <see cref="KeyboardInteractiveAuthentication"/>. The server is not trusted with what is shown: control characters, characters that reverse the direction of
/// text and invisible characters are removed, line breaks are made <c>\n</c> and the texts are cut at <see cref="KeyboardInteractiveAuthentication.MaxInstructionLength"/> and
/// <see cref="KeyboardInteractiveAuthentication.MaxPromptLength"/>, so that what is shown is what was meant to be read and does not push the question out of view.
/// </summary>
/// <param name="Round">1 for the first round of the connection, 2 for the next one. A server that asks for a password and then for a code asks in two rounds.</param>
/// <param name="Instruction">What the server says before the questions; empty when it says nothing. It may be the only thing in a round, for example a warning that the password expires soon.</param>
/// <param name="Prompts">The questions, at most <see cref="KeyboardInteractiveAuthentication.MaxPrompts"/>. Empty for a round that only informs.</param>
public sealed record KeyboardInteractiveRequest(int Round, string Instruction, IReadOnlyList<KeyboardInteractivePrompt> Prompts);

/// <summary>
/// Login in which the server asks questions and the person answers them (<c>keyboard-interactive</c>, RFC 4256): a password that the server checks with PAM, a verification code of a second
/// factor, or both one after the other. Servers that allow only this method for a password need it, and so do most servers that ask for a second factor.
/// </summary>
/// <remarks>
/// <para>The answers come from the responder, which is called once for every round of questions and may take as long as the person needs, but not longer than
/// <see cref="SshConnectionOptions.ConnectTimeout"/>, or <see cref="SshConnectionOptions.LoginTimeout"/> when that is set: the connection is not complete before the last answer is accepted, and the time of the person counts. An interactive login needs a longer timeout than the default, and <see cref="SshConnectionOptions.LoginTimeout"/> gives it one without lengthening the wait for a server that does not answer.</para>
/// <para>The responder runs on a thread-pool thread that the SSH library uses to handle what the server sends, never on the context of the caller, so it must not need the thread of the caller; it gets a
/// token that is canceled when the connection attempt ends for any reason (canceled, timed out, abandoned), so that a window that is waiting for the person can be closed. The library waits for the answers
/// synchronously, so a login that waits for a person holds one thread-pool thread until the answer, the end of the attempt or the timeout.</para>
/// <para>Nothing the server asks is trusted: the number of rounds is limited to <see cref="MaxRounds"/>, the number of questions in a round to <see cref="MaxPrompts"/>, and the texts are cleaned and
/// cut (<see cref="KeyboardInteractiveRequest"/>). An answer is never written to a log, put in an exception or kept after the round. Nothing is asked of an untrusted server: the host key is verified before the first question.</para>
/// <para>The login ends with <see cref="SshConnectionFailureReason.AuthenticationFailed"/> when the responder gives no answer, and the server hears nothing of it: no wrong attempt is counted against the account.</para>
/// </remarks>
public sealed class KeyboardInteractiveAuthentication : SshAuthentication
{
	/// <summary>The most rounds of questions that a server may ask in one connection. A password and a code are two; more is a server that does not stop asking.</summary>
	public const int MaxRounds = 8;

	/// <summary>The most questions that a server may ask in one round.</summary>
	public const int MaxPrompts = 10;

	/// <summary>The longest instruction that is shown, in UTF-16 code units; a longer one is cut and ends with an ellipsis.</summary>
	public const int MaxInstructionLength = 4096;

	/// <summary>The longest question that is shown, in UTF-16 code units; a longer one is cut and ends with an ellipsis.</summary>
	public const int MaxPromptLength = 1024;

	private readonly Func<KeyboardInteractiveRequest, CancellationToken, ValueTask<IReadOnlyList<string>?>> _responder;

	/// <param name="responder">
	/// Called for every round of questions with what the server asks. Return one answer for every question, in the order of the questions (an empty list for a round without questions), or
	/// <see langword="null"/> when the person gives none (the window was closed): the login then fails with <see cref="SshConnectionFailureReason.AuthenticationFailed"/> and nothing is sent to the server.
	/// </param>
	public KeyboardInteractiveAuthentication(Func<KeyboardInteractiveRequest, CancellationToken, ValueTask<IReadOnlyList<string>?>> responder)
	{
		ArgumentNullException.ThrowIfNull(responder);

		_responder = responder;
	}

	internal override string WireName
		=> "keyboard-interactive";

	internal override ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		KeyboardInteractiveLogin login = new(_responder, cancellationToken);
		KeyboardInteractiveAuthenticationMethod method = new(userName);
		method.AuthenticationPrompt += (_, e) => login.Answer(e);

		return ValueTask.FromResult(new PreparedAuthentication(method, login));
	}
}

/// <summary>
/// The state of the questions of one connection: how many rounds were asked, the token of the responder and the rules for what a server may ask. It runs on the thread that the SSH library handles
/// the message of the server on, which waits for the answers, and fails the connection by throwing: the library hands an exception of its message handler to the thread that connects, and sends nothing to the server.
/// </summary>
internal sealed class KeyboardInteractiveLogin : IDisposable
{
	private readonly Func<KeyboardInteractiveRequest, CancellationToken, ValueTask<IReadOnlyList<string>?>> _responder;
	private readonly CancellationTokenSource _lifetime;

	// Taken once: the token of a source that was disposed cannot be asked for again, and the login can end between any two steps of a round.
	private readonly CancellationToken _token;
	private int _round;
	private int _disposed;

	internal KeyboardInteractiveLogin(Func<KeyboardInteractiveRequest, CancellationToken, ValueTask<IReadOnlyList<string>?>> responder, CancellationToken connectToken)
	{
		_responder = responder;
		_lifetime = CancellationTokenSource.CreateLinkedTokenSource(connectToken);
		_token = _lifetime.Token;
	}

	/// <summary>The token that the responder was given; canceled when the connection attempt is over.</summary>
	internal CancellationToken Token
		=> _token;

	/// <summary>Answers a round of questions of the server: asks the responder and puts its answers in the questions. Throws <see cref="SshConnectionFailedException"/> when the login cannot go on.</summary>
	internal void Answer(AuthenticationPromptEventArgs round)
	{
		ArgumentNullException.ThrowIfNull(round);

		// A question that arrives after the attempt was ended is not put to anyone: nobody waits for the answer any more.
		if (Volatile.Read(ref _disposed) is 1)
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, "The login was stopped before the server asked its questions.");

		if (++_round > KeyboardInteractiveAuthentication.MaxRounds)
			throw new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, $"The SSH server asked questions in more than {KeyboardInteractiveAuthentication.MaxRounds} rounds; the login was stopped.");

		if (round.Prompts.Count > KeyboardInteractiveAuthentication.MaxPrompts)
			throw new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, $"The SSH server asked more than {KeyboardInteractiveAuthentication.MaxPrompts} questions in one round; the login was stopped.");

		KeyboardInteractiveRequest request = new(
			_round,
			KeyboardInteractiveText.Clean(round.Instruction, KeyboardInteractiveAuthentication.MaxInstructionLength),
			[.. round.Prompts.Select(static prompt => new KeyboardInteractivePrompt(KeyboardInteractiveText.Clean(prompt.Request, KeyboardInteractiveAuthentication.MaxPromptLength), prompt.IsEchoed))]);

		IReadOnlyList<string>? answers;

		try
		{
			answers = Wait(_responder(request, _token).AsTask(), _token);
		}
		catch (OperationCanceledException) when (_token.IsCancellationRequested)
		{
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, "The login was stopped while the questions of the server were waiting for an answer.");
		}
		catch (Exception ex)
		{
			// Only the kind of failure is named: what the caller's code says could hold what the person typed.
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, $"The code that answers the questions of the SSH server failed ({ex.GetType().Name}).", ex);
		}

		if (answers is null)
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, "No answer was given to the questions of the SSH server.");

		if (answers.Count != round.Prompts.Count)
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, $"The SSH server asked {round.Prompts.Count} question(s) and {answers.Count} answer(s) were given.");

		for (int index = 0; index < answers.Count; index++)
			round.Prompts[index].Response = answers[index] ?? string.Empty;
	}

	/// <summary>
	/// Waits for the answers on the thread of the SSH library, which has no context to go back to, so that waiting cannot block a window. The wait ends when the token is canceled even if the responder takes no
	/// notice of it: the thread of the library must not stay in the hands of code that never returns.
	/// </summary>
	private static IReadOnlyList<string>? Wait(Task<IReadOnlyList<string>?> pending, CancellationToken token)
	{
		try
		{
			pending.Wait(token);
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
			// The responder goes on without anyone to hear it: what it ends with is not anybody's to see.
			_ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

			throw;
		}
		catch (AggregateException)
		{
			// The responder failed or was canceled: the awaiter below says how, with the exception itself and not wrapped.
		}

		return pending.GetAwaiter().GetResult();
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		try
		{
			_lifetime.Cancel();
		}
		finally
		{
			_lifetime.Dispose();
		}
	}
}
