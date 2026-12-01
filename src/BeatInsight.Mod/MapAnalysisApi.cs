using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeatInsight.Core;
using BeatInsight.Formats;
using IPA.Utilities.Async;

namespace BeatInsight.Mod;

[Flags]
public enum MapMetrics
{
    None = 0,
    Timeline = 1,
    Average = 2,
    Peak = 4,
    Median = 8,
    OwnDeaths = 16,
    ImportedDeaths = 32,
    All = Timeline | Average | Peak | Median | OwnDeaths | ImportedDeaths
}

public readonly struct HandValues
{
    public double Left { get; }
    public double Right { get; }

    internal HandValues(double left, double right)
    {
        Left = left;
        Right = right;
    }
}

public sealed class MapDeathMarker
{
    public string Source { get; }
    public long Date { get; }
    public double? SongTimeSeconds { get; }
    public double? NormalizedPosition { get; }
    public string PositionStatus { get; }
    public string ColorHex { get; }
    public string MapVersionStatus { get; }
    public string? TimingSource { get; }

    internal MapDeathMarker(DeathMarker marker)
    {
        Source = marker.Source;
        Date = marker.Date;
        SongTimeSeconds = marker.SongTimeSeconds;
        NormalizedPosition = marker.NormalizedPosition;
        PositionStatus = marker.PositionStatus;
        ColorHex = marker.ColorHex;
        MapVersionStatus = marker.MapVersionStatus;
        TimingSource = marker.TimingSource;
    }
}

public sealed class MapMetricsSnapshot
{
    public string LevelId { get; }
    public string Characteristic { get; }
    public BeatmapDifficulty Difficulty { get; }
    public MapMetrics Requested { get; }
    public int SegmentCount { get; }
    public float? DurationSeconds { get; }
    public DensityTimeline? Timeline { get; }
    public IReadOnlyList<HandValues>? Average { get; }
    public IReadOnlyList<HandValues>? Peak { get; }
    public IReadOnlyList<HandValues>? Median { get; }
    public string? SwingError { get; }
    public IReadOnlyList<MapDeathMarker>? DeathMarkers { get; }
    public string OwnHistoryStatus { get; }
    public string ImportedHistoryStatus { get; }
    public string? Error { get; }

    internal MapMetricsSnapshot(MenuSelection selection, MapMetrics requested, int segmentCount,
        SelectedMapAnalysis? result, string? error)
    {
        LevelId = selection.LevelId;
        Characteristic = selection.Characteristic;
        Difficulty = selection.Key.difficulty;
        Requested = requested;
        SegmentCount = segmentCount;
        Error = error;
        if (result != null && float.IsFinite(result.Duration) && result.Duration > 0)
            DurationSeconds = result.Duration;

        if ((requested & MapMetrics.Timeline) != 0)
        {
            var reason = error ?? result?.DensityError;
            if (result?.NoteError != null && !result.IndependentDensity) reason ??= result.NoteError;
            if (!DurationSeconds.HasValue) reason ??= "Map duration is unavailable.";
            var segments = result?.Corrected.Segments;
            if (reason == null && segments?.Length == 0) segments = new float[segmentCount];
            if (reason == null && (segments?.Length != segmentCount || segments.Any(value => !float.IsFinite(value))))
                reason = "Density segments are invalid.";
            Timeline = new DensityTimeline(selection, DurationSeconds, reason == null ? segments : null, reason);
        }

        var swings = result?.SwingSegments;
        if ((requested & (MapMetrics.Average | MapMetrics.Peak | MapMetrics.Median)) != 0 && swings == null)
            SwingError = error ?? result?.NoteError ?? "Map duration is unavailable.";
        if (swings != null)
        {
            if ((requested & MapMetrics.Average) != 0)
                Average = Array.AsReadOnly(swings.Select(x => new HandValues(x.AverageLeft, x.AverageRight)).ToArray());
            if ((requested & MapMetrics.Peak) != 0)
                Peak = Array.AsReadOnly(swings.Select(x => new HandValues(x.PeakLeft, x.PeakRight)).ToArray());
            if ((requested & MapMetrics.Median) != 0)
                Median = Array.AsReadOnly(swings.Select(x => new HandValues(x.MedianLeft, x.MedianRight)).ToArray());
        }

        if (result != null && (requested & (MapMetrics.OwnDeaths | MapMetrics.ImportedDeaths)) != 0)
            DeathMarkers = Array.AsReadOnly(result.DeathMarkers.Select(x => new MapDeathMarker(x)).ToArray());
        OwnHistoryStatus = (requested & MapMetrics.OwnDeaths) == 0 ? "not-requested" : result?.OwnHistoryStatus ?? "unavailable";
        ImportedHistoryStatus = (requested & MapMetrics.ImportedDeaths) == 0 ? "not-requested" : result?.LegacyHistoryStatus ?? "unavailable";
    }
}

public static class MapAnalysisApi
{
    public const int ContractVersion = 1;

    public static async Task<MapMetricsSnapshot> AnalyzeAsync(BeatmapLevelsModel model, BeatmapKey key,
        MapMetrics metrics, int segmentCount = DensityTimeline.SegmentCount, CancellationToken cancellationToken = default)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        if (metrics == MapMetrics.None || (metrics & ~MapMetrics.All) != 0)
            throw new ArgumentOutOfRangeException(nameof(metrics));
        if (segmentCount < 1 || segmentCount > 360) throw new ArgumentOutOfRangeException(nameof(segmentCount));

        var features = AnalysisFeatures.None;
        if ((metrics & MapMetrics.Timeline) != 0) features |= AnalysisFeatures.Density;
        if ((metrics & MapMetrics.Average) != 0) features |= AnalysisFeatures.Average;
        if ((metrics & MapMetrics.Peak) != 0) features |= AnalysisFeatures.Peak;
        if ((metrics & MapMetrics.Median) != 0) features |= AnalysisFeatures.Median;
        if ((metrics & MapMetrics.OwnDeaths) != 0) features |= AnalysisFeatures.OwnDeaths;
        if ((metrics & MapMetrics.ImportedDeaths) != 0) features |= AnalysisFeatures.ImportedDeaths;

        var selection = await UnityMainThreadTaskScheduler.Factory.StartNew(() =>
        {
            if (!key.IsValid()) throw new ArgumentException("A valid beatmap key is required.", nameof(key));
            return new MenuSelection(model, key, features, null, false, LegacyTimingCapabilities.Snapshot());
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            var request = await GameMapDocuments.CaptureAsync(selection, cancellationToken, requireDuration: true).ConfigureAwait(false);
            if ((features & AnalysisFeatures.OwnDeaths) != 0)
                await RuntimeCapture.PendingHistoryWrites().ConfigureAwait(false);
            var result = await SelectedMapAnalyzer.LoadSegmentedAsync(request, segmentCount, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new MapMetricsSnapshot(selection, metrics, segmentCount, result, null);
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or Newtonsoft.Json.JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new MapMetricsSnapshot(selection, metrics, segmentCount, null, error.Message);
        }
    }
}
