"""Structural triage of known menu note refusals; never grants map support."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import tempfile


def read_text(path):
    with Path(path).open(encoding="utf-8-sig", newline="") as stream:
        return stream.read()


def digest(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest().upper()


def names(value):
    if isinstance(value, str):
        return {value}
    if isinstance(value, list) and all(isinstance(item, str) for item in value):
        return set(value)
    return set()


def inspect(coverage, case_directory):
    results = []
    for previous in coverage:
        if not previous.get("noteError"):
            continue
        source = previous["source"]
        # Source IDs are file names, never arbitrary input paths.
        if Path(source).name != source or "/" in source or "\\" in source:
            raise ValueError("Unsafe case source identity")
        row = {"source": source, "noteError": previous["noteError"],
               "previousStatus": previous["status"]}
        try:
            request = json.loads(read_text(Path(case_directory) / source))["request"]
            row.update(songFolder=Path(request["Folder"]).name,
                       characteristic=request["Characteristic"], difficulty=request["Difficulty"])
            folder = Path(request["Folder"]).resolve()
            selected = (folder / request["File"]).resolve()
            if not selected.is_relative_to(folder):
                raise ValueError("Beatmap file escapes its folder")
            text = read_text(selected)
            matches = digest(text) == previous.get("mapSha256")
            context = previous.get("analysisContext", {})
            matches = matches and all(context.get(key) == request[key]
                                      for key in ("Characteristic", "Difficulty", "File"))
            if not matches:
                row["observation"] = "source-changed"
                results.append(row)
                continue
            root = json.loads(text)
            version = root.get("version", root.get("_version", ""))
            major = int(version.split(".")[0])
            if major not in (2, 3):
                raise ValueError("Unsupported structural inventory format")
            old = major == 2
            key = lambda legacy, modern: legacy if old else modern
            metadata = root.get(key("_customData", "customData"), {})
            events = metadata.get(key("_customEvents", "customEvents"), [])
            event_types = Counter()
            shapes = Counter()
            players, parents, note_tracks, environment_tracks = set(), set(), set(), set()
            animations = Counter()
            for event in events:
                kind = event.get(key("_type", "t"), "missing")
                data = event.get(key("_data", "d"), {})
                event_types[kind] += 1
                shapes[(kind, tuple(sorted(data)))] += 1
                if kind == "AssignPlayerToTrack":
                    players.update(names(data.get(key("_track", "track"))))
                if kind == "AssignTrackParent":
                    parents.update(names(data.get(key("_parentTrack", "parentTrack"))))
                    parents.update(names(data.get(key("_childrenTracks", "childrenTracks"))))
            for note in root.get(key("_notes", "colorNotes"), []):
                data = note.get(key("_customData", "customData"), {})
                note_tracks.update(names(data.get(key("_track", "track"))))
                animations.update(data.get(key("_animation", "animation"), {}).keys())
            environment = metadata.get(key("_environment", "environment"), [])
            for entry in environment:
                environment_tracks.update(names(entry.get(key("_track", "track"))))
            row.update(observation="observed", version=version,
                       eventTypes=dict(sorted(event_types.items())),
                       eventShapes=[{"type": kind, "fields": list(fields), "count": count}
                                    for (kind, fields), count in shapes.most_common()],
                       playerTracks=sorted(players), parentTrackNames=len(parents),
                       noteTrackNames=len(note_tracks), environmentEntries=len(environment),
                       sharedNotePlayerNames=sorted(note_tracks & players),
                       sharedNoteEnvironmentNames=sorted(note_tracks & environment_tracks),
                       noteAnimationProperties=dict(sorted(animations.items())))
        except (OSError, ValueError, TypeError, KeyError, AttributeError) as error:
            row.update(observation="unavailable", error=type(error).__name__)
        results.append(row)
    reasons = Counter(row["noteError"].split(" (")[0] for row in results)
    return {"schemaVersion": 1, "coverageCases": len(coverage), "noteRefusals": len(results),
            "observed": sum(row["observation"] == "observed" for row in results),
            "sourceChanged": sum(row["observation"] == "source-changed" for row in results),
            "unavailable": sum(row["observation"] == "unavailable" for row in results),
            "reasons": dict(reasons.most_common()), "cases": results,
            "scope": "Structural triage of bounded noteError cases only. Beatmap decoded-text hash and selection checked; Info/settings not revalidated. Names, event counts and missing intersections do not prove isolation, native dispatch, physical geometry or support."}


def self_test():
    with tempfile.TemporaryDirectory(prefix="beatinsight-triage-") as temporary:
        folder = Path(temporary)
        root = {"version": "3.3.0", "_version": "2.0.0", "colorNotes": [
            {"customData": {"track": "player"}}], "customData": {"customEvents": [
                {"t": "AssignPlayerToTrack", "d": {"track": "player"}}]}}
        text = json.dumps(root, indent=2).replace("\n", "\r\n")
        (folder / "map.dat").write_bytes(b"\xef\xbb\xbf" + text.encode())
        request = {"Folder": str(folder), "File": "map.dat", "Characteristic": "Standard", "Difficulty": "Expert"}
        (folder / "case.result.json").write_text(json.dumps({"request": request}), encoding="utf-8")
        previous = {"source": "case.result.json", "status": "partial", "noteError": "player track", "mapSha256": digest(text),
                    "analysisContext": {key: request[key] for key in ("File", "Characteristic", "Difficulty")}}
        result = inspect([previous], folder)
        assert result["observed"] == 1 and result["cases"][0]["sharedNotePlayerNames"] == ["player"]
        assert result["cases"][0]["version"] == "3.3.0"
        (folder / "map.dat").write_text("{}", encoding="utf-8")
        assert inspect([previous], folder)["sourceChanged"] == 1
        (folder / "map.dat").unlink()
        assert inspect([previous], folder)["unavailable"] == 1
    return {"checks": 4, "status": "passed", "scope": "BOM/CRLF identity, canonical version, changed and missing sources"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("coverage", nargs="?")
    parser.add_argument("cases", nargs="?")
    parser.add_argument("output", nargs="?")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        print(json.dumps(self_test()))
        return 0
    if not all((args.coverage, args.cases, args.output)):
        parser.error("Supply coverage JSON, case directory and an ignored report output path")
    report = inspect(json.loads(read_text(args.coverage)), args.cases)
    Path(args.output).write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key != "cases"}))
    return 2 if report["sourceChanged"] or report["unavailable"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
