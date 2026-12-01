using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace BeatInsight.Core;

public sealed class SwingSegmentStatistics
{
    public double AverageLeft { get; private set; }
    public double AverageRight { get; private set; }
    public int PeakLeft { get; private set; }
    public int PeakRight { get; private set; }
    public double MedianLeft { get; private set; }
    public double MedianRight { get; private set; }

    public static SwingSegmentStatistics[] Calculate(MapNote[] notes, float duration, int segmentCount,
        AnalysisFeatures features, CancellationToken token)
    {
        if (segmentCount < 1 || segmentCount > 360) throw new ArgumentOutOfRangeException(nameof(segmentCount));
        if (!float.IsFinite(duration) || duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
        var bins = new Dictionary<int, int>?[segmentCount, 2];
        var previous = new MapNote?[2];
        int segment = 0;
        foreach (var note in notes)
        {
            token.ThrowIfCancellationRequested();
            if (note.Time > duration) break;
            if (note.IsFake || note.Time < 0 || note.Color is < 0 or > 1) continue;
            int hand = note.Color;
            bool swing = CompatibleAnalysis.IsSwing(note, previous[hand], corrected: true);
            previous[hand] = note;
            if (!swing) continue;

            while (segment + 1 < segmentCount && note.Time > (segment + 1) * duration / segmentCount) segment++;
            int second = (int)Math.Floor(note.Time);
            var counts = bins[segment, hand] ??= new Dictionary<int, int>();
            counts.TryGetValue(second, out int count);
            counts[second] = count + 1;
        }

        var results = new SwingSegmentStatistics[segmentCount];
        for (int i = 0; i < segmentCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var left = bins[i, 0]?.Values.ToArray() ?? Array.Empty<int>();
            var right = bins[i, 1]?.Values.ToArray() ?? Array.Empty<int>();
            var row = new SwingSegmentStatistics();
            if ((features & AnalysisFeatures.Average) != 0)
            {
                row.AverageLeft = left.Length == 0 ? 0 : left.Average();
                row.AverageRight = right.Length == 0 ? 0 : right.Average();
            }
            if ((features & AnalysisFeatures.Peak) != 0)
            {
                row.PeakLeft = left.DefaultIfEmpty().Max();
                row.PeakRight = right.DefaultIfEmpty().Max();
            }
            if ((features & AnalysisFeatures.Median) != 0)
            {
                row.MedianLeft = WindowStatistics.Median(left);
                row.MedianRight = WindowStatistics.Median(right);
            }
            results[i] = row;
        }
        return results;
    }
}
