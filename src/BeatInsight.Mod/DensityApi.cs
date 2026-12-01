using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BeatInsight.Mod;

public enum DensityStatus { Available, Unavailable }

public sealed class DensityTimeline
{
    public const int SegmentCount = 90;
    public string LevelId { get; }
    public string Characteristic { get; }
    public BeatmapDifficulty Difficulty { get; }
    public DensityStatus Status { get; }
    public string? Reason { get; }
    public float? DurationSeconds { get; }
    public string Unit => "prepared-objects/s";
    public IReadOnlyList<float> Segments { get; }

    internal DensityTimeline(MenuSelection selection, float? duration, float[]? segments, string? reason)
    {
        LevelId = selection.LevelId;
        Characteristic = selection.Characteristic;
        Difficulty = selection.Key.difficulty;
        DurationSeconds = duration;
        Status = reason == null ? DensityStatus.Available : DensityStatus.Unavailable;
        Reason = reason;
        Segments = Array.AsReadOnly(segments == null ? Array.Empty<float>() : (float[])segments.Clone());
    }
}

public static class DensityApi
{
    public const int ContractVersion = 1;

    public static Task<DensityTimeline> AnalyzeAsync(
        BeatmapLevelsModel model, BeatmapKey key, CancellationToken cancellationToken = default)
        => AnalyzeAsync(model, key, DensityTimeline.SegmentCount, cancellationToken);

    public static async Task<DensityTimeline> AnalyzeAsync(
        BeatmapLevelsModel model, BeatmapKey key, int segmentCount, CancellationToken cancellationToken = default)
        => (await MapAnalysisApi.AnalyzeAsync(model, key, MapMetrics.Timeline, segmentCount, cancellationToken)
            .ConfigureAwait(false)).Timeline!;
}
