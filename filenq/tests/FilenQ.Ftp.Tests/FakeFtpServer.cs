// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Ftp.Tests;

/// <summary>A file of <see cref="FakeFtpServer"/>.</summary>
internal sealed class FakeFile(byte[] content, DateTimeOffset modified)
{
	public byte[] Content { get; set; } = content;

	public DateTimeOffset Modified { get; set; } = modified;

	/// <summary>Facts that the machine-readable answer has besides the usual ones, each with its semicolon, for example <c>UNIX.mode=0640;UNIX.owner=alice;</c>.</summary>
	public string MachineFacts { get; set; } = string.Empty;

	/// <summary>When set, the listing in the style of <c>ls -l</c> shows the item as a link to this target, whatever the machine-readable answer says: a server whose machine-readable answer follows links.</summary>
	public string? ListedAsLinkTo { get; set; }
}

/// <summary>One data transfer as the test script of <see cref="FakeFtpServer"/> sees it.</summary>
internal sealed class FakeTransfer
{
	public required FakeFtpServer Server { get; init; }

	public required string Path { get; init; }

	/// <summary>The offset of the last <c>REST</c> (zero when there was none).</summary>
	public required long RestartAt { get; init; }

	/// <summary>The data connection: to write to for a download, to read from for an upload.</summary>
	public required Stream Data { get; init; }

	/// <summary>Canceled when the server is disposed: a script that is to stand still waits for it.</summary>
	public required CancellationToken Token { get; init; }

	/// <summary>The reply that ends the transfer; <see langword="null"/> is the one of success.</summary>
	public string? FinalReply { get; set; }

	/// <summary>No reply at all, as if the server had forgotten.</summary>
	public bool SendNoReply { get; set; }

	/// <summary>Closes the control connection instead of replying.</summary>
	public bool DropControl { get; set; }
}

/// <summary>
/// A small FTP server in the process of the test that does what a real one does by accident and never on purpose: it stops in the middle of a transfer, ends the data early and says that it is
/// done, ignores a request to continue, stores less than it was sent. It speaks as much of the protocol as the library needs for transfers, over plain TCP on the loopback address, and serves only the
/// files that a test put into it. A real server (pyftpdlib) is the evidence for what the library does with a server that behaves; this one is for the ones that do not.
/// </summary>
internal sealed class FakeFtpServer : IAsyncDisposable
{
	private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
	private readonly IPAddress _address;
	private readonly TcpListener _listener;
	private readonly CancellationTokenSource _stop = new();
	private readonly ConcurrentBag<Task> _connections = [];
	private readonly ConcurrentBag<TcpClient> _clients = [];
	private readonly TaskCompletionSource _controlClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool _halfClosed;

	private FakeFtpServer(IPAddress address)
	{
		_address = address;
		_listener = new TcpListener(address, 0);
		_listener.Start();
		Accepting = AcceptAsync();
	}

	private Task Accepting { get; }

	public int Port
		=> ((IPEndPoint)_listener.LocalEndpoint).Port;

	/// <summary>The files, by absolute path, in the one folder that exists.</summary>
	public ConcurrentDictionary<string, FakeFile> Files { get; } = new(StringComparer.Ordinal);

	/// <summary>Every line that arrived on a control connection, in order.</summary>
	public ConcurrentQueue<string> Commands { get; } = new();

	/// <summary>The same lines with the time at which each arrived, counted from the start of the server.</summary>
	public ConcurrentQueue<(TimeSpan At, string Line)> Timeline { get; } = new();

	/// <summary>What happens on the data connection of a <c>RETR</c>. The default sends the file from the offset of the last <c>REST</c>.</summary>
	public Func<FakeTransfer, Task>? OnRetr { get; set; }

	/// <summary>What happens on the data connection of a <c>STOR</c>. The default reads to the end and keeps what it got.</summary>
	public Func<FakeTransfer, Task>? OnStor { get; set; }

	/// <summary>False: says "350" to <c>REST</c> and sends the file from its beginning anyway.</summary>
	public bool HonorRest { get; set; } = true;

	/// <summary>True: the server keeps no modification time: <c>MLST</c> has no such fact and there is no <c>MDTM</c>.</summary>
	public bool OmitModifiedTime { get; set; }

	/// <summary>True: the times that the server gives (<c>MLST</c> and <c>MDTM</c>) have milliseconds, as RFC 3659 allows.</summary>
	public bool GiveFractionsOfSeconds { get; set; }

	/// <summary>When set, the reply to every <c>RNTO</c> instead of the rename: a server that refuses to give a file its name.</summary>
	public string? RenameToReply { get; set; }

