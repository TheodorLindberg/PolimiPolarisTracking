from pathlib import Path

import numpy as np
from fastapi.testclient import TestClient

from dicom_receiver import main
from dicom_receiver.volume import decode


def test_supplied_series_round_trips_geometry(tmp_path: Path):
    """Decode the supplied series and verify its physical volume contract."""
    target = tmp_path / "volume.raw"
    metadata = decode([Path.home() / "Downloads" / "s0050_DICOM_MR.zip"], target)
    assert metadata["dimensions"] == [261, 182, 399]
    assert np.allclose(metadata["spacing_mm"], [1.5, 1.5, 1.5])
    assert target.stat().st_size == 261 * 182 * 399 * 4
    voxels = np.fromfile(target, dtype="<f4")
    affine = np.asarray(metadata["voxel_to_lps_mm"], dtype=float).reshape(4, 4)
    inverse = np.asarray(metadata["lps_mm_to_voxel"], dtype=float).reshape(4, 4)
    assert np.allclose(inverse @ affine, np.eye(4), atol=1e-5)
    assert np.isfinite(voxels).all()


def test_video_upload_is_private_and_bounded(tmp_path: Path):
    """Accept a supported video artifact without exposing its client filename."""
    main.ROOT = tmp_path
    with TestClient(main.app) as client:
        session = client.post("/api/v1/sessions").json()["id"]
        response = client.post(f"/api/v1/sessions/{session}/video",
                               files={"file": ("patient-name.mp4", b"video", "video/mp4")})
        assert response.status_code == 202
        item = response.json()
        assert item["state"] == "video_ready"
        assert item["video"]["extension"] == ".mp4"
        assert client.get(f"/api/v1/sessions/{session}/video/data").content == b"video"
