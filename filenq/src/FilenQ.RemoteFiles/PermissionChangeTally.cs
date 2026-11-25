// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>
/// The numbers of a walk that changes permissions, and the reports of them that a caller sees: at most one in every interval, and one more at the end. The walk of a protocol and the one of
/// <see cref="RemotePermissionChanger"/> count in the same way, so that what they say of a tree is the same. One task runs a walk from start to end, so nothing here is locked.
/// </summary>
public sealed class PermissionChangeTally
{
	/// <summary>How many failures are kept with their path and their cause; the totals count all of them.</summary>
	public const int MaxRecordedFailures = 1000;

	private readonly IProgress<PermissionChangeProgress>? _progress;
	private readonly TimeSpan _interval;
	private readonly TimeProvider _time;
	private readonly List<PermissionChangeFailure> _failures = [];
	private int _changed;
	private int _unchanged;
	private int _links;
	private int _others;
	private int _failed;
	private long? _lastReport;

	/// <param name="progress">Told how far the work has come, or <see langword="null"/>.</param>
	/// <param name="interval">The least time between two reports; the one at the end is made whatever the time.</param>
	/// <param name="time">The clock of the interval; the system clock when <see langword="null"/>.</param>
	public PermissionChangeTally(IProgress<PermissionChangeProgress>? progress, TimeSpan interval, TimeProvider? time = null)
	{
		_progress = progress;
		_interval = interval;
		_time = time ?? TimeProvider.System;
	}

	/// <summary>Items whose permissions were written so far.</summary>
	public int ChangedCount
		=> _changed;

	private int Visited
		=> _changed + _unchanged + _links + _others + _failed;

	public void Changed()
	{
		_changed++;
		Report();
	}

	public void Unchanged()
	{
		_unchanged++;
		Report();
	}

	public void LinkSkipped()
	{
		_links++;
		Report();
	}

	public void OtherSkipped()
	{
		_others++;
		Report();
	}

	public void Failed(string path, Exception error)
	{
		_failed++;

		if (_failures.Count < MaxRecordedFailures)
			_failures.Add(new PermissionChangeFailure(path, error));

		Report();
	}

	/// <summary>Makes the last report and returns what the walk did.</summary>
	public PermissionChangeResult Finish()
	{
		Report(force: true);

		return new PermissionChangeResult(_changed, _unchanged, _links, _others, _failed, [.. _failures]);
	}

	private void Report(bool force = false)
	{
		if (_progress is null)
			return;

		long now = _time.GetTimestamp();

		if (!force && _lastReport is long last && _time.GetElapsedTime(last, now) < _interval)
			return;

		_lastReport = now;
		_progress.Report(new PermissionChangeProgress(Visited, _changed, _failed));
	}
}