	/// <summary>When set, the reply to every <c>STOR</c> instead of the opening of a data connection: a refusal of the request itself.</summary>
	public string? StorRefusal { get; set; }

	/// <summary>False: the answer to <c>FEAT</c> does not list <c>EPSV</c>, though the server understands it.</summary>
	public bool AdvertiseEpsv { get; set; } = true;

	/// <summary>False: the answer to <c>FEAT</c> does not list <c>MLST</c>, so that the client lists in the style of <c>ls -l</c>, which is the only listing that this server makes.</summary>
	public bool AdvertiseMachineListing { get; set; } = true;

	/// <summary>True: the answer to <c>FEAT</c> lists <c>MFMT</c>, which the server then understands (a modification time that is set stays).</summary>
	public bool AdvertiseMfmt { get; set; }

	/// <summary>When set, the reply to <c>MLST</c> for a name that is not there, instead of <c>550</c>: a server that says "501" for a name that it cannot make sense of.</summary>
	public string? NotFoundReply { get; set; }

	/// <summary>What the server says to <c>PWD</c>: the folder in which the connection starts.</summary>
	public string WorkingDirectory { get; set; } = "/";

	/// <summary>
	/// Folders that the server has (their names, as paths). The machine-readable answer for one says <c>dir</c>, and a listing of one has the files that are directly in it. Without any, the server has no folders
	/// and lists every file that it has whatever folder is asked for.
	/// </summary>
	public HashSet<string> Directories { get; } = new(StringComparer.Ordinal);

	/// <summary>When set, the reply to every <c>MKD</c>. Without it the server answers 502: it makes no folders, and what a test looks at is what the client asked for.</summary>
	public string? MakeDirectoryReply { get; set; }

	/// <summary>Called, with the argument, when <c>RNFR</c> arrives: where a test makes something appear between the look at the target of a rename and the rename.</summary>
	public Action<string>? OnRenameFrom { get; set; }

	/// <summary>What happens on the data connection of a <c>LIST</c>. The default writes a line for every file in the style of <c>ls -l</c>.</summary>
	public Func<FakeTransfer, Task>? OnList { get; set; }

	/// <summary>Completes when the first control connection has ended, however it ended: the way a test sees that a client has shut its connection down.</summary>
	public Task ControlClosed => _controlClosed.Task;

	/// <summary>When set, the verbs (of the commands that come in) at which the server resets the connection instead of answering: a server that dies in the middle of a conversation.</summary>
	public Func<string, bool>? ResetOn { get; set; }

	/// <summary>When set, the verbs (of the commands that come in) that the server reads and does not answer, with the connection open: a server that has stopped talking.</summary>
	public Func<string, bool>? IgnoreOn { get; set; }

	/// <summary>
	/// Ends what the server sends on the control connections (the client reads the end of the stream) and goes on reading and not answering whatever arrives, so that nothing is reset: how a connection
	/// looks to a client after the server closed it while the client was silent. The library does not take that for a lost connection and waits for the reply that does not come.
	/// </summary>
	public void HalfCloseControl()
	{
		Volatile.Write(ref _halfClosed, true);

		foreach (TcpClient client in _clients)
		{
			try
			{
				client.Client.Shutdown(SocketShutdown.Send);
			}
			catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
			{
				// Gone already.
			}
		}
	}

	/// <summary>Awaited, with the argument, before a <c>DELE</c> is answered: where a test makes the server slow.</summary>
	public Func<string, Task>? OnDelete { get; set; }

	/// <summary>Awaited, with the argument, before an <c>RMD</c> is answered with <c>250</c>. Without it the server removes no folders and answers 502.</summary>
	public Func<string, Task>? OnRemoveDirectory { get; set; }

	/// <summary>
	/// True: the server answers for a name in any spelling, as one on a file system that does not tell upper case from lower case does, and lists the names as they were made. Names that differ only by case may
	/// still be stored side by side: the server that is not sure which one is meant takes the first in name order.
	/// </summary>
	public bool LookupIgnoresCase { get; set; }

	public static FakeFtpServer Start()
		=> new(IPAddress.Loopback);

	/// <summary>A server on the IPv6 loopback address. It refuses <c>PASV</c>, which cannot carry such an address.</summary>
	/// <exception cref="IntegrationPrerequisiteMissingException">This machine cannot listen on the IPv6 loopback address.</exception>
	public static FakeFtpServer StartOnIpv6()
	{
		try
		{
			return new FakeFtpServer(IPAddress.IPv6Loopback);
		}
		catch (SocketException ex)
		{
			throw new IntegrationPrerequisiteMissingException("This machine cannot listen on the IPv6 loopback address: " + ex.Message);
		}
	}

