# DICOM receiver

The first desktop milestone is a local FastAPI service that ingests one ZIP or
multipart collection containing a single, uncompressed, monochrome DICOM
series. It preserves physical orientation and spacing, removes patient fields
from the manifest, and exposes the decoded float32 volume to Unity.

```bash
cd /Users/wmfong/Polimi/MEDICAL_ROBOTICS/PolimiPolarisTracking
dicom_receiver/.venv/bin/python -m uvicorn dicom_receiver.main:app --host 127.0.0.1 --port 8000
```

Create a session and upload the supplied archive:

```bash
session=$(curl -s -X POST http://127.0.0.1:8000/api/v1/sessions | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])')
curl -s -X POST -F files=@/Users/wmfong/Downloads/s0050_DICOM_MR.zip \
  "http://127.0.0.1:8000/api/v1/sessions/$session/dicom"
curl -s "http://127.0.0.1:8000/api/v1/sessions/$session"
```

The video input uses the same session API. Supported containers currently are
MP4, MOV, AVI, MKV, OGG and WebM. It stores the original bytes for the next
frame-decoding milestone:

```bash
curl -s -X POST -F file=@/path/to/ultrasound.mp4 \
  "http://127.0.0.1:8000/api/v1/sessions/$session/video"
```

Copy the returned session identifier into `DicomVolumeClient` in Unity. The
viewer loads the volume once and renders a windowed cross-section on a quad.
The generated `DICOMFullVolume` object also owns a low-resolution scan mask.
`DicomScanCoverage` classifies each tracked plane as `NEW`, `PARTIAL`,
`REVISITED`, `STATIONARY`, or `OUTSIDE`, while exposing cumulative coverage in
the Inspector. With `progressiveReveal` enabled, the ray-marched volume shows
only voxels intersected by tracked planes. Disable it to keep the complete
volume visible while retaining coverage telemetry.

In Unity, run `Medical Imaging > Create Desktop Viewer Scene`. Assign the
session identifier to `DicomVolumeClient`, enable `loadOnStart`, and press Play.
The optional Polaris fields on `DicomSliceViewer` can be enabled after adding a
`PolarisReceiver` to the scene. The temporary registration transform remains
separate so it can later be aligned to the body marker.

For the current desktop simulator, run `polaris_api/demo.py --sweep` from the
`polaris_api` directory after Unity enters Play mode. The sweep moves the
tracked plane through axial CT positions so progressive reveal can accumulate
visible slabs. The generated scene uses a temporary probe offset that keeps
those simulator coordinates inside the virtual volume. Replace that offset
during physical patient calibration.

## Live ultrasound reconstruction

The generated Medical Imaging scene also contains `ProbeTool` and
`UsImageReceiver`. `ProbeTool` receives the Polaris probe pose, while
`UsImageReceiver` consumes OpenIGTLink `IMAGE` messages and keeps the newest
calibrated frame available to `UltrasoundVolumeAccumulator`. The accumulator
integrates tracked frames into `USReconstructionVolume`, a low-resolution
volume rendered alongside the DICOM reference. The DICOM progressive reveal
mask remains independent, so it still reports where the probe has reached
before enough ultrasound frames have accumulated.

Start the synthetic ultrasound stream in a second terminal:

```bash
cd /Users/wmfong/Polimi/MEDICAL_ROBOTICS/PolimiPolarisTracking/p12_us_sim
python us_sim_server.py --synthetic --calib calibration.json
```

Install `pyigtl`, `opencv-python`, and `numpy` in that Python environment if
they are not already present. Start the DICOM receiver, enter Play mode in the
Medical Imaging scene, and then start the Polaris sweep. In the Inspector,
`UsImageReceiver.connected` should become true and
`UltrasoundVolumeAccumulator.framesIntegrated` should increase. The generated
`USReconstructionVolume` appears under `DICOMFullVolume`. Adjust
`p12_us_sim/calibration.json` when the ultrasound plane needs a physical offset
or orientation correction.
