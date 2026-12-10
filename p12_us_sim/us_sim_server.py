"""
Simulated ultrasound OpenIGTLink server (stand-in for PLUS Server).

Streams a video file (or a synthetic speckle image) as OpenIGTLink IMAGE
messages. Each IMAGE carries its ImageToProbe matrix (in mm), i.e. where
the image plane sits relative to the tracked probe marker. The HoloLens app
only has to multiply it by the probe pose it tracks itself (AHAT).

The calibration is read from calibration.json and re-read whenever the file
changes, so you can nudge the plane while wearing the headset.

Usage:
    pip install pyigtl opencv-python numpy
    python us_sim_server.py --video my_us_clip.mp4
    python us_sim_server.py --synthetic            # no video needed

Test without the HoloLens: 3D Slicer -> OpenIGTLinkIF -> client,
localhost:18944, the "Image" node should appear and update.
"""
import argparse
import json
import os
import socket
import threading
import time

import cv2
import numpy as np
import pyigtl

# --------------------------------------------------------------------------
# Calibration: image plane relative to the probe marker
# --------------------------------------------------------------------------

DEFAULT_CALIBRATION = {
    # All in the probe-marker frame, millimetres.
    # Where the centre of the transducer face (top-centre of the image) is:
    "face_center_mm": [0.0, -80.0, 0.0],
    # Direction across the transducer (image columns, left -> right):
    "lateral_axis": [1.0, 0.0, 0.0],
    # Direction into the tissue (image rows, top -> bottom):
    "depth_axis": [0.0, -1.0, 0.0],
    # Imaging depth shown in the clip, top to bottom of the (cropped) image.
    # Pixel spacing = depth_mm / image height (square pixels assumed).
    "depth_mm": 60.0,
}


def load_calibration(path):
    if not os.path.exists(path):
        with open(path, "w") as f:
            json.dump(DEFAULT_CALIBRATION, f, indent=2)
        print(f"Wrote default calibration to {path}")
    with open(path) as f:
        calib = {**DEFAULT_CALIBRATION, **json.load(f)}
    return calib


def image_to_probe_matrix(calib, width, height):
    """4x4 matrix mapping pixel (i, j, 0, 1) -> probe-marker coordinates (mm)."""
    spacing = calib["depth_mm"] / height
    lat = np.asarray(calib["lateral_axis"], float)
    lat /= np.linalg.norm(lat)
    dep = np.asarray(calib["depth_axis"], float)
    dep -= lat * lat.dot(dep)               # make depth exactly perpendicular
    dep /= np.linalg.norm(dep)
    nrm = np.cross(lat, dep)

    m = np.eye(4)
    m[:3, 0] = lat * spacing                 # step of one column
    m[:3, 1] = dep * spacing                 # step of one row
    m[:3, 2] = nrm * spacing
    face = np.asarray(calib["face_center_mm"], float)
    # pixel (0,0) = face centre moved half the image width to the left
    m[:3, 3] = face - lat * spacing * (width - 1) / 2.0
    return m


# --------------------------------------------------------------------------
# Frame sources
# --------------------------------------------------------------------------

class VideoSource:
    def __init__(self, path, crop=None, width=None):
        self.cap = cv2.VideoCapture(path)
        if not self.cap.isOpened():
            raise SystemExit(f"Cannot open video {path}")
        self.fps = self.cap.get(cv2.CAP_PROP_FPS) or 30.0
        self.crop = crop
        self.width = width

    def read(self):
        ok, frame = self.cap.read()
        if not ok:                           # loop the clip
            self.cap.set(cv2.CAP_PROP_POS_FRAMES, 0)
            ok, frame = self.cap.read()
        gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
        if self.crop:
            x, y, w, h = self.crop
            gray = gray[y:y + h, x:x + w]
        if self.width and gray.shape[1] != self.width:
            h = round(gray.shape[0] * self.width / gray.shape[1])
            gray = cv2.resize(gray, (self.width, h), interpolation=cv2.INTER_AREA)
        return np.ascontiguousarray(gray, dtype=np.uint8)


