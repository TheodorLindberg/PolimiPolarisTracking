"""Live check of which axis a tool moves along, independent of Unity.

Run main.py as usual, then in a second terminal:

    python axis_test.py            # follows the newest logs/polaris_*.jsonl

Move the probe straight up and down (then left/right, towards/away from the camera)
and read which axis changes. Three frames are shown:

  polaris : Polaris' own camera frame (right-handed, as the device reports it)
  unity   : the same after main.py's Z mirror, i.e. what Unity's PolarisCamera
            frame receives (Unity X/Y/Z before any calibration rotation)
  origin  : probe relative to the Origin tool, in Unity axes
"""
import glob
import json
import math
import os
import time
from collections import deque

LOG_DIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "logs")
ORIGIN, PROBE = 0, 1
WINDOW_S = 0.5  # motion is measured over this window


def newest_log():
    files = sorted(glob.glob(os.path.join(LOG_DIR, "polaris_*.jsonl")), key=os.path.getmtime)
    if not files:
        raise SystemExit(f"No polaris_*.jsonl in {os.path.normpath(LOG_DIR)}: start main.py first.")
    return files[-1]


def follow(path):
    with open(path) as f:
        f.seek(0, os.SEEK_END)
        while True:
            line = f.readline()
            if not line:
                time.sleep(0.01)
                continue
            if line.strip():
                yield json.loads(line)


def rows(values):
    return [values[0:4], values[4:8], values[8:12], values[12:16]]


def position(m):
    return [m[0][3], m[1][3], m[2][3]]


def relative(origin, probe):
    # origin^-1 * probe position: R^T (p - t)
    t = position(origin)
    d = [probe[i][3] - t[i] for i in range(3)]
    return [sum(origin[r][c] * d[r] for r in range(3)) for c in range(3)]


def describe(delta):
    length = math.sqrt(sum(v * v for v in delta))
    if length < 15:  # mm; ignore jitter / standing still
        return "   (still)                     "
    axis = max(range(3), key=lambda i: abs(delta[i]))
    sign = "+" if delta[axis] > 0 else "-"
    share = abs(delta[axis]) / length
    return f"{sign}{'XYZ'[axis]} ({share * 100:3.0f}% of {length:4.0f} mm)    "


def main():
    path = newest_log()
    print(f"Following {os.path.normpath(path)}  (Ctrl+C to stop)\n")
    print("Move the probe in straight lines; the dominant axis is shown per frame.\n")
    history = deque()
    last_print = 0.0

    for packet in follow(path):
        tools = packet["tools"]
        now = time.time()
        if len(tools) <= PROBE or not tools[PROBE]["visible"]:
            if now - last_print > 0.2:
                print("\rprobe not visible" + " " * 90, end="", flush=True)
                last_print = now
            history.clear()
            continue

        probe = rows(tools[PROBE]["matrix"])
        unity = position(probe)
        polaris = [unity[0], unity[1], -unity[2]]  # undo main.py's Z mirror
        rel = relative(rows(tools[ORIGIN]["matrix"]), probe) if tools[ORIGIN]["visible"] else None

        history.append((now, polaris, unity, rel))
        while history and now - history[0][0] > WINDOW_S:
            history.popleft()

        if now - last_print < 0.2 or len(history) < 2:
            continue
        last_print = now
        _, p0, u0, r0 = history[0]
        d_pol = [polaris[i] - p0[i] for i in range(3)]
        d_uni = [unity[i] - u0[i] for i in range(3)]
        out = f"\rpolaris {describe(d_pol)} unity {describe(d_uni)}"
        if rel is not None and r0 is not None:
            out += f" origin {describe([rel[i] - r0[i] for i in range(3)])}"
        print(out, end="", flush=True)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        print()
