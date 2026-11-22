// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// What a program can make the window show or do: a title (text from a stranger), a link (an address that anything can name), and what the host
/// tells a person. Each is cleaned or checked first, and a window that fails must neither stop the terminal nor leak what it was given into the log.
/// </summary>
[TestClass]
public sealed class TerminalHostUiTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private async Task WaitForMarkerAsync(HostHarness harness, string marker)
	{
		harness.Receive(Page.Input(marker));

		await WaitUntilAsync(() => harness.Session.WrittenText.EndsWith(marker, StringComparison.Ordinal), Patience, "the marker that was typed after", Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_title_is_cleaned_and_shown()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Title("anna@build-01: ~/src"));
		harness.Receive(Page.Title("a\u001bb\u202ec\u0007"));

		await WaitForMarkerAsync(harness, "z");

		CollectionAssert.AreEqual(new[] { "anna@build-01: ~/src", "abc" }, harness.Ui.Titles.ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_title_that_is_nothing_clears_the_title_and_one_that_is_too_long_is_cut()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Title(string.Empty));
		harness.Receive(Page.Title("\u001b\u0007"));
		harness.Receive(Page.Title(new string('t', BridgeLimits.MaxTitleChars)));

		await WaitForMarkerAsync(harness, "z");

		Assert.AreEqual(3, harness.Ui.Titles.Count);
		Assert.IsNull(harness.Ui.Titles[0]);
		Assert.IsNull(harness.Ui.Titles[1]);
		Assert.AreEqual(BridgeLimits.MaxShownTitleChars, harness.Ui.Titles[2]!.Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_fails_to_show_a_title_is_logged_by_the_type_of_its_error_and_the_terminal_goes_on()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnTitle = static _ => throw new InvalidOperationException("TITLE-WINDOW-SECRET");

		_ = harness.StartReady();

		harness.Receive(Page.Title("TITLE-SECRET"));

		await WaitForMarkerAsync(harness, "z");

		Assert.IsTrue(harness.LogMentions(nameof(InvalidOperationException)));
		Assert.IsFalse(harness.LogMentions("TITLE-WINDOW-SECRET"));
		Assert.IsFalse(harness.LogMentions("TITLE-SECRET"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_is_offered_to_the_person_in_the_form_that_will_be_opened()
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Link("HTTPS://Example.org/a?b=c"));

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 1, Patience, "the link", Token);

		Assert.AreEqual("https://example.org/a?b=c", harness.Ui.Links.Single().AbsoluteUri);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("javascript:alert(1)")]
	[DataRow("file:///etc/passwd")]
	[DataRow("ms-settings:network")]
	[DataRow("https://bank.example@evil.example/")]
	[DataRow("https://example.org/a b")]
	[DataRow("not an address")]
	public async Task A_link_that_is_not_a_plain_web_address_is_never_offered_and_is_logged_without_its_text(string link)
	{
		await using HostHarness harness = new(Token);

		_ = harness.StartReady();

		harness.Receive(Page.Link(link));

		await WaitForMarkerAsync(harness, "z");

		Assert.AreEqual(0, harness.Ui.OpenCalls);
		Assert.IsTrue(harness.LogMentions("not a plain web address"));
		Assert.IsFalse(harness.LogMentions(link));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Links_are_offered_one_at_a_time_and_in_order()
	{
		await using HostHarness harness = new(Token);
		TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Ui.OnOpenLink = async (link, cancellationToken) =>
		{
			if (link.Host is "first.example")
				await gate.Task.WaitAsync(cancellationToken);
		};

		_ = harness.StartReady();

		harness.Receive(Page.Link("https://first.example/"));
		harness.Receive(Page.Link("https://second.example/"));

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 1, Patience, "the first link", Token);
		await Task.Delay(Absence, Token);

		Assert.AreEqual(1, harness.Ui.OpenCalls, "the second waits until the person has dealt with the first");

		gate.SetResult();

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 2, Patience, "the second link", Token);

		CollectionAssert.AreEqual(new[] { "first.example", "second.example" }, harness.Ui.Links.Select(static link => link.Host).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_fails_to_open_a_link_is_logged_by_the_type_of_its_error_and_the_next_link_is_served()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnOpenLink = static (link, _) => link.Host is "bad.example" ? throw new InvalidOperationException("LINK-WINDOW-SECRET") : ValueTask.CompletedTask;

		_ = harness.StartReady();

		harness.Receive(Page.Link("https://bad.example/"));
		harness.Receive(Page.Link("https://good.example/"));

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 2, Patience, "both links", Token);

		Assert.IsTrue(harness.LogMentions(nameof(InvalidOperationException)));
		Assert.IsFalse(harness.LogMentions("LINK-WINDOW-SECRET"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_window_that_fails_to_report_a_problem_does_not_stop_the_terminal()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnProblem = static _ => throw new InvalidOperationException("PROBLEM-WINDOW-SECRET");

		_ = harness.StartReady();

		harness.Receive(Page.Paste(new string('p', BridgeLimits.MaxPasteChars + 1)));

		await WaitUntilAsync(() => harness.Ui.Problems.Count == 1, Patience, "the report", Token);
		await WaitForMarkerAsync(harness, "z");

		Assert.IsTrue(harness.LogMentions(nameof(InvalidOperationException)));
		Assert.IsFalse(harness.LogMentions("PROBLEM-WINDOW-SECRET"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_is_open_when_the_host_stops_is_canceled()
	{
		await using HostHarness harness = new(Token);
		bool canceled = false;

		harness.Ui.OnOpenLink = async (_, cancellationToken) =>
		{
			try
			{
				await Task.Delay(Timeout.Infinite, cancellationToken);
			}
			catch (OperationCanceledException)
			{
				canceled = true;

				throw;
			}
		};

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Link("https://example.org/"));

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 1, Patience, "the link", Token);

		await harness.Host.DisposeAsync();

		_ = await run.WaitAsync(Patience, Token);

		Assert.IsTrue(canceled);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_links_that_wait_behind_one_that_is_open_when_the_host_stops_are_never_offered()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnOpenLink = static async (_, cancellationToken) => await Task.Delay(Timeout.Infinite, cancellationToken);

		Task<TerminalHostEnd> run = harness.StartReady();

		harness.Receive(Page.Link("https://first.example/"));
		harness.Receive(Page.Link("https://second.example/"));
		harness.Receive(Page.Link("https://third.example/"));

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 1, Patience, "the first link", Token);

		await harness.Host.DisposeAsync();

		_ = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(1, harness.Ui.OpenCalls, "the person never saw the others, and they were not offered with a token that is canceled");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Nothing_that_is_typed_pasted_titled_linked_or_printed_is_ever_logged_however_the_window_fails()
	{
		await using HostHarness harness = new(Token);

		harness.Ui.OnTitle = static _ => throw new InvalidOperationException("EXCEPTION-SECRET-TITLE");
		harness.Ui.OnOpenLink = static (_, _) => throw new InvalidOperationException("EXCEPTION-SECRET-LINK");
		harness.Ui.OnConfirmPaste = static (_, _) => throw new InvalidOperationException("EXCEPTION-SECRET-PASTE");

		harness.Session.Print("OUTPUT-SECRET and \u001b]0;TITLE-IN-OUTPUT-SECRET\u0007\r\n");

		_ = harness.StartReady();

		harness.Receive(Page.Input("TYPED-SECRET\r"));
		harness.Receive(Page.Binary("BINARY-SECRET"u8.ToArray()));
		harness.Receive(Page.Paste("PASTE-SECRET\nsecond line"));
		harness.Receive(Page.Paste("PASTE-SECRET-SINGLE"));
		harness.Receive(Page.Title("TITLE-SECRET"));
		harness.Receive(Page.Link("https://link-secret.example/LINK-SECRET"));
		harness.Receive("""{"t":"input","d":"REFUSED-SECRET","extra":1}""");
		harness.Receive("not json REFUSED-SECRET-TWO");
		harness.Receive("""{"t":"link","u":"javascript:LINK-REFUSED-SECRET"}""");

		await WaitUntilAsync(() => harness.Ui.OpenCalls == 1 && harness.Ui.ConfirmCalls == 1 && harness.Ui.Titles.Count == 1, Patience, "every window callback", Token);
		await WaitForMarkerAsync(harness, "z");
		await WaitUntilAsync(() => harness.Surface.Text.Contains("OUTPUT-SECRET", StringComparison.Ordinal), Patience, "the output", Token);

		string log = string.Join(Environment.NewLine, harness.Logger.Messages);

		foreach (string secret in new[] { "SECRET", "TYPED", "BINARY", "PASTE", "TITLE", "LINK", "OUTPUT" })
		{
			Assert.IsFalse(log.Contains(secret, StringComparison.Ordinal), $"'{secret}' is in the log: {log}");
		}

		Assert.IsTrue(log.Contains(nameof(InvalidOperationException), StringComparison.Ordinal), "the failures were logged, by type");
	}
}
