"""Loopback DICOM viewer API. Run one worker per storage directory."""
import json
import os
from contextlib import asynccontextmanager
from datetime import datetime, timezone
from pathlib import Path
from shutil import rmtree
from threading import Lock
from uuid import UUID, uuid4

from fastapi import APIRouter, BackgroundTasks, FastAPI, HTTPException, UploadFile
from fastapi.responses import FileResponse, RedirectResponse

try:
    from .volume import MAX_BYTES, MAX_FILES, ScanError, decode
except ImportError:
    from volume import MAX_BYTES, MAX_FILES, ScanError, decode

ROOT = Path(os.getenv("DICOM_DATA", Path(__file__).with_name("data")))
LOCK = Lock()
SLOT = Lock()


def save(folder: Path, state: str, **fields: object) -> dict:
    """Commit a session manifest atomically on the volume filesystem.

    Args:
        folder (Path): Server-owned session directory.
        state (str): New lifecycle state.
        **fields (object): Public result fields.

    Returns:
        dict: Committed session snapshot.
    """
    snapshot = dict(id=folder.name, state=state, updated=datetime.now(timezone.utc).isoformat(), **fields)
    pending = folder / "pending.json"
    pending.write_text(json.dumps(snapshot, allow_nan=False))
    pending.replace(folder / "session.json")
    return snapshot


def session(session_id: UUID) -> dict:
    """Resolve canonical session identifiers under the configured data root.

    Args:
        session_id (UUID): Requested scan identifier.

    Raises:
        HTTPException: Unknown session.

    Returns:
        dict: Last committed snapshot.
    """
    path = ROOT / str(session_id) / "session.json"
    if not path.is_file():
        raise HTTPException(404, "Session not found")
    return json.loads(path.read_text())


@asynccontextmanager
async def lifespan(_: FastAPI):
    """Recover interrupted jobs before accepting requests.

    Args:
        _ (FastAPI): Single-worker application.

    Returns:
        AsyncIterator[None]: Active service lifetime.
    """
    ROOT.mkdir(mode=0o700, parents=True, exist_ok=True)
    for path in ROOT.glob("*/session.json"):
        if json.loads(path.read_text())["state"] in ("decoding", "uploading"):
            rmtree(path.parent / "staging", ignore_errors=True)
            save(path.parent, "failed", error="Interrupted upload. Retry this session.")
    yield


app = FastAPI(title="Polaris DICOM Receiver", version="0.1.0", lifespan=lifespan)
health = APIRouter(prefix="/api/v1/health", tags=["System"])
sessions = APIRouter(prefix="/api/v1/sessions", tags=["Sessions"])
dicom = APIRouter(prefix="/api/v1/sessions", tags=["DICOM"])
volumes = APIRouter(prefix="/api/v1/sessions", tags=["Volumes"])
videos = APIRouter(prefix="/api/v1/sessions", tags=["Video"])

VIDEO_LIMIT = 2 << 30
VIDEO_EXTENSIONS = {".avi", ".m4v", ".mov", ".mp4", ".mkv", ".ogg", ".webm"}


@app.api_route("/", methods=["GET","HEAD","POST","PUT","PATCH","DELETE","OPTIONS","TRACE","CONNECT"],
               include_in_schema=False, tags=["System"])
def docs():
    return RedirectResponse("/docs", status_code=303)


@health.get("")
def status():
    """Report service liveness and whether the single decode slot is occupied.

    Returns:
        dict: Local service and worker state.
    """
    return {"status": "ok", "busy": SLOT.locked()}


@sessions.post("", status_code=201)
def create():
    """Create an empty private session directory.

    Returns:
        dict: New session manifest.
    """
    folder = ROOT / str(uuid4())
    folder.mkdir(mode=0o700)
    return save(folder, "created")


@sessions.get("")
def listing():
    """List committed sessions in reverse update order.

    Returns:
        list[dict]: Public manifests without patient identifiers.
    """
    with LOCK:
        return sorted((json.loads(p.read_text()) for p in ROOT.glob("*/session.json")),
                      key=lambda item: item["updated"], reverse=True)


@sessions.get("/{session_id}")
def get_session(session_id: UUID):
    """Return one session manifest.

    Args:
        session_id (UUID): Requested scan identifier.

    Returns:
        dict: Committed session snapshot.
    """
    return session(session_id)


@sessions.delete("/{session_id}", status_code=204)
def delete(session_id: UUID):
    """Remove only an idle, known scan directory.

    Args:
        session_id (UUID): Explicit deletion target.

    Raises:
        HTTPException: Active upload or decode.

    Returns:
        None: Empty HTTP 204 response.
    """
    with LOCK:
        if session(session_id)["state"] in ("uploading", "decoding"):
            raise HTTPException(409, "Scan is busy")
        rmtree(ROOT / str(session_id))


