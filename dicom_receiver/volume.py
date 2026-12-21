"""Decode a regular single-frame monochrome series without extracting archive paths."""
from collections.abc import Iterator
from io import BytesIO
from pathlib import Path, PurePosixPath
from zipfile import ZipFile, is_zipfile

import numpy as np
from pydicom import dcmread
from pydicom.dataset import Dataset

class ScanError(ValueError):
    """Public validation failure without patient data."""


MAX_BYTES = 512 << 20
MAX_FILES = 4096
MAX_MEMBER = 32 << 20


def members(paths: list[Path]) -> Iterator[bytes]:
    """Bound ZIP expansion across all parts and ignore platform metadata.

    Args:
        paths (list[Path]): Server-generated multipart staging files.

    Raises:
        ScanError: Unsafe names, encrypted members or excessive expanded content.

    Returns:
        Iterator[bytes]: Individual encoded DICOM instances.
    """
    total = count = 0
    for path in paths:
        if not is_zipfile(path):
            count += 1
            total += path.stat().st_size
            if count > MAX_FILES or path.stat().st_size > MAX_MEMBER or total > MAX_BYTES:
                raise ScanError("DICOM upload exceeds limits")
            yield path.read_bytes()
            continue
        with ZipFile(path) as archive:
            for entry in archive.infolist():
                name = PurePosixPath(entry.filename.replace("\\", "/"))
                if name.is_absolute() or ".." in name.parts or entry.flag_bits & 1:
                    raise ScanError("Unsafe ZIP entry")
                if entry.is_dir() or "__MACOSX" in name.parts or name.name.startswith("."):
                    continue
                count += 1
                total += entry.file_size
                if count > MAX_FILES or entry.file_size > MAX_MEMBER or total > MAX_BYTES:
                    raise ScanError("Expanded DICOM upload exceeds limits")
                yield archive.read(entry)


def geometry(slices: list[Dataset]) -> np.ndarray:
    """Order slices in place and derive the voxel-centre to patient LPS affine.

    Args:
        slices (list[Dataset]): Instances belonging to one candidate series.

    Raises:
        ScanError: Incompatible, tilted, duplicate or irregular slice geometry.

    Returns:
        np.ndarray: Homogeneous XYZ-to-LPS matrix in millimetres.
    """
    if len(slices) < 2:
        raise ScanError("At least two slices required")
    first = slices[0]
    orientation = np.asarray(first.ImageOrientationPatient, float).reshape(2, 3)
    spacing = np.asarray(first.PixelSpacing, float).reshape(2)
    if not np.allclose(orientation @ orientation.T, np.eye(2), atol=1e-4) or not (
        np.isfinite(spacing).all() and (spacing > 0).all()
    ):
        raise ScanError("Invalid orientation or spacing")
    keys = ("StudyInstanceUID", "SeriesInstanceUID", "FrameOfReferenceUID", "Modality",
            "Rows", "Columns", "PhotometricInterpretation")
    if any(any(ds.get(k) != first.get(k) for k in keys)
           or not np.allclose(ds.ImageOrientationPatient, orientation.ravel(), atol=1e-5)
           or not np.allclose(ds.PixelSpacing, spacing) for ds in slices):
        raise ScanError("Upload one series with consistent geometry")
    normal = np.cross(*orientation)
    normal /= np.linalg.norm(normal)
    slices.sort(key=lambda ds: float(normal @ ds.ImagePositionPatient))
    positions = np.asarray([ds.ImagePositionPatient for ds in slices], float)
    steps = np.diff(positions, axis=0)
    dz = float(np.median(steps @ normal))
    if dz <= 1e-4 or not np.allclose(steps, normal * dz, atol=1e-3) or any(
        "SpacingBetweenSlices" in ds and not np.isclose(abs(float(ds.SpacingBetweenSlices)), dz, atol=1e-3)
        for ds in slices
    ):
        raise ScanError("Duplicate, missing, tilted or irregular slices")
    affine = np.eye(4)
    affine[:3] = np.column_stack((orientation[0] * spacing[1], orientation[1] * spacing[0],
                                  normal * dz, positions[0]))
    return affine


def decode(paths: list[Path], target: Path) -> dict:
    """Write rescaled float32 voxels in X-fastest order with an explicit spatial contract.

    Args:
        paths (list[Path]): Uploaded archives or individual instances.
        target (Path): Private staging location for the binary volume.

    Raises:
        ScanError: Unsupported pixel representation, size or invalid intensity.

    Returns:
        dict: Geometry, display defaults and binary format without patient identifiers.
    """
    slices = []
    size = 0
    for data in members(paths):
        ds = dcmread(BytesIO(data), specific_tags=[
            "StudyInstanceUID", "SeriesInstanceUID", "FrameOfReferenceUID", "Modality",
            "ImagePositionPatient", "ImageOrientationPatient", "PixelSpacing", "SpacingBetweenSlices",
            "Rows", "Columns", "SamplesPerPixel", "NumberOfFrames", "PhotometricInterpretation",
            "BitsAllocated", "BitsStored", "HighBit", "PixelRepresentation", "PixelData",
            "WindowCenter", "WindowWidth", "RescaleSlope", "RescaleIntercept"])
        size += ds.Rows * ds.Columns * 4
        if (size > MAX_BYTES or ds.file_meta.TransferSyntaxUID.is_compressed
                or ds.SamplesPerPixel != 1 or ds.PhotometricInterpretation != "MONOCHROME2"
                or int(ds.get("NumberOfFrames", 1)) != 1 or ds.BitsAllocated not in (8, 16)
                or not ds.SeriesInstanceUID or not ds.StudyInstanceUID
                or not 0 < ds.Rows <= 2048 or not 0 < ds.Columns <= 2048
                or len(ds.PixelData) != ((ds.Rows * ds.Columns * ds.BitsAllocated // 8 + 1) & ~1)):
            raise ScanError("Expected bounded uncompressed single-frame MONOCHROME2 slices")
        slices.append(ds)
    affine = geometry(slices)
    if len(slices) > 2048:
        raise ScanError("Volume depth exceeds 2048")
    lo, hi = np.inf, -np.inf
    with target.open("wb") as stream:
        for ds in slices:
            values = ds.pixel_array.astype("<f4")
            values *= float(ds.get("RescaleSlope", 1))
            values += float(ds.get("RescaleIntercept", 0))
            if not np.isfinite(values).all():
                raise ScanError("Invalid rescaling")
            lo, hi = min(lo, float(values.min())), max(hi, float(values.max()))
            values.tofile(stream)
    first = slices[0]
    return dict(dimensions=[first.Columns, first.Rows, len(slices)], modality=str(first.Modality),
                spacing_mm=np.linalg.norm(affine[:3, :3], axis=0).tolist(),
                voxel_to_lps_mm=affine.ravel().tolist(), lps_mm_to_voxel=np.linalg.inv(affine).ravel().tolist(),
                format="float32-le", order="x-fastest", minimum=lo, maximum=hi,
                center=float(np.atleast_1d(first.get("WindowCenter", (lo + hi)/2))[0]),
                width=max(1., float(np.atleast_1d(first.get("WindowWidth", hi-lo))[0])))
