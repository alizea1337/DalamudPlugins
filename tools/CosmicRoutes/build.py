"""Builds Provenance's cosmicroutes.json: where the gathering points of each stellar mission area are, and the spots
fishers stand on.

The game keeps gathering points in zone layout files the plugin must not read in game, so the positions come from
ICE's walked routes (github.com/LeontopodiumNivale14/Ices-Cosmic-Exploration, ICE/Resources/GatherRoutes), used
with its authors' agreement: data only, converted here into our own format. Each route file is named after the
WKSMissionMapMarker row of the area it covers (checked: every route's job and planet match the missions using that
marker, and all its points lie inside the marker's circle). The fishing spots come from the MoonFishingLocations
table in ICE's GatheringUtil.cs, keyed by an area's middle in world coordinates; this matches them to the fishers'
map markers.

What's kept per gathering point: the point's id (GatheringPoint row, also the game object's data id), where it is,
and the spot ICE landed at to reach it (unless that spot is over LANDING_REACH away: a few routes share one landing
between points far apart, and the point itself is kept then). ICE's approach fan (radius_start/end, min/max_distance, fan_height) is left
out: it only spreads where its own pathing ends around the point, which our travel code decides for itself (landing
at the spot given, then remembering spots that worked).

Mission rows come from XIVAPI v2 sheet dumps (lists of {"row_id", "fields"}): WKSMissionUnit (unit.json),
WKSMissionToDo (todo.json) and WKSMissionMapMarker (marker.json), all with their raw row references.

Usage: python build.py <ICE GatherRoutes dir> <ICE GatheringUtil.cs> <dir with unit/todo/marker.json>
                       ../../plugins/Provenance/Resources/cosmicroutes.json YYYY-MM-DD
"""
import glob
import json
import math
import os
import re
import sys

# WKSMissionText rows of the miner and botanist missions Provenance does (see GatherGoals in the plugin).
SUPPORTED = {103, 104, 105, 106, 107, 108, 109, 111}
# ClassJobCategory rows: Miner, Botanist, Fisher.
MIN, BTN, FSH = 17, 18, 19
PLANETS = {1237, 1291, 1310, 1319}
# A landing farther than this from its gathering point isn't that point's (yalms).
LANDING_REACH = 15


def rows(path):
    with open(path, encoding="utf-8") as f:
        return {r["row_id"]: r["fields"] for r in json.load(f)}


def r2(v):
    return round(float(v), 2)


def vec(p):
    return [r2(p["x"]), r2(p["y"]), r2(p["z"])]


def read_routes(folder, markers):
    routes, dropped = {}, []
    for path in sorted(glob.glob(os.path.join(folder, "*", "route_*.json"))):
        with open(path, encoding="utf-8") as f:
            d = json.load(f)
        marker = int(d["route_id"])
        if marker != int(os.path.basename(path)[6:-5]):
            raise SystemExit(f"{path}: route_id {marker} doesn't match the file name")
        job, territory = int(d["gathering_job_id"]), int(d["territory_id"])
        if job not in (16, 17) or territory not in PLANETS:
            raise SystemExit(f"{path}: job {job} / territory {territory} isn't a planet's miner or botanist")
        m = markers.get(marker)
        if m is None:
            raise SystemExit(f"{path}: no WKSMissionMapMarker row {marker}")
        mx, mz, radius = m["X"] - 1024, m["Y"] - 1024, m["Radius"]
        nodes = []
        for n in d["node"]:
            pos = vec(n["position"])
            far = math.hypot(pos[0] - mx, pos[2] - mz)
            if far > radius * 1.25 + 5:
                raise SystemExit(f"{path}: point {n['node_id']} lies {far:.0f} from marker {marker}'s middle (radius {radius})")
            land = vec(n["land_zone"]) if n.get("land_zone") else pos
            if math.dist(pos, land) > LANDING_REACH:
                # A landing shared by points far apart (copied from a neighbour): the point itself, our travel finds the rest.
                dropped.append(f"{marker}:{n['node_id']}")
                land = pos
            nodes.append([int(n["node_id"])] + pos + land)
        if nodes:
            routes[marker] = {"territory": territory, "job": job, "nodes": nodes}
    if dropped:
        print(f"{len(dropped)} landings over {LANDING_REACH} yalms from their point replaced by the point: {', '.join(dropped)}")
    return routes


