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

    public static async Task<DensityTimeline> AnalyzeAsync(
        BeatmapLevelsModel model, BeatmapKey key, CancellationToken cancellationToken = default)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        var selection = await UnityMainThreadTaskScheduler.Factory.StartNew(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!key.IsValid()) throw new ArgumentException("A valid beatmap key is required.", nameof(key));
            return new MenuSelection(model, key, AnalysisFeatures.Density, null, false,
                LegacyTimingCapabilities.Snapshot());
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            var request = await GameMapDocuments.CaptureAsync(selection, cancellationToken).ConfigureAwait(false);
            var result = await SelectedMapAnalyzer.LoadAsync(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Duration <= 0 || float.IsNaN(result.Duration) || float.IsInfinity(result.Duration))
                return new DensityTimeline(selection, null, null, result.DensityError ?? "Map duration is unavailable.");
            if (result.DensityError != null)
                return new DensityTimeline(selection, result.Duration, null, result.DensityError);

            var segments = result.Corrected.Segments;
            if (segments.Length == 0) segments = new float[DensityTimeline.SegmentCount];
            if (segments.Length != DensityTimeline.SegmentCount || segments.Any(value => float.IsNaN(value) || float.IsInfinity(value)))
                return new DensityTimeline(selection, result.Duration, null, "Density segments are invalid.");
            return new DensityTimeline(selection, result.Duration, segments, null);
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or Newtonsoft.Json.JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new DensityTimeline(selection, null, null, error.Message);
        }
    }
}
