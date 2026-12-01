"""Inspect actual standard-gameplay slider prefab container boundaries.

Use the ignored UnityPy dependency target through PYTHONPATH. Serialized asset
evidence only; no Unity instantiation, injection or gameplay is executed.
"""
import argparse
import copy
import hashlib
import importlib.metadata
import json
from pathlib import Path
import UnityPy


FIELDS = ("_sliderShortPrefab", "_sliderMediumPrefab", "_sliderLongPrefab")


def verify(report):
    if report["issues"] or report["standardGameplayInstallers"] != 1:
        raise ValueError("Incomplete or ambiguous standard gameplay installer")
    if {p["field"] for p in report["prefabs"]} != set(FIELDS) or len(report["prefabs"]) != 3:
        raise ValueError("Expected all three slider prefab slots")
    for prefab in report["prefabs"]:
        if prefab["controllerClass"] != "SliderController" or prefab["movementClass"] != "SliderMovement":
            raise ValueError("Unexpected slider controller or movement component")
        if not prefab["movementOwnerInPrefab"] or prefab["contextScripts"]:
            raise ValueError("Slider movement crosses a prefab/container boundary")


def inspect(bundles):
    env = UnityPy.load(*(str(path) for path in bundles))
    files = {obj.assets_file.name: obj.assets_file for obj in env.objects}
    scenes, installers, prefabs, issues = {}, [], [], []
    for obj in env.objects:
        if obj.type.name == "AssetBundle":
            for path, asset_name in obj.read_typetree().get("m_SceneHashes", []):
                scenes[asset_name] = Path(path).stem

    def resolve(file, pointer):
        if not pointer["m_PathID"]:
            raise ValueError("Null prefab link")
        if pointer["m_FileID"]:
            file = files[file.externals[pointer["m_FileID"] - 1].path.rsplit("/", 1)[-1]]
        return file.objects[pointer["m_PathID"]]

    def script(obj, value):
        return resolve(obj.assets_file, value["m_Script"]).read_typetree()["m_ClassName"]

    for obj in env.objects:
        if obj.type.name != "MonoBehaviour" or scenes.get(obj.assets_file.name) != "StandardGameplay":
            continue
        try:
            value = obj.read_typetree()
            if not all(field in value for field in FIELDS):
                continue
            installers.append({"file": obj.assets_file.name, "id": str(obj.path_id)})
            for field in FIELDS:
                controller = resolve(obj.assets_file, value[field])
                data = controller.read_typetree()
                root = resolve(controller.assets_file, data["m_GameObject"])
                movement = resolve(controller.assets_file, data["_sliderMovement"])
                movement_data = movement.read_typetree()
                movement_owner = resolve(movement.assets_file, movement_data["m_GameObject"])
                pending, seen, scripts = [root], set(), set()
                while pending:
                    node = pending.pop()
                    identity = (node.assets_file.name, node.path_id)
                    if identity in seen:
                        raise ValueError("Slider prefab hierarchy cycle")
                    seen.add(identity)
                    for ref in node.read_typetree()["m_Component"]:
                        component = resolve(node.assets_file, ref["component"])
                        child = component.read_typetree()
                        if component.type.name == "MonoBehaviour":
                            scripts.add(script(component, child))
                        elif component.type.name in ("Transform", "RectTransform"):
                            for pointer in child["m_Children"]:
                                transform = resolve(component.assets_file, pointer)
                                pending.append(resolve(transform.assets_file, transform.read_typetree()["m_GameObject"]))
                prefabs.append({"field": field, "file": controller.assets_file.name,
                                "controllerId": str(controller.path_id), "name": root.read_typetree()["m_Name"],
                                "controllerClass": script(controller, data), "movementClass": script(movement, movement_data),
                                "movementOwnerInPrefab": (movement_owner.assets_file.name, movement_owner.path_id) in seen,
                                "objects": len(seen), "scripts": sorted(scripts),
                                "contextScripts": sorted(name for name in scripts if "Context" in name)})
        except Exception as error:
            issues.append({"id": str(obj.path_id), "error": type(error).__name__, "detail": str(error)})
    report = {"schemaVersion": 1, "readerVersion": importlib.metadata.version("UnityPy"),
              "bundles": [{"name": p.name, "sha256": hashlib.sha256(p.read_bytes()).hexdigest()} for p in bundles],
              "standardGameplayInstallers": len(installers), "installers": installers,
              "prefabs": prefabs, "issues": issues, "negativeControls": 0,
              "gameStarted": False, "menuAdmissionChanged": False,
              "scope": "Serialized standard gameplay prefab/component links and absence of nested contexts; no runtime instantiation or injection execution"}
    try:
        verify(report)
        for field, value in (("contextScripts", ["GameObjectContext"]), ("movementOwnerInPrefab", False)):
            changed = copy.deepcopy(report)
            changed["prefabs"][0][field] = value
            try:
                verify(changed)
            except ValueError:
                report["negativeControls"] += 1
                continue
            raise ValueError("Prefab contract accepted a negative control")
    except ValueError as error:
        report["issues"].append({"error": "ContractMismatch", "detail": str(error)})
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, action="append", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report = inspect(args.bundle)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(json.dumps({"prefabs": len(report["prefabs"]), "issues": len(report["issues"]), "negativeControls": report["negativeControls"]}))
    raise SystemExit(2 if report["issues"] else 0)
