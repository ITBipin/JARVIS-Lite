#!/usr/bin/env python3
"""
JARVIS Lite - Local Offline Wake-Word Worker (openWakeWord + ONNX Runtime)

Security guarantees:
- Communicates exclusively over anonymous stdin/stdout pipes with JARVIS Lite.
- Opens NO TCP/UDP sockets, binds NO ports, makes NO network requests.
- Does NOT download models at runtime.
- Does NOT write audio samples to disk.

Binary stdin protocol:
  [uint8 frame_type][uint32 little-endian payload_len][payload_bytes]
    0x01 = raw 16kHz, 16-bit signed LE, mono PCM bytes
    0x02 = UTF-8 JSON control command: {"cmd": "reset"} or {"cmd": "stop"}

Stdout protocol:
  Newline-delimited JSON messages:
    {"type": "ready", "message": "..."}
    {"type": "detected", "score": 0.87}
    {"type": "error", "message": "..."}
"""

from __future__ import annotations

import argparse
import json
import os
import struct
import sys
from pathlib import Path

FRAME_AUDIO = 0x01
FRAME_CONTROL = 0x02
REQUIRED_CHUNK_SAMPLES = 1280  # 80 ms at 16 kHz (openWakeWord expected frame size)

# Enforce offline environment flags defensively.
os.environ.setdefault("HF_HUB_OFFLINE", "1")
os.environ.setdefault("TRANSFORMERS_OFFLINE", "1")
os.environ.setdefault("OPENWAKEWORD_OFFLINE", "1")
os.environ.setdefault("NO_PROXY", "*")


def emit(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def read_exact(stream, count: int) -> bytes | None:
    chunks = bytearray()
    while len(chunks) < count:
        data = stream.read(count - len(chunks))
        if not data:
            return None
        chunks.extend(data)
    return bytes(chunks)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Offline openWakeWord worker for JARVIS Lite.")
    parser.add_argument("--model", required=True, help="Path to local .onnx wake-word model file.")
    parser.add_argument("--threshold", type=float, default=0.5, help="Detection threshold in (0, 1).")
    parser.add_argument("--sample-rate", type=int, default=16000, help="Expected PCM sample rate (16000).")
    parser.add_argument("--phrase", default="Hey Jarvis", help="Display name of the wake phrase.")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    model_path = Path(args.model).resolve()

    if not model_path.is_file():
        emit({
            "type": "error",
            "message": f"Wake-word model file not found: {model_path}. See models/README.md.",
        })
        return 2

    if args.sample_rate != 16000:
        emit({
            "type": "error",
            "message": f"openWakeWord requires 16000 Hz audio (got {args.sample_rate} Hz).",
        })
        return 2

    if not (0.0 < args.threshold < 1.0):
        emit({
            "type": "error",
            "message": f"Detection threshold must be between 0 and 1 (got {args.threshold}).",
        })
        return 2

    try:
        import numpy as np  # type: ignore
    except ImportError:
        emit({
            "type": "error",
            "message": "Missing Python dependency 'numpy'. Run scripts/setup.ps1.",
        })
        return 3

    try:
        import onnxruntime  # type: ignore  # noqa: F401
    except ImportError:
        emit({
            "type": "error",
            "message": "Missing Python dependency 'onnxruntime'. Run scripts/setup.ps1.",
        })
        return 3

    try:
        from openwakeword.model import Model  # type: ignore
    except ImportError:
        emit({
            "type": "error",
            "message": "Missing Python dependency 'openwakeword'. Run scripts/setup.ps1.",
        })
        return 3

    try:
        oww_model = Model(
            wakeword_models=[str(model_path)],
            inference_framework="onnx",
        )
    except Exception as exc:
        emit({
            "type": "error",
            "message": f"Failed to load local openWakeWord ONNX model: {exc}",
        })
        return 4

    emit({
        "type": "ready",
        "message": f"Loaded local openWakeWord model '{model_path.name}' for \"{args.phrase}\".",
    })

    stdin_bin = sys.stdin.buffer
    sample_buffer = np.empty(0, dtype=np.int16)

    while True:
        header = read_exact(stdin_bin, 5)
        if header is None:
            # Parent closed stdin -> exit cleanly.
            break

        frame_type, payload_len = struct.unpack("<BI", header)
        if payload_len > 1024 * 1024:
            emit({"type": "error", "message": "Rejected oversized IPC frame."})
            return 5

        payload = read_exact(stdin_bin, payload_len) if payload_len > 0 else b""
        if payload is None:
            break

        if frame_type == FRAME_CONTROL:
            try:
                cmd_obj = json.loads(payload.decode("utf-8"))
                cmd = cmd_obj.get("cmd")
            except (UnicodeDecodeError, json.JSONDecodeError):
                continue

            if cmd == "stop":
                break
            if cmd == "reset":
                sample_buffer = np.empty(0, dtype=np.int16)
                try:
                    oww_model.reset()
                except Exception:
                    pass
            continue

        if frame_type != FRAME_AUDIO or len(payload) < 2:
            continue

        # Ensure even byte count for int16 PCM samples.
        usable_len = len(payload) - (len(payload) % 2)
        incoming = np.frombuffer(payload[:usable_len], dtype=np.int16)
        sample_buffer = np.concatenate((sample_buffer, incoming)) if sample_buffer.size else incoming.copy()

        while sample_buffer.size >= REQUIRED_CHUNK_SAMPLES:
            chunk = sample_buffer[:REQUIRED_CHUNK_SAMPLES]
            sample_buffer = sample_buffer[REQUIRED_CHUNK_SAMPLES:]

            try:
                predictions = oww_model.predict(chunk)
            except Exception as exc:
                emit({"type": "error", "message": f"Wake-word inference failed: {exc}"})
                return 6

            best_score = 0.0
            for score in predictions.values():
                try:
                    val = float(score)
                    if val > best_score:
                        best_score = val
                except (TypeError, ValueError):
                    continue

            if best_score >= args.threshold:
                emit({"type": "detected", "score": round(best_score, 4)})
                try:
                    oww_model.reset()
                except Exception:
                    pass
                sample_buffer = np.empty(0, dtype=np.int16)
                break

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