class SyntheticSource:
    """Speckle with a moving bright 'vessel', for testing without a clip."""
    fps = 30.0

    def __init__(self, width=512, height=480):
        self.w, self.h, self.t = width, height, 0
        self.rng = np.random.default_rng(0)

    def read(self):
        self.t += 1
        img = self.rng.rayleigh(30, (self.h, self.w))
        yy, xx = np.mgrid[0:self.h, 0:self.w]
        cx = self.w / 2 + 120 * np.sin(self.t / 30)
        ring = np.abs(np.hypot(xx - cx, yy - self.h * 0.5) - 40) < 4
        img[ring] = 255
        img[:, :3] = img[:, -3:] = 255       # bright edges: shows image extent
        img[:3, :] = 255                     # bright top row: transducer face
        return np.clip(img, 0, 255).astype(np.uint8)


# --------------------------------------------------------------------------
# Minimal OpenIGTLink server: always sends the newest frame, never queues
# --------------------------------------------------------------------------

class LatestFrameServer:
    def __init__(self, port):
        self.clients = []
        self.lock = threading.Lock()
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind(("0.0.0.0", port))    # all interfaces, so the HoloLens can reach it
        self.sock.listen()
        threading.Thread(target=self._accept_loop, daemon=True).start()
        print(f"OpenIGTLink server listening on port {port} ({local_ips()})")

    def _accept_loop(self):
        while True:
            conn, addr = self.sock.accept()
            conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            conn.settimeout(2.0)
            with self.lock:
                self.clients.append(conn)
            print(f"Client connected: {addr[0]}")

    def has_clients(self):
        with self.lock:
            return bool(self.clients)

    def send(self, data):
        with self.lock:
            clients = list(self.clients)
        for c in clients:
            try:
                c.sendall(data)              # blocks if the network is slow ->
            except OSError:                  # the main loop skips frames instead
                print("Client disconnected")  # of building up latency
                with self.lock:
                    self.clients.remove(c)
                c.close()


def local_ips():
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("10.255.255.255", 1))
        ip = s.getsockname()[0]
        s.close()
        return ip
    except OSError:
        return "unknown IP"


# --------------------------------------------------------------------------

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--video", help="US video clip (mp4/avi...)")
    ap.add_argument("--synthetic", action="store_true")
    ap.add_argument("--port", type=int, default=18944)
    ap.add_argument("--crop", type=int, nargs=4, metavar=("X", "Y", "W", "H"),
                    help="keep only the US sector of the screen capture")
    ap.add_argument("--width", type=int, default=512, help="resize to this width (px)")
    ap.add_argument("--fps", type=float, help="override stream rate")
    ap.add_argument("--calib", default="calibration.json")
    args = ap.parse_args()

    if args.synthetic or not args.video:
        source = SyntheticSource()
    else:
        source = VideoSource(args.video, args.crop, args.width)
    fps = args.fps or source.fps

    server = LatestFrameServer(args.port)
    calib_mtime, calib = None, None
    period = 1.0 / fps
    next_t = time.perf_counter()
    sent, t_report = 0, time.perf_counter()

    while True:
        # hot-reload calibration
        mtime = os.path.getmtime(args.calib) if os.path.exists(args.calib) else None
        if calib is None or mtime != calib_mtime:
            calib = load_calibration(args.calib)
            calib_mtime = os.path.getmtime(args.calib)
            print("Calibration:", calib)

        # keep real time: if we fell behind (slow network), skip frames
        now = time.perf_counter()
        while next_t + period < now:
            source.read()
            next_t += period
        time.sleep(max(0.0, next_t - now))
        next_t += period

        frame = source.read()
        if not server.has_clients():
            continue

        h, w = frame.shape
        msg = pyigtl.ImageMessage(
            frame[np.newaxis, :, :],          # (k, j, i) = (1, rows, cols)
            ijk_to_world_matrix=image_to_probe_matrix(calib, w, h),
            timestamp=time.time(),
            device_name="Image",
        )
        server.send(msg.pack())

        sent += 1
        if now - t_report > 5:
            print(f"{sent / (now - t_report):.1f} fps, {w}x{h}, "
                  f"{w * h * sent / (now - t_report) * 8 / 1e6:.0f} Mbit/s")
            sent, t_report = 0, now


if __name__ == "__main__":
    main()