def read_fishing(source, markers, fisher_markers):
    """MoonFishingLocations: territory -> area middle (x, z) -> spots (where to stand, a point to face)."""
    with open(source, encoding="utf-8") as f:
        text = f.read()
    start = text.find("MoonFishingLocations = new()")
    if start < 0:
        print("MoonFishingLocations not found: no fishing spots written")
        return []
    text = text[start:]
    num = r"(-?\d+(?:\.\d+)?)f?"
    token = re.compile(
        r"\[(\d{4})\]\s*=\s*new\(\)"
        + r"|\[new Vector2\(" + num + r",\s*" + num + r"\)\]"
        + r"|FacePosition\s*=\s*new Vector3\(" + num + r",\s*" + num + r",\s*" + num + r"\)"
        + r"|FishingSpot\s*=\s*new Vector3\(" + num + r",\s*" + num + r",\s*" + num + r"\)"
        + r"|\n    };")
    areas, territory, area, face = [], None, None, None
    for t in token.finditer(text):
        if t.group(0).strip() == "};":
            break
        if t.group(1):
            territory = int(t.group(1))
        elif t.group(2):
            area = {"territory": territory, "at": [r2(t.group(2)), r2(t.group(3))], "stands": []}
            areas.append(area)
        elif t.group(4):
            face = [r2(t.group(4)), r2(t.group(5)), r2(t.group(6))]
        elif t.group(7) and area is not None and face is not None:
            area["stands"].append([r2(t.group(7)), r2(t.group(8)), r2(t.group(9))] + face)
            face = None
    out = []
    for a in areas:
        x, z = a["at"]
        near = sorted(mk for mk, (terr) in fisher_markers.items()
                      if terr == a["territory"] and math.hypot(markers[mk]["X"] - 1024 - x, markers[mk]["Y"] - 1024 - z) <= 2)
        if not a["stands"]:
            continue
        if not near:
            print(f"fishing area {a['territory']} ({x}, {z}) matches no fisher's map marker; kept by position only")
        out.append({"territory": a["territory"], "at": a["at"], "markers": near, "stands": a["stands"]})
    return out


def main(routes_dir, gathering_util, sheets, target, generated):
    markers = rows(os.path.join(sheets, "marker.json"))
    units = rows(os.path.join(sheets, "unit.json"))
    todos = rows(os.path.join(sheets, "todo.json"))

    def planet_territory(unit):
        return 1237 if unit <= 544 else 1291 if unit <= 1039 else 1310 if unit <= 1369 else 1319

    # The map markers each class's own missions use (two-class missions have their own path in the plugin).
    needed, fisher_markers = {}, {}
    for unit, f in units.items():
        classes = f["ClassJobCategory@as(raw)"]
        if classes[0] not in (MIN, BTN, FSH) or classes[1] != 0:
            continue
        for todo in f["MissionToDo@as(raw)"]:
            if todo == 0 or todo not in todos:
                continue
            t = todos[todo]
            marker = t["MapMarker@as(raw)"]
            if marker == 0:
                continue
            if classes[0] == FSH:
                fisher_markers[marker] = planet_territory(unit)
            elif t["WKSMissionText@as(raw)"] in SUPPORTED:
                needed.setdefault(marker, []).append(unit)

    routes = read_routes(routes_dir, markers)
    fishing = read_fishing(gathering_util, markers, fisher_markers)
    missing = sorted(m for m in needed if m not in routes)

    out = {
        "source": "gathering points per stellar mission map marker (ICE's GatherRoutes) and fishers' spots (ICE's "
                  "MoonFishingLocations), read by tools/CosmicRoutes",
        "generated": generated,
        "format": {
            "routes": "map marker row -> territory, job (16 miner, 17 botanist), nodes [gathering point id, x, y, z, landing x, y, z]",
            "fishing": "territory, at (area middle x, z), markers (fisher map marker rows there), stands [x, y, z, face x, y, z]",
            "missing": "map markers of supported miner and botanist missions with no route (the plugin searches the area)",
        },
        "routes": {str(k): routes[k] for k in sorted(routes)},
        "fishing": fishing,
        "missing": missing,
    }
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, separators=(",", ":"))
    print(f"{len(routes)} routes ({sum(len(r['nodes']) for r in routes.values())} points), "
          f"{len(fishing)} fishing areas ({sum(len(a['stands']) for a in fishing)} spots), "
          f"{len(missing)} of {len(needed)} supported markers without a route, written to {target}")


if __name__ == "__main__":
    if len(sys.argv) != 6:
        print(__doc__)
        sys.exit(1)
    main(*sys.argv[1:6])
