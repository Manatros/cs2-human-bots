#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Rank-calibrated aim-spring and vision presets for CS2 HumanBots.

Clean-room implementation, MIT licensed. The mapping between "bot feels robotic"
symptoms (instant snaps, 360 degree wall prefires, sticky tracking) and the CS2
cvars / behavior-tree keys below follows the research published in the
MIT-licensed project yukilove193/CS2-Adjust-for-BOT-Improve. No code is copied.

The values are starting points, not demo-verified measurements. Two groups:

* engine cvars      -> written by ``export-cfg`` into a server/offline .cfg
* bt_config.kv3 keys -> written by ``patch-kv3`` into an extracted KV3 file

Standard library only. The optional ``vpk`` package is used by ``inspect-vpk``
if it is installed; otherwise a built-in VPK v1/v2 reader is used.
"""
from __future__ import annotations

import argparse
import math
import os
import re
import struct
import sys
import tempfile
from pathlib import Path

CVARS = (
    "nav_smooth_spring_yaw_rotation_speed",
    "bot_max_vision_distance_override",
    "nav_potentially_visible_dot_tolerance",
)
KV3_KEYS = (
    "aim_ready_angle_tolerance",
    "aim_target_acquisition_angle_penalty",
    "aim_target_tracking_lerp_time",
    "aim_punch_angle_reaction_chance",
)
PARAMS = CVARS + KV3_KEYS

# id: (label, yaw speed, vision distance, dot tolerance, ready tolerance,
#      acquisition penalty, tracking lerp time, punch reaction chance)
# Engine cvars match AimFeelCurve in src/HumanBots/HumanBots.CombatIntel.cs.
TIERS = {
    "p5k":   ("Premier 5k",        230, 2100, 0.68, 2.6, 1.00, 0.150, 0.80),
    "p10k":  ("Premier 10k",       280, 2450, 0.62, 1.9, 0.65, 0.100, 0.86),
    "p15k":  ("Premier 15k",       340, 2800, 0.56, 1.4, 0.40, 0.070, 0.90),
    "p20k":  ("Premier 20k",       410, 3200, 0.50, 1.0, 0.22, 0.040, 0.94),
    "p25k":  ("Premier 25k+",      480, 3600, 0.44, 0.8, 0.12, 0.025, 0.96),
    "c_s2":  ("Silver II",         190, 1800, 0.72, 3.0, 1.20, 0.180, 0.75),
    "c_se":  ("Silver Elite",      240, 2170, 0.67, 2.3, 0.85, 0.130, 0.83),
    "c_gn2": ("Gold Nova II",      280, 2450, 0.62, 1.9, 0.65, 0.100, 0.86),
    "c_mg1": ("Master Guardian I", 328, 2730, 0.57, 1.5, 0.45, 0.075, 0.90),
    "c_dmg": ("DMG",               382, 3040, 0.52, 1.1, 0.28, 0.050, 0.93),
    "c_lem": ("LEM",               438, 3360, 0.48, 0.9, 0.16, 0.032, 0.95),
    "c_ge":  ("Global Elite",      480, 3600, 0.44, 0.8, 0.11, 0.025, 0.96),
    "pro":   ("Tier-1 Pro",        720, 4500, 0.35, 0.6, 0.06, 0.015, 0.98),
}


class TunerError(Exception):
    pass


def tier_values(rank: str, aim_feel: float = 1.0) -> dict:
    """Parameters of one tier. aim_feel < 1 is softer, > 1 is sharper."""
    if rank not in TIERS:
        raise TunerError(f"unknown rank '{rank}', expected one of: {', '.join(TIERS)}")
    if not (math.isfinite(aim_feel) and 0.5 <= aim_feel <= 1.5):
        raise TunerError("--aim-feel must be between 0.5 and 1.5")
    values = dict(zip(PARAMS, TIERS[rank][1:]))
    values["nav_smooth_spring_yaw_rotation_speed"] = round(values["nav_smooth_spring_yaw_rotation_speed"] * aim_feel)
    values["bot_max_vision_distance_override"] = round(values["bot_max_vision_distance_override"] * aim_feel)
    for key in ("aim_target_acquisition_angle_penalty", "aim_target_tracking_lerp_time"):
        values[key] = round(values[key] / aim_feel, 4)
    return values


def fmt(value) -> str:
    if isinstance(value, int):
        return str(value)
    text = f"{value:.4f}".rstrip("0")
    return text + "0" if text.endswith(".") else text


def write_atomic(path: Path, data: bytes) -> None:
    """Replace the file name instead of writing through it (hardlink safe)."""
    path = path.resolve()
    if any(part.lower() == "steamapps" for part in path.parts):
        raise TunerError("refusing to write inside a Steam library (steamapps)")
    path.parent.mkdir(parents=True, exist_ok=True)
    handle, temp = tempfile.mkstemp(dir=path.parent, suffix=".tmp")
    try:
        with os.fdopen(handle, "wb") as stream:
            stream.write(data)
        os.replace(temp, path)
    finally:
        if os.path.exists(temp):
            os.remove(temp)


def cmd_list(_args) -> None:
    short = ("yaw_speed", "vision_dist", "dot_tol", "ready_tol", "acq_penalty", "track_lerp", "punch_react")
    print(f"{'rank':<7}{'label':<19}" + "".join(f"{name:>13}" for name in short))
    for rank, row in TIERS.items():
        values = tier_values(rank)
        print(f"{rank:<7}{row[0]:<19}" + "".join(f"{fmt(values[p]):>13}" for p in PARAMS))
    print("\nColumns: " + ", ".join(f"{s}={p}" for s, p in zip(short, PARAMS)))


def cmd_export_cfg(args) -> None:
    values = tier_values(args.rank, args.aim_feel)
    lines = [
        f"// CS2 HumanBots aim-spring / vision preset: {args.rank} ({TIERS[args.rank][0]}), aim feel {args.aim_feel:g}",
        "// For offline / own-server use only. Load after the map with: exec <name>",
        "// The HumanBots plugin may override these cvars while a rank is active.",
        "",
    ]
    lines += [f"{name} {fmt(values[name])}" for name in CVARS]
    lines += ["", "// Behavior-tree keys are not cvars. Apply them with: rank_vpk_tuner.py patch-kv3"]
    lines += [f"//   {name} = {fmt(values[name])}" for name in KV3_KEYS]
    write_atomic(Path(args.out), ("\n".join(lines) + "\n").encode("utf-8"))
    print(f"wrote {args.out}")


def _key_pattern(key: str) -> re.Pattern:
    return re.compile(rf"^([ \t]*{re.escape(key)}[ \t]*=[ \t]*)(-?\d+(?:\.\d+)?)(?=[ \t]*(?://[^\r\n]*)?\r?$)", re.M)


def patch_kv3_text(text: str, values: dict) -> tuple[str, dict]:
    """Replace every occurrence of the aim keys; everything else stays untouched."""
    counts = {}
    for key in KV3_KEYS:
        pattern = _key_pattern(key)
        text, counts[key] = pattern.subn(lambda m, k=key: m.group(1) + fmt(values[k]), text)
        if not counts[key]:
            raise TunerError(f"key '{key}' not found as a numeric assignment; nothing written")
    for key in KV3_KEYS:
        found = [float(m.group(2)) for m in _key_pattern(key).finditer(text)]
        if len(found) != counts[key] or any(abs(v - values[key]) > 1e-9 for v in found):
            raise TunerError(f"verification failed for '{key}'; nothing written")
    return text, counts


def cmd_patch_kv3(args) -> None:
    source, target = Path(args.input), Path(args.out)
    if source.resolve() == target.resolve():
        raise TunerError("--out must differ from --in (keep the original)")
    text = source.read_bytes().decode("utf-8")  # a BOM and CRLF survive the round trip
    patched, counts = patch_kv3_text(text, tier_values(args.rank, args.aim_feel))
    write_atomic(target, patched.encode("utf-8"))
    for key, count in counts.items():
        print(f"  {key}: {count} occurrence(s)")
    print(f"wrote {target}")


def read_vpk_fallback(path: Path, wanted) -> dict:
    """Minimal VPK v1/v2 reader: returns {entry name: bytes} for wanted entries."""
    data = path.read_bytes()
    if len(data) < 12:
        raise TunerError("not a VPK file")
    signature, version, tree_size = struct.unpack_from("<III", data, 0)
    if signature != 0x55AA1234 or version not in (1, 2):
        raise TunerError("not a VPK v1/v2 directory file")
    header = 12 if version == 1 else 28
    pos = header

    def string() -> str:
        nonlocal pos
        end = data.index(b"\0", pos)
        value = data[pos:end].decode("utf-8", "replace")
        pos = end + 1
        return value

    result = {}
    try:
        while extension := string():
            while folder := string():
                while name := string():
                    _crc, preload, archive, offset, length, end_mark = struct.unpack_from("<IHHIIH", data, pos)
                    pos += 18
                    if end_mark != 0xFFFF:
                        raise TunerError("corrupt VPK directory tree")
                    head = data[pos:pos + preload]
                    pos += preload
                    full = ("" if folder == " " else folder + "/") + f"{name}.{extension}"
                    if not wanted(full):
                        continue
                    if archive == 0x7FFF:
                        start = header + tree_size + offset
                        body = data[start:start + length]
                    elif length:
                        part = path.with_name(re.sub(r"_dir$", "", path.stem) + f"_{archive:03d}.vpk")
                        with part.open("rb") as stream:
                            stream.seek(offset)
                            body = stream.read(length)
                    else:
                        body = b""
                    result[full] = head + body
    except (ValueError, struct.error) as error:
        raise TunerError(f"corrupt VPK directory tree: {error}") from error
    return result


def read_vpk(path: Path, wanted) -> dict:
    try:
        import vpk  # type: ignore
    except ImportError:
        return read_vpk_fallback(path, wanted)
    package = vpk.open(str(path))
    return {name: package.get_file(name).read() for name in package if wanted(name)}


def cmd_inspect_vpk(args) -> None:
    def wanted(name: str) -> bool:
        return name.endswith(("bt_config.kv3", "botprofile.db"))

    entries = read_vpk(Path(args.vpk), wanted)
    if not entries:
        raise TunerError("no botprofile.db or bt_config.kv3 in this VPK")
    db_keys = re.compile(r"^\s*((?:LookAngle\w*|ReactionTime|AttackDelay|Aim\w*|Skill))\s*=\s*(\S+)")
    for name in sorted(entries):
        text = entries[name].decode("utf-8", "replace")
        print(f"== {name}")
        if name.endswith(".kv3"):
            for key in KV3_KEYS:
                found = [m.group(2) for m in _key_pattern(key).finditer(text)]
                print(f"  {key} = {', '.join(dict.fromkeys(found)) if found else '(not set)'}")
        else:
            seen: dict = {}
            for line in text.splitlines():
                if match := db_keys.match(line):
                    seen.setdefault(match.group(1), []).append(match.group(2))
            if not seen:
                print("  (no aim-related keys)")
            for key, values in seen.items():
                unique = list(dict.fromkeys(values))
                more = f" ... ({len(unique)} distinct)" if len(unique) > 8 else ""
                print(f"  {key} = {', '.join(unique[:8])}{more}")


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="Rank aim-spring / vision tuner for CS2 HumanBots (MIT).")
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("list", help="show all 13 tiers").set_defaults(run=cmd_list)

    export = sub.add_parser("export-cfg", help="write a .cfg with the tuned cvars")
    export.add_argument("--rank", required=True, choices=list(TIERS))
    export.add_argument("--out", required=True)
    export.add_argument("--aim-feel", type=float, default=1.0)
    export.set_defaults(run=cmd_export_cfg)

    inspect = sub.add_parser("inspect-vpk", help="print aim settings of a botprofile.vpk")
    inspect.add_argument("--vpk", required=True)
    inspect.set_defaults(run=cmd_inspect_vpk)

    patch = sub.add_parser("patch-kv3", help="patch aim keys in an extracted bt_config.kv3")
    patch.add_argument("--in", dest="input", required=True)
    patch.add_argument("--out", required=True)
    patch.add_argument("--rank", required=True, choices=list(TIERS))
    patch.add_argument("--aim-feel", type=float, default=1.0)
    patch.set_defaults(run=cmd_patch_kv3)

    args = parser.parse_args(argv)
    try:
        args.run(args)
    except (TunerError, OSError, UnicodeDecodeError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
