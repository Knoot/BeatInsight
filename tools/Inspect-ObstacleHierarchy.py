"""Inspect serialized obstacle prefab and installer/context parents without Unity.

Use the ignored UnityPy dependency target through PYTHONPATH. This produces
asset evidence; runtime container parents and scene mutations remain separate.
"""
import argparse
import copy
import hashlib
import importlib.metadata
import json
from pathlib import Path
import UnityPy


def standard_gameplay_contract(report):
    """Validate serialized premises only; this does not instantiate Unity objects."""
    def require(condition, message):
        if not condition:
            raise ValueError(message)

    require(not report["issues"], "Incomplete asset inspection")
    require(len(report["prefabs"]) == 1, "Ambiguous obstacle prefab")
    prefab = report["prefabs"][0]
    require("ObstacleController" in prefab["rootScripts"], "Missing obstacle controller")
    require("TrackLaneRing" not in prefab["subtreeScripts"], "Obstacle contains environment ring")
    require(len(prefab["chain"]) == 1, "Obstacle prefab has a parent")
    root = prefab["chain"][0]
    require(root["position"] == dict(x=0, y=0, z=0)
            and root["rotation"] == dict(x=0, y=0, z=0, w=1)
            and root["scale"] == dict(x=1, y=1, z=1), "Nonidentity obstacle prefab")
    cores = [c for c in report["contexts"] if c["scene"] == "GameCore"
             and c["contextClass"] == "SceneContext"]
    decorators = [c for c in report["contexts"] if c["scene"] == "StandardGameplay"
                  and c["contextClass"] == "SceneDecoratorContext"]
    require(len(cores) == len(decorators) == 1, "Ambiguous gameplay contexts")
    core, decorator = cores[0], decorators[0]
    require(core["parentNewObjectsUnderSceneContext"] == 0, "Scene parenting enabled")
    require("Gameplay" in (core["contractNames"] or [])
            and decorator["decoratedContractName"] == "Gameplay", "Gameplay contract mismatch")
    installers = [i for i in report["installers"] if i["scene"] == "StandardGameplay"]
    require(len(installers) == 1, "Ambiguous gameplay obstacle installer")
    installer = installers[0]
    require(installer["file"] == decorator["file"]
            and any(p["m_FileID"] == 0 and str(p["m_PathID"]) == installer["id"]
                    for p in decorator["monoInstallerRefs"]), "Installer outside gameplay decorator")
    return {"scene": "GameCore", "decorator": "StandardGameplay", "contract": "Gameplay",
            "prefabIdentity": True, "prefabHasTrackLaneRing": False,
            "parentNewObjectsUnderSceneContext": False, "runtimeVerified": False}


def contract_controls(report):
    mutations = [
        lambda r: r["prefabs"][0]["subtreeScripts"].append("TrackLaneRing"),
        lambda r: r["prefabs"][0]["chain"][0]["position"].update(y=1),
        lambda r: r["prefabs"].append(copy.deepcopy(r["prefabs"][0])),
        lambda r: next(c for c in r["contexts"] if c["scene"] == "GameCore"
                       and c["contextClass"] == "SceneContext").update(parentNewObjectsUnderSceneContext=1),
        lambda r: next(c for c in r["contexts"] if c["scene"] == "StandardGameplay"
                       and c["contextClass"] == "SceneDecoratorContext").update(decoratedContractName="Other"),
        lambda r: next(c for c in r["contexts"] if c["scene"] == "StandardGameplay"
                       and c["contextClass"] == "SceneDecoratorContext").update(monoInstallerRefs=[]),
    ]
    for mutate in mutations:
        candidate = copy.deepcopy(report)
        mutate(candidate)
        try:
            standard_gameplay_contract(candidate)
        except ValueError:
            continue
        raise ValueError("Serialized contract accepted a negative control")
    return len(mutations)


