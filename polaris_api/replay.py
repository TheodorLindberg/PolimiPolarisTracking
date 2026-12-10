"""Replay a recorded Polaris log to Unity, exactly as main.py sent it.

Usage:
    python replay.py                       # newest non-empty log in ../logs
    python replay.py ../logs/polaris_X.jsonl
    python replay.py --fps 60 --loop       # faster / repeat forever
    python replay.py --start 120 --end 300 # only seconds 120..300

Each line of the log is one UDP packet ({"tools": [...]}), already converted to
Unity's left-handed frame, so Unity cannot tell a replay from the live tracker.
The logs carry no timestamps; they were recorded at about 30 packets/s.
"""

import argparse
import glob
import os
import socket
import time

UNITY_IP = "127.0.0.1"
UNITY_PORT = 5005
LOG_DIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "logs")


def newest_log():
    logs = [p for p in glob.glob(os.path.join(LOG_DIR, "*.jsonl")) if os.path.getsize(p) > 0]
    if not logs:
        raise SystemExit(f"No non-empty logs in {os.path.normpath(LOG_DIR)}")
    return max(logs, key=os.path.getmtime)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("log", nargs="?", help="log file (default: newest in ../logs)")
    ap.add_argument("--fps", type=float, default=30.0, help="packets per second (default 30)")
    ap.add_argument("--loop", action="store_true", help="start over at the end")
    ap.add_argument("--start", type=float, default=0.0, help="skip the first N seconds")
    ap.add_argument("--end", type=float, default=None, help="stop at N seconds")
    ap.add_argument("--host", default=UNITY_IP)
    ap.add_argument("--port", type=int, default=UNITY_PORT)
    args = ap.parse_args()

    path = args.log or newest_log()
    with open(path, "rb") as f:
        lines = [line.strip() for line in f if line.strip()]

    first = int(args.start * args.fps)
    last = len(lines) if args.end is None else min(len(lines), int(args.end * args.fps))
    lines = lines[first:last]
    if not lines:
        raise SystemExit("Nothing to replay in that range")

    duration = len(lines) / args.fps
    print(f"Replaying {os.path.normpath(path)}: {len(lines)} packets, {duration:.0f} s "
          f"at {args.fps:g} fps -> {args.host}:{args.port} (Ctrl+C to stop)")

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    period = 1.0 / args.fps
    try:
        while True:
            t0 = time.perf_counter()
            for i, line in enumerate(lines):
                sock.sendto(line, (args.host, args.port))
                if i % int(args.fps * 5 or 1) == 0:
                    print(f"\r  t = {args.start + i * period:7.1f} s", end="", flush=True)
                # schedule against the start time so the rate does not drift
                delay = t0 + (i + 1) * period - time.perf_counter()
                if delay > 0:
                    time.sleep(delay)
            print()
            if not args.loop:
                break
            print("  looping")
    except KeyboardInterrupt:
        print()
    finally:
        sock.close()


if __name__ == "__main__":
    main()
