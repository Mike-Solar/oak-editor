"""Check every generated C# import against a Linux SDK without loading it."""
from pathlib import Path
import re
import subprocess
import sys


def missing(bindings, symbols):
    names = re.findall(r'\[LibraryImport\("quercus_engine", EntryPoint = "(quercus_\w+)"\)\]', bindings)
    if not names or len(names) != bindings.count("[LibraryImport("):
        raise ValueError("Empty or unrecognized Quercus import list")
    exported = set()
    for line in symbols.splitlines():
        fields = line.split()
        if len(fields) >= 2 and fields[1] in {"T", "W", "i"}:
            exported.add(fields[0].split("@@", 1)[0])
    return sorted(set(names) - exported)


if __name__ == "__main__":
    symbols = subprocess.check_output(
        ["nm", "-D", "--defined-only", "-P", "--", sys.argv[1]], text=True)
    bindings = Path(__file__).with_name("Native.g.cs").read_text(encoding="utf-8")
    absent = missing(bindings, symbols)
    if absent:
        raise SystemExit("Missing Quercus functions: " + ", ".join(absent))
