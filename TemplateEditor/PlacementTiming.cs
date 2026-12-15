using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TemplateEditor;

internal static class PlacementTiming
{
	private static readonly bool Enabled = File.Exists(Path.Combine(AddinConfiguration.LocalUserDataDirectoryPath, "placement-timing.enabled"));
	private static long _lastPreviewSample;

	internal static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

	internal static long SamplePreview()
	{
		long now = Start();
		if (now == 0) return 0;
		long previous = Interlocked.Read(ref _lastPreviewSample);
		if (previous != 0 && Stopwatch.GetElapsedTime(previous, now) < TimeSpan.FromSeconds(1)) return 0;
		return Interlocked.CompareExchange(ref _lastPreviewSample, now, previous) == previous ? now : 0;
	}

	internal static void Record(string stage, long start, int count = -1)
	{
		if (start == 0) return;
		string elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture);
		string volume = count < 0 ? "" : $" count={count}";
		_ = Task.Run(() => LogService.Write($"Placement timing | {stage} | {elapsed} ms{volume}"));
	}
}
