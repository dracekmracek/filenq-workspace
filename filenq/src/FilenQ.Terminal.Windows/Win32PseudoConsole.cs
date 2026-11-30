// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Console;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;

namespace FilenQ.Terminal.Windows;

/// <summary>
/// A program in a Windows pseudo-console (ConPTY): the console, the two pipes that feed it, the process, and a job that ends the process and everything it started. It follows
/// the sequence that Microsoft documents for <c>CreatePseudoConsole</c>: the pipes are created and handed to the console, the process is created with the console in its
/// attribute list, and the host closes its copies of the ends that the console uses, so that a broken channel is noticed. The process is created suspended and put in the
/// job before it runs, so that nothing it starts can escape the job. Built, and not yet run on Windows.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
internal sealed unsafe class Win32PseudoConsole : IPseudoConsole
{
	/// <summary>ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND, ERROR_ACCESS_DENIED, ERROR_BAD_EXE_FORMAT, ERROR_DIRECTORY, ERROR_ELEVATION_REQUIRED: the system refuses this program or this folder.</summary>
	private static readonly int[] RefusalErrors = [2, 3, 5, 193, 267, 740];

	private readonly ClosePseudoConsoleSafeHandle _console;
	private readonly SafeFileHandle _process;
	private readonly SafeFileHandle _job;
	private readonly FileStream _output;
	private readonly FileStream _input;
	private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly ProcessWaitHandle _processWait;
	private readonly RegisteredWaitHandle _registration;
	private int _closed;
	private int _disposed;

	private Win32PseudoConsole(ClosePseudoConsoleSafeHandle console, SafeFileHandle process, int processId, SafeFileHandle job, FileStream output, FileStream input)
	{
		_console = console;
		_process = process;
		_job = job;
		_output = output;
		_input = input;
		ProcessId = processId;

		_processWait = new ProcessWaitHandle(process);
		_registration = ThreadPool.RegisterWaitForSingleObject(_processWait, static (state, _) => ((Win32PseudoConsole)state!).OnProcessSignaled(), this, Timeout.Infinite, executeOnlyOnce: true);
	}

	/// <inheritdoc/>
	public int ProcessId { get; }

	/// <inheritdoc/>
	public Stream Output => _output;

	/// <inheritdoc/>
	public Stream Input => _input;

	/// <inheritdoc/>
	public Task<int> Exited => _exited.Task;

	/// <summary>Creates the console and starts the program in it.</summary>
	/// <exception cref="TerminalException">The system refused the program or the folder (<see cref="TerminalFailureReason.Refused"/>), or a call of the Windows API failed.</exception>
	internal static Win32PseudoConsole Start(PseudoConsoleStart start)
	{
		SafeFileHandle? inputRead = null;
		SafeFileHandle? inputWrite = null;
		SafeFileHandle? outputRead = null;
		SafeFileHandle? outputWrite = null;
		ClosePseudoConsoleSafeHandle? console = null;
		SafeFileHandle? process = null;
		SafeFileHandle? thread = null;
		SafeFileHandle? job = null;

		try
		{
			CreatePipe(out inputRead, out inputWrite);
			CreatePipe(out outputRead, out outputWrite);

			HRESULT created = PInvoke.CreatePseudoConsole(ToCoordinate(start.Size), inputRead, outputWrite, 0, out console);

			if (created.Failed)
				throw new TerminalException(TerminalFailureReason.Failed, FormattableString.Invariant($"Windows could not create the pseudo-console (0x{created.Value:X8})."));

			job = CreateJob();

			(process, thread, int processId) = CreateProcess(console, start);

			// The process is still suspended: it is in the job before it can start another one.
			if (!PInvoke.AssignProcessToJobObject(job, process))
				throw Failure("Windows could not put the program in its job", LastError());

			if (PInvoke.ResumeThread(thread) == uint.MaxValue)
				throw Failure("Windows could not start the program", LastError());

			// The console has its own copies of these ends. Ours are closed so that the end of the program is seen as the end of the pipe.
			inputRead.Dispose();
			outputWrite.Dispose();
			thread.Dispose();

			FileStream output = new(outputRead, FileAccess.Read, bufferSize: 0, isAsync: false);
			FileStream input = new(inputWrite, FileAccess.Write, bufferSize: 0, isAsync: false);

			Win32PseudoConsole result = new(console, process, processId, job, output, input);

			// Owned by the result from here on.
			console = null;
			process = null;
			job = null;
			outputRead = null;
			inputWrite = null;

			return result;
		}
		catch
		{
			TerminateQuietly(job, process);

			// The console goes first: it ends what is attached to it, and the pipes can be closed after it.
			console?.Dispose();
			process?.Dispose();
			thread?.Dispose();
			job?.Dispose();
			inputRead?.Dispose();
			inputWrite?.Dispose();
			outputRead?.Dispose();
			outputWrite?.Dispose();

			throw;
		}
	}

