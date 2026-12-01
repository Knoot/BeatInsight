# BeatInsight API

Reference the BeatInsight plugin assembly. Pass the initialized game-owned
`BeatmapLevelsModel` and the active difficulty's exact `BeatmapKey`. The API
works independently of BeatInsight's menu visibility settings.

```csharp
using BeatInsight.Mod;

var result = await MapAnalysisApi.AnalyzeAsync(
    beatmapLevelsModel, beatmapKey,
    MapMetrics.Timeline | MapMetrics.Average | MapMetrics.Peak |
    MapMetrics.Median | MapMetrics.OwnDeaths,
    segmentCount: 180, cancellationToken: sceneToken);
```

Request any nonempty combination of metrics, or use `MapMetrics.All` to include
both history sources. Segment count accepts 1–360 and defaults to 90. The
existing `DensityApi.AnalyzeAsync(model, key, token)` continues to return 90
segments. Its overload with `segmentCount` requests density alone.

## Segments and units

The rows divide nominal song time into equal segments. Segment i ends at
(i + 1) × DurationSeconds / SegmentCount. Events exactly on an internal
boundary belong to the earlier segment. Timeline values are absolute
`prepared-objects/s` calculated from the prepared events.

AVG, PEAK and MEDIAN return pairs ordered by hand (Left, Right). Each pair
summarizes swing counts in the song's one-second windows within its segment.
A segment boundary can split a second. That partial window counts as a full
window, and windows with zero swings are excluded individually for each hand.
Swing grouping continues across segment boundaries. An available hand with
no swings returns zero.

Available series have the requested length. Unrequested series are null.
Check `Timeline.Status` and `Timeline.Reason` for density, `SwingError` for
swing statistics, and `Error` for failures affecting the whole request.
Some maps can provide density even when swing statistics are unavailable.

## Death history

Request `OwnDeaths` for BeatInsight's red markers and `ImportedDeaths` for
yellow legacy markers. Each marker carries its source, date, position status,
and song time and normalized position when known. The result also reports
history status per source. Markers keep their original positions regardless
of segment count. The API reads saved history on demand.

## Client lifecycle

Request a snapshot once per map or attempt and retain it for HUD updates.
Cancel when changing maps or disposing the scene and discard stale
completions. Cancellation propagates as `OperationCanceledException`.
Game data capture runs on Unity's main thread and the analysis runs on a worker.
Update the HUD on the Unity thread. Use the client clock to handle speed
changes and practice seeks in nominal song time.
