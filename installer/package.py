"""Build the Windows installer and architecture-specific portable archives."""

import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "src/SiliconCheck/SiliconCheck.csproj"
UPDATER = ROOT / "src/SiliconCheck.Updater/SiliconCheck.Updater.csproj"
ARCHITECTURES = ("x64", "x86", "arm64")
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")


def run(*args):
    subprocess.run([str(arg) for arg in args], cwd=ROOT, check=True)


def package(args):
    if not VERSION or not re.fullmatch(r"\d+\.\d+\.\d+", VERSION):
        raise SystemExit("Set a three-part Version in Directory.Build.props.")
    target = args.out.resolve()
    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".stage-", dir=target) as work:
        stage = Path(work)
        updater = stage / "updater"
        run(args.dotnet, "build", UPDATER, "-c", "Release", "-o", updater, "-p:RestoreLockedMode=true")
        payload_files = set()
        for architecture in ARCHITECTURES:
            rid = f"win-{architecture}"
            compiled = stage / "compiled" / rid
            payload = stage / rid
            payload.mkdir()
            run(args.dotnet, "build", PROJECT, "-c", "Release", "-r", rid,
                "-o", compiled, "-p:RestoreLockedMode=true")
            for filename in compiled.iterdir():
                if filename.suffix in {".dll", ".exe", ".config"}:
                    shutil.copy2(filename, payload)
            required = {"SiliconCheck.exe", "SiliconCheck.exe.config", "LibreHardwareMonitorLib.dll", "DiskInfoToolkit.dll"}
            produced = {f.name for f in payload.iterdir()}
            if not required.issubset(produced):
                raise SystemExit(f"Incomplete {rid} payload. Missing {sorted(required - produced)}")
            shutil.copy2(ROOT / "THIRD-PARTY.md", payload / "ThirdPartyNotices.txt")
            shutil.copytree(ROOT / "licenses", payload / "licenses")
            shutil.copy2(updater / "SiliconCheck.Updater.exe", payload)
            files = sorted(path for path in payload.rglob("*") if path.is_file())
            manifest = payload / "SiliconCheck.files"
            manifest.write_text("\n".join(file.relative_to(payload).as_posix() for file in files) + "\n", encoding="utf-8")
            files.append(manifest)
            payload_files.update(path.relative_to(payload) for path in files)
            with ZipFile(target / f"SiliconCheck-Windows-{architecture}-Portable.zip", "w",
                         compression=ZIP_DEFLATED, compresslevel=9) as archive:
                for filename in files:
                    archive.write(filename, filename.relative_to(payload))

        deletion_script = []
        for file in sorted(payload_files):
            deletion_script.append('  Delete "$INSTDIR\\' + "\\".join(file.parts) + '"')
        (stage / "remove-files.nsh").write_text("\n".join(deletion_script) + "\n", encoding="utf-8")
        prefix = "/" if os.name == "nt" else "-"
        run(args.makensis, f"{prefix}V2", f"{prefix}DSTAGE={stage}",
            f"{prefix}DOUTPUT={target}", f"{prefix}DSEP={os.sep}", f"{prefix}DVERSION={VERSION}",
            ROOT / "installer/SiliconCheck.nsi")

    artifacts = [target / "SiliconCheck-Setup.exe"] + [
        target / f"SiliconCheck-Windows-{architecture}-Portable.zip" for architecture in ARCHITECTURES
    ]
    checksum_lines = []
    for artifact in artifacts:
        checksum_lines.append(hashlib.sha256(artifact.read_bytes()).hexdigest() + "  " + artifact.name)
        print(f"{artifact.name}: {artifact.stat().st_size:,} bytes")
    (target / "SHA256SUMS.txt").write_text("\n".join(checksum_lines) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--makensis", default="makensis")
    parser.add_argument("--out", type=Path, default=ROOT / "out")
    package(parser.parse_args())
