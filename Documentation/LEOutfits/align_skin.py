"""Restore one Blender GLB skin to the joint order and bind pose of a clean LEX GLB."""

import argparse
import json
import math
import struct
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def load(path):
    raw = path.read_bytes()
    magic, version, length, size, kind = struct.unpack_from("<4sIII4s", raw)
    require((magic, version, length, kind) == (b"glTF", 2, len(raw), b"JSON"), "Expected GLB 2")
    doc = json.loads(raw[20:20 + size])
    count, kind = struct.unpack_from("<I4s", raw, 20 + size)
    data = bytearray(raw[28 + size:])
    require(kind == b"BIN\0" and count == len(data) and len(doc["buffers"]) == 1
            and "uri" not in doc["buffers"][0], "Expected one embedded binary buffer")
    require(len(doc["skins"]) == 1 and not doc.get("animations"), "Use one skin and no animations")
    require(not doc.get("extensionsRequired"), "Export plain, uncompressed GLB")
    return doc, data


def save(path, doc, data):
    text = json.dumps(doc, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode()
    text += b" " * (-len(text) % 4)
    with path.open("xb") as stream:
        stream.write(struct.pack("<4sIII4s", b"glTF", 2, 28 + len(text) + len(data), len(text), b"JSON"))
        stream.write(text)
        stream.write(struct.pack("<I4s", len(data), b"BIN\0"))
        stream.write(data)


def rows(doc, data, index, kind, allowed):
    """Return a struct and the offsets of its rows, including interleaved attributes."""
    acc = doc["accessors"][index]
    component = acc["componentType"]
    require(acc["type"] == kind and component in allowed and "sparse" not in acc
            and not acc.get("normalized"), f"Unsupported accessor {index}")
    view = doc["bufferViews"][acc["bufferView"]]
    require(view["buffer"] == 0 and "extensions" not in view, "Expected uncompressed buffer view")
    fmt = struct.Struct("<" + ("16" if kind == "MAT4" else "4") + {5121: "B", 5123: "H", 5126: "f"}[component])
    start = view.get("byteOffset", 0)
    first = start + acc.get("byteOffset", 0)
    stride = view.get("byteStride", fmt.size)
    count = acc["count"]
    require(count > 0 and stride >= fmt.size and 0 <= start <= first
            and first + stride * (count - 1) + fmt.size <= start + view["byteLength"] <= len(data),
            f"Invalid bounds on accessor {index}")
    return fmt, range(first, first + stride * count, stride)


def check_transform(node, base):
    name = node.get("name", "container")
    require("matrix" not in node and "matrix" not in base, f"Use TRS for {name}")
    for field, default in (("translation", [0, 0, 0]), ("rotation", [0, 0, 0, 1]), ("scale", [1, 1, 1])):
        a, b = node.get(field, default), base.get(field, default)
        error = math.dist(a, b)
        if field == "rotation":
            error = min(error, math.dist(a, [-v for v in b]))
        require(error <= 0.0001, f"{name} has a different rest {field} (error {error:g})")


def skeleton(doc, data):
    skin = doc["skins"][0]
    nodes = doc["nodes"]
    joints = {nodes[i]["name"]: i for i in skin["joints"]}
    require(len(joints) == len(skin["joints"]), "Duplicate joint names")
    parents = {child: i for i, node in enumerate(nodes) for child in node.get("children", [])}
    joint_ids = set(joints.values())
    hierarchy = {}
    for name, i in joints.items():
        parent = parents.get(i)
        hierarchy[name] = nodes[parent]["name"] if parent in joint_ids else None
    require(list(hierarchy.values()).count(None) == 1, "Expected one root and direct bone parenting")
    for i, node in enumerate(nodes):
        if "mesh" in node:
            require(node.get("skin") == 0, "Remove unskinned helpers from the export")
        if i not in joint_ids and parents.get(i) not in joint_ids:
            check_transform(node, {})
    fmt, offsets = rows(doc, data, skin["inverseBindMatrices"], "MAT4", {5126})
    require(len(offsets) == len(joints), "Wrong inverse bind count")
    return joints, hierarchy, fmt, offsets


def align(reference, edited, output):
    source, original = load(reference)
    doc, data = load(edited)
    target, parents, matrix, src_offsets = skeleton(source, original)
    current, actual, _, dst_offsets = skeleton(doc, data)
    require(target.keys() == current.keys(),
            f"Missing {target.keys() - current.keys()}, unexpected {current.keys() - target.keys()}")
    require(parents == actual, "Joint hierarchy differs from target")
    new_index = {name: i for i, name in enumerate(target)}
    remap = [new_index[name] for name in current]
    for old, name in enumerate(current):
        index = remap[old]
        node = doc["nodes"][current[name]]
        base = source["nodes"][target[name]]
        check_transform(node, base)
        bind = matrix.unpack_from(original, src_offsets[index])
        error = math.dist(bind, matrix.unpack_from(data, dst_offsets[old]))
        require(error <= 0.0001, f"{name} has a different inverse bind matrix (error {error:g})")
        for k in ("translation", "rotation", "scale"):
            node.pop(k, None)
            if k in base:
                node[k] = base[k]

    # All inverse binds have been checked by name. It is now safe to replace them in target order.
    for src, dst in zip(src_offsets, dst_offsets):
        data[dst:dst + matrix.size] = original[src:src + matrix.size]
    doc["skins"][0]["joints"] = [current[name] for name in target]

    # A single accessor may serve several material primitives. Remap each physical row once.
    seen = set()
    for mesh in doc["meshes"]:
        for primitive in mesh["primitives"]:
            attrs = primitive["attributes"]
            require(primitive.get("mode", 4) == 4 and {"NORMAL", "TEXCOORD_0", "TANGENT"} <= attrs.keys(),
                    "Export triangles with normals, tangents and UV0")
            require({k for k in attrs if k.startswith(("JOINTS_", "WEIGHTS_"))} == {"JOINTS_0", "WEIGHTS_0"},
                    "Expected one set of up to four influences")
            acc = doc["accessors"][attrs["JOINTS_0"]]
            joint, indices = rows(doc, data, attrs["JOINTS_0"], "VEC4", {5121, 5123})
            weight, weights = rows(doc, data, attrs["WEIGHTS_0"], "VEC4", {5126})
            require(len(indices) == len(weights) == doc["accessors"][attrs["POSITION"]]["count"],
                    "Inconsistent vertex counts")
            for i, w in zip(indices, weights):
                values = weight.unpack_from(data, w)
                require(all(v >= 0 for v in values) and abs(sum(values) - 1) < 0.0001,
                        f"Invalid weights at byte {w}")
                if i not in seen:
                    old = joint.unpack_from(data, i)
                    require(max(old) < len(remap), f"Unknown joint at byte {i}")
                    joint.pack_into(data, i, *(remap[j] for j in old))
                    seen.add(i)
            acc.pop("min", None)
            acc.pop("max", None)
    require(seen, "No skinned vertices")
    save(output, doc, data)
    print(f"{len(target)} joints, {sum(i != j for i, j in enumerate(remap))} reordered, "
          f"{len(seen)} vertex rows checked. Wrote {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", type=Path, help="Clean LEX export from the exact target")
    parser.add_argument("edited", type=Path, help="Rest-pose GLB exported from Blender")
    parser.add_argument("output", type=Path, help="New GLB path, must not already exist")
    args = parser.parse_args()
    try:
        align(args.reference, args.edited, args.output)
    except (KeyError, IndexError, OSError, ValueError, struct.error, OverflowError) as exc:
        parser.error(str(exc))
