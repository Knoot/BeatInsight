# Density API v1

BeatOrbit can reference the BeatInsight plugin assembly and request a density
snapshot regardless of BeatInsight's menu settings. The client supplies the
game's initialized `BeatmapLevelsModel` and the exact `BeatmapKey` for the
active difficulty. Pass the gameplay key from the current scene setup. Keep
access to the game-owned model when setting up the integration. No BeatInsight
menu controller is needed.

```csharp
using BeatInsight.Mod;

var timeline = await DensityApi.AnalyzeAsync(beatmapLevelsModel, beatmapKey, sceneToken);
if (timeline.Status == DensityStatus.Available)
{
    // Use the values with the current gameplay key and the client's song clock.
    var values = timeline.Segments;
}
```

Call once per map or attempt and retain the immutable result for HUD updates.
Cancel when the active map changes or the scene is disposed, and ignore any
completion that no longer matches the active request. Cancellation propagates
as `OperationCanceledException`. Capture runs on Unity's main thread and
analysis runs asynchronously. Use the Unity thread to update the HUD.

An available snapshot has 90 absolute `prepared-objects/s` values in nominal
song time. Segment i ends at (i + 1) × DurationSeconds / 90 and has width
DurationSeconds / 90. The existing counter includes events exactly on an
internal boundary in the earlier window. For display, clamp the song clock
to the map duration and choose the segment at that position. A valid empty
timeline has 90 zero values. Unavailable data has an empty segment list and
a diagnostic reason. Show the ordinary timer when the series is unavailable
or the client cannot align its clock with the nominal timeline.

The API has no automatic cache across requests. Retaining the snapshot for
the active attempt avoids analysis during HUD updates. Song speed and practice
seek are handled by the client clock. Contract version is
`DensityApi.ContractVersion`.
