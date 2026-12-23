"""Install the pinned whisper.cpp builds and model files into this workspace."""

import hashlib
import argparse
import os
from pathlib import Path
import subprocess
import zipfile

from engine import LOCAL, MODEL, VAD


RELEASE = "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/"
MODEL_RELEASE = "https://huggingface.co/ggerganov/whisper.cpp/resolve/98aa99a0a9db05ae2342309f5096248665f7cba3/"
CPU_FILES = (
    "whisper-server.exe", "whisper.dll", "ggml.dll", "ggml-base.dll",
    "ggml-cpu-alderlake.dll", "ggml-cpu-cannonlake.dll", "ggml-cpu-cascadelake.dll",
    "ggml-cpu-haswell.dll", "ggml-cpu-icelake.dll", "ggml-cpu-sandybridge.dll",
    "ggml-cpu-skylakex.dll", "ggml-cpu-sse42.dll", "ggml-cpu-x64.dll",
)
CUDA_FILES = CPU_FILES + ("ggml-cuda.dll", "cublas64_12.dll", "cublaslt64_12.dll", "cudart64_12.dll")
CUDA_LICENSE = "https://docs.nvidia.com/cuda/archive/12.4.0/eula/index.html"


def verify(path, expected):
    if not path.is_file():
        return False
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest() == expected


def download(url, destination, expected):
    if verify(destination, expected):
        return

    destination.parent.mkdir(parents=True, exist_ok=True)
    partial = destination.with_name(destination.name + ".part")
    if not verify(partial, expected):
        print(f"Downloading {destination.name}", flush=True)
        subprocess.run(
            ["curl.exe", "--fail", "--location", "--retry", "3", "--output", str(partial), url],
            check=True,
        )
    if not verify(partial, expected):
        raise RuntimeError(f"Checksum verification failed for {destination.name}.")
    partial.replace(destination)


def install_engine(kind, asset, expected):
    output = LOCAL / kind
    marker = output / ".release"
    required = CUDA_FILES if kind == "cuda" else CPU_FILES
    if marker.is_file() and marker.read_text(encoding="ascii").strip() == expected and all(
        (output / name).is_file() for name in required
    ):
        return

    archive = LOCAL / f"whisper-{kind}.zip"
    download(RELEASE + asset, archive, expected)
    output.mkdir(exist_ok=True)
    marker.unlink(missing_ok=True)
    print(f"Extracting the {kind.upper()} engine", flush=True)
    with zipfile.ZipFile(archive) as package:
        for name in required:
            matches = [entry for entry in package.infolist() if Path(entry.filename).name.lower() == name]
            if len(matches) != 1:
                raise RuntimeError(f"The {kind} release did not contain exactly one {name}.")
            partial = output / (name + ".part")
            with package.open(matches[0]) as source, partial.open("wb") as target:
                while block := source.read(1024 * 1024):
                    target.write(block)
            partial.replace(output / name)
    marker.write_text(expected, encoding="ascii")
    archive.unlink()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--release", action="store_true", help="Fetch both runtimes and all English models for Windows Setup.")
    parser.add_argument("--accept-cuda-license", action="store_true",
                        help="Accept the NVIDIA CUDA 12.4 terms for the optional GPU runtime. Review " + CUDA_LICENSE)
    args = parser.parse_args()
    if os.name != "nt":
        raise SystemExit("This setup targets x64 Windows.")
    if args.release and not args.accept_cuda_license:
        parser.error("Review " + CUDA_LICENSE + " and use --accept-cuda-license to prepare the GPU release.")
    install_engine("cpu", "whisper-bin-x64.zip", "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b")
    if args.accept_cuda_license and (args.release or subprocess.run(["where.exe", "nvidia-smi"],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode == 0):
        install_engine("cuda", "whisper-bin-win-cuda-12.4.0-x64.zip", "34f872ce724ca1ff0a4afca481853e5ee74250f8cb22153e499f953562846039")
    download(MODEL_RELEASE + MODEL.name, MODEL, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2")
    base = MODEL.parent / "ggml-base.en-q5_1.bin"
    download(MODEL_RELEASE + base.name, base, "4baf70dd0d7c4247ba2b81fafd9c01005ac77c2f9ef064e00dcf195d0e2fdd2f")
    if args.release:
        small = MODEL.parent / "ggml-small.en-q5_1.bin"
        download(MODEL_RELEASE + small.name, small, "bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30")
    download(
        "https://huggingface.co/ggml-org/whisper-vad/resolve/main/" + VAD.name,
        VAD,
        "2aa269b785eeb53a82983a20501ddf7c1d9c48e33ab63a41391ac6c9f7fb6987",
    )
    print("Local models and inference engine are ready.")
