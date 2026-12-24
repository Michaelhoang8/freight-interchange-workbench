"""Install the official SDK in ignored .runtime, with publisher SHA-512 verification."""
import hashlib
import os
from pathlib import Path
import platform
import tarfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
runtime = ROOT / ".runtime"
runtime.mkdir(exist_ok=True)
if platform.machine().lower() not in {"amd64", "x86_64"}:
    raise SystemExit("This bootstrap pins x64 only; install .NET SDK 10.0.404 for your architecture from Microsoft.")
assets = {
    "nt": ("win-x64.zip", "330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a620bf95489d628e1ed6f5122401793ee4887cca4a019122361a1231497f632ee"),
    "posix": ("linux-x64.tar.gz", "577d0eb17fec33d029104c5c63a1ab0accc3e28776274abef2218dbac5af18d2109b5406d26b31d76f5c245215e3ba0926a94c20246c672c41847c9e1eb1dc50")
}
if os.name == "posix" and platform.system() != "Linux":
    raise SystemExit("Use Microsoft's macOS SDK; this bootstrap pins Windows and Linux x64.")
suffix, checksum = assets[os.name]
name = "dotnet-sdk-10.0.404-" + suffix
archive = runtime / name
if not archive.exists():
    with urllib.request.urlopen("https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/" + name, timeout=60) as source, archive.open("wb") as output:
        while chunk := source.read(1024 * 1024):
            output.write(chunk)
with archive.open("rb") as source:
    if hashlib.file_digest(source, "sha512").hexdigest() != checksum:
        raise ValueError("SDK checksum mismatch; archive was not extracted")
target = runtime / "dotnet"
target.mkdir(exist_ok=True)
if os.name == "nt":
    with zipfile.ZipFile(archive) as package:
        for member in package.infolist():
            if not (target / member.filename).resolve().is_relative_to(target.resolve()):
                raise ValueError("Unsafe archive path")
        package.extractall(target)
else:
    with tarfile.open(archive) as package:
        package.extractall(target, filter="data")
print("Verified .NET SDK 10.0.404 installed in .runtime/dotnet; no global settings changed.")
