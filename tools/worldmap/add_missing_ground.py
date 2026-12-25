"""Turns the raw record of the robot step 'bake-missing' into grids/worldmap_MAP.ground.gz.

The world map grids were baked with a loader that left some streamed ground on the wrong layer, so
that ground is missing in them (2026-12-24). The mod adds this file to the grid in memory; the cells
the grid already has are never changed. Usage:
    python tools/worldmap/add_missing_ground.py MAP GRID_FILE RAW_FILE [--write]
Without --write it only reports. Needs numpy and scipy.
"""
import gzip
import struct
import sys

import numpy as np
from scipy import ndimage

RAW = np.dtype([("ax", "<u2"), ("az", "<u2"), ("height", "<u2"), ("flags", "u1"),
                ("offset_x", "<f4"), ("offset_z", "<f4"), ("clearance", "<f4")])
OUT = np.dtype([("ax", "<u2"), ("az", "<u2"), ("height", "<u2"), ("flags", "u1"),
                ("offset_x", "u1"), ("offset_z", "u1"), ("clearance_cm", "<u2")])
AROUND = np.ones((3, 3), int)
MODES = (("foot", 1, 4), ("bunny", 2, 8))  # name, blocked bit, sealed bit


def read_grid(path):
    with open(path, "rb") as f:
        if f.read(4) != b"WMGI":
            sys.exit("not a WMGI grid")
        min_x, min_z, cell, width, depth = struct.unpack("<fffii", f.read(20))
        f.read(16)
        height = np.frombuffer(f.read(width * depth * 2), "<u2").reshape(depth, width)
        flags = np.frombuffer(f.read(width * depth), "u1").reshape(depth, width)
    return (min_x, min_z, cell), height, flags


def main():
    name, grid_file, raw_file = sys.argv[1:4]
    (min_x, min_z, cell), height, flags = read_grid(grid_file)
    raw = np.fromfile(raw_file, RAW)
    at = (raw["az"], raw["ax"])
    if (height[at] >= 2).any():
        sys.exit("the record holds cells the grid already has")
    new_height = height.copy()
    new_height[at] = raw["height"]
    new_flags = flags.copy()
    new_flags[at] = raw["flags"]
    added = np.zeros(height.shape, bool)
    added[at] = True
    out_flags = raw["flags"].copy()
    for mode, blocked, sealed in MODES:
        old = (height >= 2) & (flags & blocked == 0)
        free = (new_height >= 2) & (new_flags & blocked == 0)
        # As the bake does: what neither the shore nor old free ground leads to is a closed inside.
        parts, count = ndimage.label(free, AROUND)
        open_parts = np.zeros(count + 1, bool)
        shore = free & ndimage.binary_dilation(new_height == 0, AROUND)
        open_parts[parts[shore | old]] = True
        closed = added & free & ~open_parts[parts]
        out_flags[closed[at]] |= blocked | sealed
        # Which old areas does the new ground join?
        old_parts, _ = ndimage.label(old, AROUND)
        sizes = np.bincount(old_parts.ravel())
        pairs = np.unique(np.stack([parts[old], old_parts[old]]), axis=1)
        joined = 0
        for part in np.unique(pairs[0]):
            members = pairs[1][pairs[0] == part]
            if len(members) < 2:
                continue
            big = sorted((int(sizes[m]) for m in members), reverse=True)
            if big[1] < 200:
                continue
            joined += 1
            where = np.argwhere((parts == part) & added)
            z, x = where.mean(axis=0)
            print(f"  {mode}: joins old areas of {big[:5]} cells around x {min_x + x * cell:.0f} z {min_z + z * cell:.0f}")
        print(f"{name} {mode}: {int(closed.sum())} closed cells sealed, {joined} joins of old areas over 200 cells")
    if "--write" not in sys.argv:
        return
    out = np.zeros(len(raw), OUT)
    for field in ("ax", "az", "height"):
        out[field] = raw[field]
    out["flags"] = out_flags
    for field in ("offset_x", "offset_z"):
        out[field] = np.clip((raw[field] / 0.25 + 1) * 125, 0, 250).astype("u1")
    out["clearance_cm"] = np.where(raw["clearance"] < 0, 65535, np.clip(raw["clearance"] * 100, 0, 65534)).astype("<u2")
    target = f"grids/worldmap_{name}.ground.gz"
    with open(target, "wb") as f, gzip.GzipFile("", "wb", 9, f, 0) as z:
        z.write(b"WMGA" + struct.pack("<iii", height.shape[1], height.shape[0], len(out)) + out.tobytes())
    print(f"{target}: {len(out)} cells")


main()