	public FakeFile Add(string path, byte[] content, DateTimeOffset? modified = null)
	{
		FakeFile file = new(content, modified ?? new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
		Files[path] = file;

		return file;
	}

	/// <summary>The file that a request for <paramref name="path"/> means: the one with exactly that name or, with <see cref="LookupIgnoresCase"/>, the first one that has the name in some spelling.</summary>
	internal bool TryFind(string path, out string name, [NotNullWhen(true)] out FakeFile? file)
	{
		if (Files.TryGetValue(path, out file))
		{
			name = path;

			return true;
		}

		if (LookupIgnoresCase)
		{
			foreach ((string candidate, FakeFile known) in Files.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
			{
				if (string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase))
				{
					name = candidate;
					file = known;

					return true;
				}
			}
		}

		name = path;
		file = null;

		return false;
	}

	/// <param name="port">The port to connect to when it is not the server's own: where a proxy that records the connection listens.</param>
	public Task<FtpSession> ConnectAsync(CancellationToken cancellationToken, FtpOptions? options = null, ILogger? logger = null, int? port = null)
		=> FtpSession.ConnectAsync(
			new FtpConnectionOptions { Host = _address.ToString(), Port = port ?? Port, UserName = "tester", Password = "not-a-secret", Encryption = FtpEncryption.None, ConnectTimeout = TimeSpan.FromSeconds(10), Logger = logger },
			options ?? FtpTestServer.QuietOptions,
			cancellationToken);

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);
		_listener.Stop();

		foreach (TcpClient client in _clients)
			client.Dispose();

		try
		{
			await Task.WhenAll([Accepting, .. _connections]).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException or TimeoutException)
		{
			// Everything is closed under the connections that were running.
		}

