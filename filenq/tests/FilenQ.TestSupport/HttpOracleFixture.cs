// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FilenQ.TestSupport;

/// <summary>A request as the independent server parsed it.</summary>
/// <param name="Method">The method of the request line.</param>
/// <param name="Target">The target of the request line, as it came.</param>
/// <param name="Version">The version of the request line, for example <c>HTTP/1.1</c>.</param>
/// <param name="Headers">Every header in the order it came, with the case it was written in.</param>
/// <param name="Body">The bytes of the body.</param>
public sealed record OracleRequest(string Method, string Target, string Version, IReadOnlyList<(string Name, string Value)> Headers, byte[] Body)
{
	public string? Header(string name)
		=> Headers.Where(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Select(static h => h.Value).FirstOrDefault();
}

/// <summary>
/// A throwaway HTTP server on the loopback address (<c>http.server</c> of Python's standard library, driven by <c>Oracles/http_oracle.py</c>) that serves a directory and a few routes that make a
/// client visible, and keeps a log of every request as it parsed it. It is a separate implementation of HTTP/1.x, so what the probe does against it is evidence about the probe. Everything is
/// generated per run and removed afterwards.
/// </summary>
/// <remarks>Needs a Python 3 (no packages): found in <c>FILENQ_TEST_PYTHON</c> or as <c>python3</c>. Written for Linux and macOS and run there only (see <see cref="ToolLocator"/>).</remarks>
public sealed class HttpOracleFixture : IAsyncDisposable
{
	private const string ScriptResource = "http_oracle.py";

	private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

	private readonly ManagedProcess _process;
	private readonly TempDirectory _directory;
	private readonly HttpClient _client;

	private HttpOracleFixture(ManagedProcess process, TempDirectory directory, int port, string root)
	{
		_process = process;
		_directory = directory;
		Port = port;
		RootDirectory = root;
		_client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/"), Timeout = TimeSpan.FromSeconds(30) };
	}

	public int Port { get; }

	/// <summary>The directory that the server serves; the fixture puts <c>hello.txt</c>, <c>binary.bin</c> and <c>docs/index.html</c> there.</summary>
	public string RootDirectory { get; }

	public string Url(string pathAndQuery)
		=> $"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}{pathAndQuery}";

	/// <param name="protocol"><c>1.1</c> (keep-alive and chunked answers) or <c>1.0</c> (every answer ends with the connection).</param>
	public static async Task<HttpOracleFixture> StartAsync(string protocol = "1.1")
	{
		string python = ToolLocator.Python3;
		TempDirectory directory = new("filenq-http");

		try
		{
			string root = directory.Combine("root");

			Directory.CreateDirectory(Path.Combine(root, "docs"));
			await File.WriteAllTextAsync(Path.Combine(root, "hello.txt"), "Hello from the oracle.\n").ConfigureAwait(false);
			await File.WriteAllTextAsync(Path.Combine(root, "docs", "index.html"), "<html><body>docs</body></html>\n").ConfigureAwait(false);
			await File.WriteAllBytesAsync(Path.Combine(root, "binary.bin"), [.. Enumerable.Range(0, 256).Select(static i => (byte)i)]).ConfigureAwait(false);

			string script = directory.Combine(ScriptResource);

			await File.WriteAllTextAsync(script, ReadScript()).ConfigureAwait(false);

			ManagedProcess process = ManagedProcess.Start(python, [script, "--root", root, "--protocol", protocol]);

			try
			{
				int port = await WaitForReadyAsync(process).ConfigureAwait(false);

				return new HttpOracleFixture(process, directory, port, root);
			}
			catch
			{
				await process.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}
		catch
		{
			directory.Dispose();
			throw;
		}
	}

	/// <summary>The requests that the server received since the start or the last <see cref="ResetLogAsync"/>, as it parsed them.</summary>
	public async Task<IReadOnlyList<OracleRequest>> ReadLogAsync(CancellationToken cancellationToken = default)
	{
		string json = await _client.GetStringAsync("__log", cancellationToken).ConfigureAwait(false);

		using JsonDocument document = JsonDocument.Parse(json);

		return [.. document.RootElement.EnumerateArray().Select(Parse)];
	}

	public async Task ResetLogAsync(CancellationToken cancellationToken = default)
	{
		using HttpResponseMessage response = await _client.GetAsync("__reset", cancellationToken).ConfigureAwait(false);

		_ = response.EnsureSuccessStatusCode();
	}

	/// <summary>Parses the body of an answer of the <c>/echo</c> route.</summary>
	public static OracleRequest ParseEcho(string json)
	{
		using JsonDocument document = JsonDocument.Parse(json);

		return Parse(document.RootElement);
	}

	public async ValueTask DisposeAsync()
	{
		_client.Dispose();
		await _process.DisposeAsync().ConfigureAwait(false);
		_directory.Dispose();
	}

	private static OracleRequest Parse(JsonElement element)
		=> new(
			element.GetProperty("method").GetString()!,
			element.GetProperty("target").GetString()!,
			element.GetProperty("version").GetString()!,
			[.. element.GetProperty("headers").EnumerateArray().Select(static pair => (pair[0].GetString()!, pair[1].GetString()!))],
			Convert.FromHexString(element.GetProperty("body_hex").GetString()!));

	private static async Task<int> WaitForReadyAsync(ManagedProcess process)
	{
		bool ready = await TestWait.UntilAsync(() => process.HasExited || process.Output.Contains("READY ", StringComparison.Ordinal), StartTimeout).ConfigureAwait(false);

		if (process.HasExited || !ready)
			throw new InvalidOperationException($"The HTTP test server did not start. Output:{Environment.NewLine}{process.Output}");

		foreach (string line in process.Output.Split('\n'))
		{
			string trimmed = line.Trim();

			if (trimmed.StartsWith("READY ", StringComparison.Ordinal) && int.TryParse(trimmed.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out int port))
				return port;
		}

		throw new InvalidOperationException($"The HTTP test server did not say which port it listens on. Output:{Environment.NewLine}{process.Output}");
	}

	private static string ReadScript()
	{
		using Stream stream = typeof(HttpOracleFixture).Assembly.GetManifestResourceStream(ScriptResource)
			?? throw new InvalidOperationException($"The resource {ScriptResource} is not part of {typeof(HttpOracleFixture).Assembly.GetName().Name}.");
		using StreamReader reader = new(stream);

		return reader.ReadToEnd();
	}
}
