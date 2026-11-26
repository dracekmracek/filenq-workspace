// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// A request that the probe sends, checked as a whole: an address that <see cref="HttpUrl"/> accepts (http or https, no user information), a method from a short list, headers that are plain text and
/// do not set what the probe writes itself, and a body of at most <see cref="MaxBodyBytes"/>. A request that is not valid cannot be made, so nothing that reaches the wire can break the framing
/// of the message or name another host than the one that is connected to.
/// </summary>
public sealed class HttpProbeRequest
{
	/// <summary>The largest body of a request: the whole of it is kept in memory, and sent again when a redirect asks for the same method.</summary>
	public const int MaxBodyBytes = 1 << 20;

	private static readonly FrozenSet<string> Methods = new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" }.ToFrozenSet(StringComparer.Ordinal);

	private static readonly FrozenSet<string> MethodsWithBody = new[] { "POST", "PUT", "PATCH", "DELETE" }.ToFrozenSet(StringComparer.Ordinal);

	private HttpProbeRequest(HttpUrl url, string method, IReadOnlyList<HttpHeader> headers, byte[] body)
	{
		Parsed = url;
		Method = method;
		Headers = headers;
		BodyBytes = body;
	}

	/// <summary>The method in upper case.</summary>
	public string Method { get; }

	/// <summary>The address in the form that is requested: no fragment, the port only when it is not the default of the scheme, the path and the query as they go on the wire.</summary>
	public string Url => Parsed.Text;

	/// <summary>The headers that the probe sends in addition to those that it writes itself (<c>Host</c> unless one is given, <c>User-Agent</c>, <c>Accept</c>, <c>Accept-Encoding</c>, <c>Connection</c> and the length of the body).</summary>
	public IReadOnlyList<HttpHeader> Headers { get; }

	/// <summary>The body; empty for a request that has none.</summary>
	public ReadOnlyMemory<byte> Body => BodyBytes;

	internal HttpUrl Parsed { get; }

	internal byte[] BodyBytes { get; }

	/// <summary>Makes a request from what a person typed.</summary>
	/// <param name="url">The address.</param>
	/// <param name="method">The method; <c>GET</c> when empty.</param>
	/// <param name="headers">The headers; the spaces at the ends of a value are dropped.</param>
	/// <param name="body">The body; only <c>POST</c>, <c>PUT</c>, <c>PATCH</c> and <c>DELETE</c> carry one.</param>
	/// <param name="request">The request when it is valid.</param>
	/// <param name="problem">A sentence that says what is wrong, when it is not.</param>
	public static bool TryCreate(string? url, string? method, IEnumerable<HttpHeader>? headers, ReadOnlyMemory<byte> body, [NotNullWhen(true)] out HttpProbeRequest? request, [NotNullWhen(false)] out string? problem)
	{
		request = null;

		if (!HttpUrl.TryParse(url, out HttpUrl? parsed, out problem))
			return false;

		string verb = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();

		if (!Methods.Contains(verb))
		{
			problem = "The method must be one of GET, HEAD, POST, PUT, PATCH, DELETE and OPTIONS.";

			return false;
		}

		if (body.Length > MaxBodyBytes)
		{
			problem = "The body of a request is at most 1 MiB.";

			return false;
		}

		if (!body.IsEmpty && !MethodsWithBody.Contains(verb))
		{
			problem = $"A {verb} request has no body.";

			return false;
		}

		if (!HttpFields.TryNormalize(headers, out IReadOnlyList<HttpHeader> normalized, out problem))
			return false;

		request = new HttpProbeRequest(parsed, verb, normalized, body.ToArray());

		return true;
	}

	/// <summary>Makes a request, or throws when it is not valid.</summary>
	/// <exception cref="ArgumentException">The request is not valid; the message says why.</exception>
	public static HttpProbeRequest Create(string? url, string? method = null, IEnumerable<HttpHeader>? headers = null, ReadOnlyMemory<byte> body = default)
		=> TryCreate(url, method, headers, body, out HttpProbeRequest? request, out string? problem) ? request : throw new ArgumentException(problem, nameof(url));
}