		_stop.Dispose();
	}

	private async Task AcceptAsync()
	{
		try
		{
			while (!_stop.IsCancellationRequested)
			{
				TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
				_clients.Add(client);
				_connections.Add(Task.Run(() => ServeAsync(client)));
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
		{
			// The server is being disposed.
		}
	}

	private async Task ServeAsync(TcpClient client)
	{
		TcpListener? passive = null;

		try
		{
			NetworkStream stream = client.GetStream();
			using StreamReader reader = new(stream, new UTF8Encoding(false));
			await using StreamWriter writer = new(stream, new UTF8Encoding(false)) { AutoFlush = true };

			async Task Reply(string text)
				=> await writer.WriteAsync(text + "\r\n").ConfigureAwait(false);

			await Reply("220 Fake FTP server.").ConfigureAwait(false);

			long restart = 0;
			string? renameFrom = null;

			while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
			{
				Commands.Enqueue(line);
				Timeline.Enqueue((_clock.Elapsed, line));

				int space = line.IndexOf(' ', StringComparison.Ordinal);
				string command = (space < 0 ? line : line[..space]).ToUpperInvariant();
				string argument = space < 0 ? string.Empty : line[(space + 1)..];

				if (Volatile.Read(ref _halfClosed) || IgnoreOn?.Invoke(command) is true)
					continue;

				if (ResetOn?.Invoke(command) is true)
				{
					// Closing with a timeout of zero sends a reset on every system. A client that is only disposed after a zero linger ends in an orderly close on Windows, because
					// the stream shuts the connection down before it closes it (probe on a Windows runner, 2026-11-30).
					client.Client.Close(0);

					return;
				}

				switch (command)
				{
					case "USER":
						await Reply("331 Password, please.").ConfigureAwait(false);
						break;
					case "PASS":
						await Reply("230 Logged in.").ConfigureAwait(false);
						break;
					case "FEAT":
						{
							StringBuilder features = new("211-Features:\r\n");

							if (AdvertiseMachineListing)
								features.Append(OmitModifiedTime ? " MLST type*;size*;\r\n" : " MLST type*;size*;modify*;\r\n");

							features.Append(" REST STREAM\r\n SIZE\r\n");

							if (!OmitModifiedTime)
								features.Append(" MDTM\r\n");

							if (AdvertiseMfmt)
								features.Append(" MFMT\r\n");

							if (AdvertiseEpsv)
								features.Append(" EPSV\r\n");

							features.Append(" UTF8\r\n211 End");

							await Reply(features.ToString()).ConfigureAwait(false);

							break;
						}
					case "OPTS" or "TYPE" or "NOOP" or "SITE" or "CWD":
						await Reply("200 Done.").ConfigureAwait(false);
						break;
					case "SYST":
						await Reply("215 UNIX Type: L8").ConfigureAwait(false);
						break;
					case "PWD":
						await Reply($"257 \"{WorkingDirectory}\" is the current directory.").ConfigureAwait(false);
						break;
					case "QUIT":
						await Reply("221 Goodbye.").ConfigureAwait(false);
						return;
					case "MLST":
						await Reply(TryFind(argument, out _, out FakeFile? known)
							? $"250-Listing {argument}\r\n type=file;size={known.Content.Length.ToString(CultureInfo.InvariantCulture)};{(OmitModifiedTime ? string.Empty : $"modify={Stamp(known.Modified)};")}{known.MachineFacts} {argument}\r\n250 End"
							: Directories.Contains(argument)
								? $"250-Listing {argument}\r\n type=dir;{(OmitModifiedTime ? string.Empty : $"modify={Stamp(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero))};")} {argument}\r\n250 End"
								: NotFoundReply ?? "550 Not found.").ConfigureAwait(false);
						break;
					case "SIZE":
						await Reply(TryFind(argument, out _, out FakeFile? sized) ? $"213 {sized.Content.Length.ToString(CultureInfo.InvariantCulture)}" : "550 Not found.").ConfigureAwait(false);
						break;
					case "MDTM":
						await Reply(OmitModifiedTime ? "502 Not implemented." : TryFind(argument, out _, out FakeFile? timed) ? $"213 {Stamp(timed.Modified)}" : "550 Not found.").ConfigureAwait(false);
						break;
					case "EPSV":
						passive?.Stop();
						passive = new TcpListener(_address, 0);
						passive.Start();
						await Reply($"229 Entering Extended Passive Mode (|||{((IPEndPoint)passive.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture)}|)").ConfigureAwait(false);
						break;
					case "PASV":
						if (_address.AddressFamily is AddressFamily.InterNetworkV6)
						{
							await Reply("522 PASV cannot carry an IPv6 address; use EPSV.").ConfigureAwait(false);
							break;
						}

						passive?.Stop();
						passive = new TcpListener(_address, 0);
						passive.Start();

						int port = ((IPEndPoint)passive.LocalEndpoint).Port;
						await Reply($"227 Entering Passive Mode (127,0,0,1,{(port / 256).ToString(CultureInfo.InvariantCulture)},{(port % 256).ToString(CultureInfo.InvariantCulture)})").ConfigureAwait(false);
						break;
					case "REST":
						restart = long.Parse(argument, CultureInfo.InvariantCulture);
						await Reply("350 Restarting.").ConfigureAwait(false);
						break;
					case "RNFR":
						renameFrom = argument;
						OnRenameFrom?.Invoke(argument);
						await Reply("350 Ready for the new name.").ConfigureAwait(false);
						break;
					case "MKD":
						await Reply(MakeDirectoryReply ?? "502 Not implemented.").ConfigureAwait(false);
						break;
					case "RMD" when OnRemoveDirectory is not null:
						await OnRemoveDirectory(argument).ConfigureAwait(false);
						await Reply("250 Removed.").ConfigureAwait(false);
						break;
					case "RNTO":
						if (RenameToReply is { } renameReply)
						{
							renameFrom = null;
							await Reply(renameReply).ConfigureAwait(false);
							break;
						}

						if (renameFrom is not null && Files.TryRemove(renameFrom, out FakeFile? moved))
						{
							// A server that does not tell upper case from lower case replaces the file that it has under another spelling.
							if (TryFind(argument, out string replaced, out _))
								Files.TryRemove(replaced, out _);

							Files[argument] = moved;
							await Reply("250 Renamed.").ConfigureAwait(false);
						}
						else
						{
							await Reply("550 Not found.").ConfigureAwait(false);
						}

						renameFrom = null;
						break;
					case "DELE":
						if (OnDelete is { } slowDelete)
							await slowDelete(argument).ConfigureAwait(false);

						await Reply(TryFind(argument, out string deleted, out _) && Files.TryRemove(deleted, out _) ? "250 Deleted." : "550 Not found.").ConfigureAwait(false);
						break;
					case "MFMT":
						{
							string[] parts = argument.Split(' ', 2);

							if (parts.Length is 2 && TryFind(parts[1], out _, out FakeFile? touched))
							{
								touched.Modified = DateTimeOffset.ParseExact(parts[0], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
								await Reply("213 Set.").ConfigureAwait(false);
							}
							else
							{
								await Reply("550 Not found.").ConfigureAwait(false);
							}

							break;
						}

					case "LIST" or "RETR" or "STOR":
						{
							TcpListener? listener = passive;
							passive = null;

							if (listener is null)
							{
								await Reply("425 Use EPSV first.").ConfigureAwait(false);
								break;
							}

							if (command is "STOR" && StorRefusal is { } refusal)
							{
								listener.Stop();
								await Reply(refusal).ConfigureAwait(false);
								break;
							}

							await Reply("150 Opening the data connection.").ConfigureAwait(false);

							bool alive = await TransferAsync(listener, command, argument, restart, Reply).ConfigureAwait(false);
							restart = 0;

							if (!alive)
								return;

							break;
						}

					default:
						await Reply("502 Not implemented.").ConfigureAwait(false);
						break;
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
		{
			// The client went away, or the server is being disposed.
		}
		finally
		{
			passive?.Stop();
			client.Dispose();
			_controlClosed.TrySetResult();
		}
	}

	/// <returns><see langword="false"/> when the control connection is to be closed.</returns>
	private async Task<bool> TransferAsync(TcpListener listener, string command, string path, long restart, Func<string, Task> reply)
	{
		using TcpClient data = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
		_clients.Add(data);
		listener.Stop();

		FakeTransfer transfer = new()
		{
			Server = this,
			Path = path,
			RestartAt = restart,
			Data = data.GetStream(),
			Token = _stop.Token,
		};

		try
		{
			Func<FakeTransfer, Task> script = command switch
			{
				"LIST" => OnList ?? ListAsync,
				"RETR" => OnRetr ?? SendFileAsync,
				_ => OnStor ?? StoreAsync,
			};

			await script(transfer).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
		{
			transfer.FinalReply = "426 The data connection was closed.";
		}

		if (transfer.DropControl)
			return false;

		// The data connection ends before the reply is sent, as it does on a real server.
		data.Dispose();

		if (!transfer.SendNoReply)
			await reply(transfer.FinalReply ?? "226 Transfer complete.").ConfigureAwait(false);

		return true;
	}

	private static async Task SendFileAsync(FakeTransfer transfer)
	{
		if (!transfer.Server.TryFind(transfer.Path, out _, out FakeFile? file))
		{
			transfer.FinalReply = "550 Not found.";

			return;
		}

		long from = transfer.Server.HonorRest ? transfer.RestartAt : 0;

		await transfer.Data.WriteAsync(file.Content.AsMemory((int)from), transfer.Token).ConfigureAwait(false);
	}

	private static async Task StoreAsync(FakeTransfer transfer)
	{
		using MemoryStream received = new();

		await transfer.Data.CopyToAsync(received, transfer.Token).ConfigureAwait(false);

		// A server that does not tell upper case from lower case writes into the file that it has under another spelling.
		string name = transfer.Server.TryFind(transfer.Path, out string existing, out _) ? existing : transfer.Path;

		transfer.Server.Files[name] = new FakeFile(received.ToArray(), DateTimeOffset.UtcNow);
	}

	private async Task ListAsync(FakeTransfer transfer)
	{
		// The argument may begin with the option that asks for the entries that start with a dot.
		string argument = transfer.Path.StartsWith("-a", StringComparison.Ordinal) ? transfer.Path[2..].TrimStart() : transfer.Path;
		string folder = argument.Length is 0 ? "/" : argument;
		bool inFolder = Directories.Contains(folder);
		StringBuilder text = new();

		foreach ((string path, FakeFile file) in Files.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
		{
			if (inFolder && !string.Equals(ParentOf(path), folder, StringComparison.Ordinal))
				continue;

			string name = inFolder ? path[(folder.Length + 1)..] : path.TrimStart('/');
			string kind = file.ListedAsLinkTo is null ? "-rw-r--r--" : "lrwxrwxrwx";
			string target = file.ListedAsLinkTo is { } to ? $" -> {to}" : string.Empty;

			text.Append(CultureInfo.InvariantCulture, $"{kind} 1 user group {file.Content.Length} Jan  2  2020 {name}{target}\r\n");
		}

		await transfer.Data.WriteAsync(Encoding.UTF8.GetBytes(text.ToString()), _stop.Token).ConfigureAwait(false);
	}

	private static string ParentOf(string path)
	{
		int slash = path.LastIndexOf('/');

		return slash <= 0 ? "/" : path[..slash];
	}

	private string Stamp(DateTimeOffset time)
		=> time.UtcDateTime.ToString(GiveFractionsOfSeconds ? "yyyyMMddHHmmss.fff" : "yyyyMMddHHmmss", CultureInfo.InvariantCulture);
}
