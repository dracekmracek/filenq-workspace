// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.TestSupport.Secrets;

/// <summary>
/// An in-memory secret store that can be told to fail, and that records what was done to it by the code under test (the operation and the
/// purpose, never a secret).
/// </summary>
public sealed class ScriptedSecretStore : ISecretStore
{
	private readonly InMemorySecretStore _inner = new();

	public int Count
		=> _inner.Count;

	public List<string> Operations { get; } = [];

	/// <summary>Gets the operation (<c>get</c>, <c>set</c> or <c>delete</c>) and the reference, and returns what to throw, or <see langword="null"/>.</summary>
	public Func<string, SecretRef, Exception?>? Fault { get; set; }

	/// <summary>Is called after an operation has been done on the inner store, and may throw to make the operation fail after its effect.</summary>
	public Action<string, SecretRef>? After { get; set; }

	/// <summary>Puts a secret in without it counting as an operation of the code under test.</summary>
	public ValueTask SeedAsync(SecretRef reference, string secret)
		=> _inner.SetAsync(reference, secret, CancellationToken.None);

	public async ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		Enter("get", reference);
		string? result = await _inner.GetAsync(reference, cancellationToken).ConfigureAwait(false);
		After?.Invoke("get", reference);

		return result;
	}

	public async ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
	{
		Enter("set", reference);
		await _inner.SetAsync(reference, secret, cancellationToken).ConfigureAwait(false);
		After?.Invoke("set", reference);
	}

	public async ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		Enter("delete", reference);
		bool result = await _inner.DeleteAsync(reference, cancellationToken).ConfigureAwait(false);
		After?.Invoke("delete", reference);

		return result;
	}

	private void Enter(string operation, SecretRef reference)
	{
		Operations.Add($"{operation} {reference.Purpose}");

		if (Fault?.Invoke(operation, reference) is { } fault)
			throw fault;
	}
}