	/// <inheritdoc/>
	public void Resize(TerminalSize size)
	{
		HRESULT resized = PInvoke.ResizePseudoConsole(_console, ToCoordinate(size));

		if (resized.Failed)
			throw new IOException(FormattableString.Invariant($"The console could not be resized (0x{resized.Value:X8})."));
	}

	/// <inheritdoc/>
	public void Terminate()
	{
		try
		{
			// The whole tree: the job holds the process and everything it started.
			if (!PInvoke.TerminateJobObject(_job, 1))
				_ = PInvoke.TerminateProcess(_process, 1);
		}
		catch (ObjectDisposedException)
		{
			// Everything is closed already.
		}
	}

	/// <inheritdoc/>
	public void Close()
	{
		if (Interlocked.Exchange(ref _closed, 1) is 1)
			return;

		// ClosePseudoConsole ends the programs that are attached and ends the output pipe. It may wait for the output to be read, so it is never called by the thread that reads.
		_console.Dispose();
	}

	/// <inheritdoc/>
	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		Close();
		StopWatching();

		_output.Dispose();
		_input.Dispose();
		_process.Dispose();

		// Closing the last handle of the job ends whatever is left of the program's tree.
		_job.Dispose();
	}

	private static COORD ToCoordinate(TerminalSize size)
		=> new() { X = (short)size.Columns, Y = (short)size.Rows };

	private static void CreatePipe(out SafeFileHandle read, out SafeFileHandle write)
	{
		if (!PInvoke.CreatePipe(out read, out write, null, 0))
			throw Failure("Windows could not create a pipe", LastError());
	}

	private static SafeFileHandle CreateJob()
	{
		SafeFileHandle job = PInvoke.CreateJobObject(null, null);

		if (job.IsInvalid)
			throw Failure("Windows could not create the job of the program", LastError());

		try
		{
			JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = default;

			limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

			if (!PInvoke.SetInformationJobObject(job, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, new ReadOnlySpan<byte>(&limits, sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
				throw Failure("Windows could not set the limits of the job of the program", LastError());

			return job;
		}
		catch
		{
			job.Dispose();

			throw;
		}
	}

	private static (SafeFileHandle Process, SafeFileHandle Thread, int ProcessId) CreateProcess(ClosePseudoConsoleSafeHandle console, PseudoConsoleStart start)
	{
		nuint listSize = 0;

		// The first call only asks how much memory the list needs, and fails with ERROR_INSUFFICIENT_BUFFER by design.
		_ = PInvoke.InitializeProcThreadAttributeList(default, 1, ref listSize);

		void* memory = NativeMemory.Alloc(listSize);
		LPPROC_THREAD_ATTRIBUTE_LIST list = new(memory);
		bool initialized = false;
		bool counted = false;

		try
		{
			nuint size = listSize;

			if (!PInvoke.InitializeProcThreadAttributeList(list, 1, 0, &size))
				throw Failure("Windows could not prepare the program's attributes", LastError());

			initialized = true;

			// The value of the attribute is the handle of the console itself, and the console must stay open until the process exists.
			console.DangerousAddRef(ref counted);

			if (!PInvoke.UpdateProcThreadAttribute(list, 0, PInvoke.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, (void*)console.DangerousGetHandle(), (nuint)sizeof(nint), null, null))
				throw Failure("Windows could not attach the program to the console", LastError());

			STARTUPINFOEXW startup = default;

			startup.StartupInfo.cb = (uint)sizeof(STARTUPINFOEXW);
			startup.lpAttributeList = list;

			// Standard handles that are stated, and are none: without this the program writes to the standard handles of this process when those are redirected (a service, a test
			// host, a process that was started with pipes), and nothing reaches the console. The first run on Windows showed it: the output of cmd.exe appeared in the log of the test
			// host and the pseudo-console stayed empty.
			startup.StartupInfo.dwFlags = STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES;

			// The command line must be memory that the system may change, and ends with a NUL.
			char[] commandLine = new char[start.CommandLine.Length + 1];

			start.CommandLine.CopyTo(commandLine);

			PROCESS_INFORMATION information;
			bool created;

			fixed (char* application = start.Executable)
			fixed (char* line = commandLine)
			fixed (char* directory = start.WorkingDirectory)
			{
				created = PInvoke.CreateProcess(application, line, null, null, false, PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT | PROCESS_CREATION_FLAGS.CREATE_SUSPENDED, null, directory, (STARTUPINFOW*)&startup, &information);
			}

			if (!created)
				throw Failure("Windows could not start the program", LastError());

			return (new SafeFileHandle(information.hProcess, ownsHandle: true), new SafeFileHandle(information.hThread, ownsHandle: true), checked((int)information.dwProcessId));
		}
		finally
		{
			if (counted)
				console.DangerousRelease();

			if (initialized)
				PInvoke.DeleteProcThreadAttributeList(list);

			NativeMemory.Free(memory);
		}
	}

	/// <summary>
	/// The error of the call that just failed. The declarations that CsWin32 generates without marshalling do not ask the runtime to keep the last error, so it is read from the system
	/// right away: it is for the message and for telling a refusal from a failure, and a value that another call overwrote makes a failure of what was a refusal, which is safe.
	/// </summary>
	private static int LastError()
		=> Marshal.GetLastSystemError();

	/// <summary>What a failed call means: a program or folder that the system refuses is a refusal, the rest is a failure. The message holds the number of the error and no path.</summary>
	private static TerminalException Failure(string what, int error)
		=> new(Array.IndexOf(RefusalErrors, error) >= 0 ? TerminalFailureReason.Refused : TerminalFailureReason.Failed, FormattableString.Invariant($"{what} (error {error})."));

	private static void TerminateQuietly(SafeFileHandle? job, SafeFileHandle? process)
	{
		try
		{
			if (job is { IsInvalid: false, IsClosed: false })
				_ = PInvoke.TerminateJobObject(job, 1);
			else if (process is { IsInvalid: false, IsClosed: false })
				_ = PInvoke.TerminateProcess(process, 1);
		}
		catch (ObjectDisposedException)
		{
			// Closed under the call: nothing is left to end.
		}
	}

	private void OnProcessSignaled()
	{
		int exitCode = -1;

		try
		{
			if (PInvoke.GetExitCodeProcess(_process, out uint code))
				exitCode = unchecked((int)code);
		}
		catch (ObjectDisposedException)
		{
			// Disposed at the moment the program ended: the code is lost, and the end is not.
		}

		_ = _exited.TrySetResult(exitCode);
	}

	/// <summary>Stops waiting for the process, and gives the end a value if the wait did not deliver one: <see cref="Exited"/> never stays open.</summary>
	private void StopWatching()
	{
		using ManualResetEvent done = new(false);

		if (_registration.Unregister(done))
			_ = done.WaitOne(TimeSpan.FromSeconds(5));

		_processWait.Dispose();
		_ = _exited.TrySetResult(-1);
	}

	/// <summary>A wait handle for a process that does not own the process: the handle is closed by <see cref="Win32PseudoConsole"/>.</summary>
	private sealed class ProcessWaitHandle : WaitHandle
	{
		public ProcessWaitHandle(SafeFileHandle process)
			=> SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
	}
}