def inspect(bundles):
    env = UnityPy.load(*(str(path) for path in bundles))
    issues, prefabs, installers, contexts = [], [], [], []
    files = {obj.assets_file.name: obj.assets_file for obj in env.objects}
    prefab_keys = set()
    scene_names = {}
    for obj in env.objects:
        if obj.type.name == "AssetBundle":
            for path, asset_name in obj.read_typetree().get("m_SceneHashes", []):
                scene_names[asset_name] = Path(path).stem

    def local(objects, pointer):
        if pointer["m_FileID"] != 0 or not pointer["m_PathID"]:
            raise ValueError("Non-local or null hierarchy link")
        return objects[pointer["m_PathID"]]

    def script_name(component, data):
        pointer = data["m_Script"]
        target = component.assets_file
        if pointer["m_FileID"]:
            name = target.externals[pointer["m_FileID"] - 1].path.rsplit("/", 1)[-1]
            target = files[name]
        return target.objects[pointer["m_PathID"]].read_typetree()["m_ClassName"]

    def chain(game_object):
        objects = game_object.assets_file.objects
        data = game_object.read_typetree()
        transforms = [local(objects, ref["component"]) for ref in data["m_Component"]
                      if ref["component"]["m_FileID"] == 0
                      and local(objects, ref["component"]).type.name in ("Transform", "RectTransform")]
        if len(transforms) != 1:
            raise ValueError("Expected one owner transform")
        result, seen, transform = [], set(), transforms[0]
        while True:
            if transform.path_id in seen:
                raise ValueError("Transform cycle")
            seen.add(transform.path_id)
            value = transform.read_typetree()
            owner = local(objects, value["m_GameObject"]).read_typetree()
            result.append({"name": owner["m_Name"], "id": str(transform.path_id),
                           "position": value["m_LocalPosition"], "rotation": value["m_LocalRotation"],
                           "scale": value["m_LocalScale"], "activeSelf": bool(owner["m_IsActive"])})
            parent = value["m_Father"]
            if not parent["m_PathID"]:
                break
            transform = local(objects, parent)
        return result

    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            data = obj.read_typetree()
            is_installer = "_obstaclePrefab" in data and "_normalBasicNotePrefab" in data
            is_context = "_parentNewObjectsUnderSceneContext" in data or "_monoInstallers" in data
            if not is_installer and not is_context:
                continue
            row = {"file": obj.assets_file.name, "id": str(obj.path_id),
                   "scene": scene_names.get(obj.assets_file.name),
                   "chain": chain(local(obj.assets_file.objects, data["m_GameObject"]))}
            if is_installer:
                row["obstaclePrefabRef"] = data["_obstaclePrefab"]
                pointer = data["_obstaclePrefab"]
                target_file = obj.assets_file
                if pointer["m_FileID"]:
                    target_name = target_file.externals[pointer["m_FileID"] - 1].path.rsplit("/", 1)[-1]
                    target_file = files[target_name]
                component = target_file.objects[pointer["m_PathID"]]
                key = (target_file.name, component.path_id)
                if key not in prefab_keys:
                    prefab_keys.add(key)
                    owner = local(target_file.objects, component.read_typetree()["m_GameObject"])
                    owner_data = owner.read_typetree()
                    scripts = []
                    for ref in owner_data["m_Component"]:
                        value = local(target_file.objects, ref["component"])
                        if value.type.name == "MonoBehaviour":
                            scripts.append(script_name(value, value.read_typetree()))
                    subtree_scripts = []
                    pending, seen = [owner], set()
                    while pending:
                        node = pending.pop()
                        if node.path_id in seen:
                            raise ValueError("Prefab child cycle")
                        seen.add(node.path_id)
                        for ref in node.read_typetree()["m_Component"]:
                            value = local(target_file.objects, ref["component"])
                            if value.type.name == "MonoBehaviour":
                                subtree_scripts.append(script_name(value, value.read_typetree()))
                            elif value.type.name == "Transform":
                                for child in value.read_typetree()["m_Children"]:
                                    child_transform = local(target_file.objects, child).read_typetree()
                                    pending.append(local(target_file.objects, child_transform["m_GameObject"]))
                    prefabs.append({"source": "installer._obstaclePrefab", "file": target_file.name,
                                    "componentId": str(component.path_id), "rootScripts": scripts,
                                    "subtreeScripts": sorted(set(subtree_scripts)), "subtreeObjects": len(seen), "chain": chain(owner)})
                installers.append(row)
            if is_context:
                row["contextClass"] = script_name(obj, data)
                row["parentNewObjectsUnderSceneContext"] = data.get("_parentNewObjectsUnderSceneContext")
                row["contractNames"] = data.get("_contractNames")
                row["decoratedContractName"] = data.get("_decoratedContractName")
                row["monoInstallerRefs"] = data.get("_monoInstallers")
                contexts.append(row)
        except Exception as error:
            issues.append({"file": obj.assets_file.name, "id": str(obj.path_id), "error": type(error).__name__, "detail": str(error)})
    return {"schemaVersion": 1, "readerVersion": importlib.metadata.version("UnityPy"),
            "bundles": [{"name": path.name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest()} for path in bundles],
            "prefabs": prefabs, "installers": installers, "contexts": contexts, "issues": issues,
            "gameStarted": False, "menuAdmissionChanged": False,
            "scope": "Serialized prefab and installer/context transform chains; native Unity instantiation, active scene selection, inherited DI parents and runtime Chroma mutations not executed"}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, action="append", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report = inspect(args.bundle)
    try:
        report["standardGameplayContract"] = standard_gameplay_contract(report)
        report["negativeControls"] = contract_controls(report)
    except ValueError as error:
        report["issues"].append({"error": "ContractMismatch", "detail": str(error)})
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"prefabs": len(report["prefabs"]), "installers": len(report["installers"]),
                      "contexts": len(report["contexts"]), "issues": len(report["issues"])}))
    raise SystemExit(2 if report["issues"] or len(report["prefabs"]) != 1 or not report["installers"] else 0)
