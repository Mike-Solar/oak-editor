"""Run the NativeAOT editor against the local Quercus build on a real desktop."""
import os
from pathlib import Path
import shutil
import subprocess
import sys

publish, sdk = (Path(p).resolve(strict=True) for p in sys.argv[1:])
windows = sys.platform == "win32"
suffix = ".exe" if windows else ""
library = "quercus_engine.dll" if windows else "libquercus_engine.dylib"
for name in [library, "quercus-worker" + suffix]:
    shutil.copy2(sdk / name, publish / name)
program = publish / ("Oak.Desktop" + suffix)
if (publish / "Oak.Desktop.dll").exists() or (publish / "coreclr.dll").exists():
    raise RuntimeError("Expected NativeAOT output")
env = dict(os.environ, DOTNET_ROOT=str(publish / "no-runtime"))
for case, marker in [("surface", "DESKTOP_SURFACE_OK"), ("welcome", "DESKTOP_SDR_OK"), ("captions", "CAPTIONS_OK")]:
    result = subprocess.run([program, "--smoke", case], env=env, timeout=120,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    sys.stdout.buffer.write(result.stdout)
    result.check_returncode()
    if marker.encode() not in result.stdout or b"OAK_EDITOR_OK" not in result.stdout:
        raise RuntimeError(f"Missing {case} result")