def process(folder: Path, paths: list[Path]) -> None:
    """Publish a complete volume or a sanitized failure and release staging storage.

    Args:
        folder (Path): Reserved scan directory.
        paths (list[Path]): Bounded staged upload parts.

    Returns:
        None: Result committed to the session manifest.
    """
    try:
        binary = folder / "staging" / "volume.raw"
        metadata = decode(paths, binary)
        binary.replace(folder / "volume.raw")
        save(folder, "ready", volume=metadata)
    except Exception as exc:
        save(folder, "failed", error=str(exc) if isinstance(exc, ScanError) else
             "Invalid DICOM or storage error. Check encoding and disk space.")
    finally:
        rmtree(folder / "staging", ignore_errors=True)
        SLOT.release()


@dicom.post("/{session_id}/dicom", status_code=202)
def upload(session_id: UUID, files: list[UploadFile], tasks: BackgroundTasks):
    """Reserve one decoding slot and stage parts under generated filenames.

    Args:
        session_id (UUID): Created or retryable session.
        files (list[UploadFile]): A ZIP or one multipart field per DICOM slice.
        tasks (BackgroundTasks): Thread-pool dispatch after HTTP acknowledgement.

    Raises:
        HTTPException: Invalid lifecycle, concurrent job or upload exceeding budget.

    Returns:
        dict: Pollable decoding state.
    """
    folder = ROOT / str(session_id)
    staging = folder / "staging"
    with LOCK:
        if session(session_id)["state"] not in ("created", "failed"):
            raise HTTPException(409, "Create a new session or retry a failed one")
        if not SLOT.acquire(False):
            raise HTTPException(429, "Decoder busy")
        try:
            save(folder, "uploading")
        except Exception:
            SLOT.release()
            raise
    try:
        staging.mkdir(mode=0o700)
        paths, total = [], 0
        if len(files) > MAX_FILES:
            raise HTTPException(413, "Too many parts")
        for index, part in enumerate(files):
            paths.append(staging / str(index))
            with paths[-1].open("wb") as stream:
                while chunk := part.file.read(1 << 20):
                    total += len(chunk)
                    if total > MAX_BYTES:
                        raise HTTPException(413, "Upload exceeds 512 MiB")
                    stream.write(chunk)
        snapshot = save(folder, "decoding")
        tasks.add_task(process, folder, paths)
        return snapshot
    except Exception:
        rmtree(staging, ignore_errors=True)
        SLOT.release()
        save(folder, "failed", error="Upload failed")
        raise


@volumes.get("/{session_id}/volume/metadata")
def metadata(session_id: UUID):
    if (item := session(session_id))["state"] != "ready":
        raise HTTPException(409, "Volume not ready")
    return item["volume"]


@volumes.get("/{session_id}/volume/data", response_class=FileResponse)
def data(session_id: UUID):
    metadata(session_id)
    return FileResponse(ROOT / str(session_id) / "volume.raw", media_type="application/octet-stream",
                        headers={"Cache-Control": "no-store"})


@videos.post("/{session_id}/video", status_code=202)
def upload_video(session_id: UUID, file: UploadFile):
    """Store a prerecorded ultrasound video under a generated private name.

    Args:
        session_id (UUID): Created scan identifier.
        file (UploadFile): Video stream supplied through the REST multipart body.

    Raises:
        HTTPException: Unsupported extension, active session or size overflow.

    Returns:
        dict: Session snapshot containing video byte count and media type.
    """
    folder = ROOT / str(session_id)
    with LOCK:
        if session(session_id)["state"] not in ("created", "failed", "video_ready"):
            raise HTTPException(409, "Session is busy or contains a decoded volume")
        extension = Path(file.filename or "").suffix.lower()
        if extension not in VIDEO_EXTENSIONS:
            raise HTTPException(415, "Unsupported video extension")
        target = folder / ("video" + extension)
        if target.exists():
            target.unlink()
        total = 0
        with target.open("wb") as stream:
            while chunk := file.file.read(1 << 20):
                total += len(chunk)
                if total > VIDEO_LIMIT:
                    target.unlink(missing_ok=True)
                    raise HTTPException(413, "Video exceeds 2 GiB")
                stream.write(chunk)
        return save(folder, "video_ready", video={"bytes": total, "extension": extension,
                                                     "content_type": file.content_type or "application/octet-stream"})


@videos.get("/{session_id}/video/data", response_class=FileResponse)
def video_data(session_id: UUID):
    """Stream the stored video artifact to a local decoder.

    Args:
        session_id (UUID): Requested scan identifier.

    Raises:
        HTTPException: No video artifact is ready.

    Returns:
        FileResponse: Original uploaded video bytes.
    """
    item = session(session_id)
    if item["state"] != "video_ready":
        raise HTTPException(409, "Video not ready")
    extension = item["video"]["extension"]
    return FileResponse(ROOT / str(session_id) / ("video" + extension),
                        media_type=item["video"]["content_type"],
                        headers={"Cache-Control": "no-store"})


for router in (health, sessions, dicom, volumes, videos):
    app.include_router(router)
