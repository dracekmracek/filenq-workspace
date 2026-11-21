// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Text;

namespace FilenQ.TestSupport;

/// <summary>
/// A child process with bounded captured output and guaranteed cleanup: the process tree is killed on dispose,
/// and on test host exit if a test forgot to dispose it.
/// </summary>
public sealed class ManagedProcess : IAsyncDisposable
{
	private const int MaxCapturedCharacters = 64 * 1024;

	private readonly Process _process;
	private readonly StringBuilder _output = new();
	private readonly Lock _outputGate = new();
	private readonly EventHandler _killOnExit;
	private int _disposed;

	private ManagedProcess(Process process)
	{
		_process = process;
		_killOnExit = (_, _) => Kill();
		AppDomain.CurrentDomain.ProcessExit += _killOnExit;
	}

	public string FileName { get; private init; } = string.Empty;

	public int Id
		=> _process.Id;

	public bool HasExited
		=> _process.HasExited;

	public int ExitCode
		=> _process.ExitCode;

	/// <summary>The most recent combined stdout/stderr, capped to keep diagnostics bounded.</summary>
	public string Output
	{
		get
		{
			lock (_outputGate)
				return _output.ToString();
		}
	}

	public static ManagedProcess Start(
		string fileName,
		IEnumerable<string> arguments,
		string? workingDirectory = null,
		IReadOnlyDictionary<string, string>? environment = null)
	{
		ProcessStartInfo startInfo = new(fileName)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = true,
		};

		if (workingDirectory is not null)
			startInfo.WorkingDirectory = workingDirectory;

		foreach (string argument in arguments)
			startInfo.ArgumentList.Add(argument);

		if (environment is not null)
		{
			foreach ((string key, string value) in environment)
				startInfo.Environment[key] = value;
		}

		Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
		ManagedProcess managed = new(process) { FileName = fileName };

		process.OutputDataReceived += (_, e) => managed.Append(e.Data);
		process.ErrorDataReceived += (_, e) => managed.Append(e.Data);

		if (!process.Start())
			throw new InvalidOperationException($"Could not start '{fileName}'.");

		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		// Nothing is ever written to stdin; closing it makes tools that probe for input exit instead of blocking.
		process.StandardInput.Close();

		return managed;
	}

	/// <summary>Runs a short-lived tool to completion and fails with its (bounded) output on a non-zero exit.</summary>
	public static async Task<string> RunAsync(
		string fileName,
		IEnumerable<string> arguments,
		TimeSpan timeout,
		string? workingDirectory = null,
		IReadOnlyDictionary<string, string>? environment = null,
		IReadOnlyCollection<int>? acceptedExitCodes = null)
	{
		await using ManagedProcess process = Start(fileName, arguments, workingDirectory, environment);

		using CancellationTokenSource cts = new(timeout);
		try
		{
			await process._process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw new TimeoutException($"'{Path.GetFileName(fileName)}' did not finish within {timeout}. Output:{Environment.NewLine}{process.Output}");
		}

		// Output events can lag behind exit; this overload waits for the redirected streams to drain.
		process._process.WaitForExit();

		IReadOnlyCollection<int> accepted = acceptedExitCodes ?? [0];

		if (!accepted.Contains(process.ExitCode))
			throw new InvalidOperationException($"'{Path.GetFileName(fileName)}' exited with code {process.ExitCode}. Output:{Environment.NewLine}{process.Output}");

		return process.Output;
	}

	public void Kill()
	{
		try
		{
			if (!_process.HasExited)
				_process.Kill(entireProcessTree: true);
		}
		catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
		{
			// Already gone.
		}
	}

	public async Task WaitForExitAsync(TimeSpan timeout)
	{
		using CancellationTokenSource cts = new(timeout);
		await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		AppDomain.CurrentDomain.ProcessExit -= _killOnExit;
		Kill();

		try
		{
			await _process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			// Leave it to the OS; the process was already sent a kill.
		}

		_process.Dispose();
	}

	private void Append(string? line)
	{
		if (line is null)
			return;

		lock (_outputGate)
		{
			_output.AppendLine(line);

			if (_output.Length > MaxCapturedCharacters)
				_output.Remove(0, _output.Length - MaxCapturedCharacters);
		}
	}
}
