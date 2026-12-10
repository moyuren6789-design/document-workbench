import argparse
import os
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory


def nsis_path(path: Path) -> str:
    """Escape characters that have special meaning inside an NSIS string."""
    return str(path).replace("$", "$$").replace('"', '$\\"')


def uninstall_commands(payload: Path) -> str:
    files = []
    directories = set()
    for path in sorted(payload.rglob("*")):
        relative = path.relative_to(payload)
        if not path.is_file() or path.suffix.lower() in {".pyc", ".pdb"} or "__pycache__" in relative.parts:
            continue
        files.append(f'    Delete "$INSTDIR\\{nsis_path(relative)}"')
        directories.update(parent for parent in relative.parents if parent.parts)
    for directory in sorted(directories, key=lambda path: (-len(path.parts), str(path))):
        files.append(f'    RMDir "$INSTDIR\\{nsis_path(directory)}"')
    return "\n".join(files) + "\n"


def main() -> None:
    parser = argparse.ArgumentParser(description="Build the Windows x64 installer from the published application.")
    parser.add_argument("--makensis", type=Path, required=True)
    parser.add_argument("--payload", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--scratch", type=Path)
    args = parser.parse_args()
    payload = args.payload.resolve()
    output = args.output.resolve()
    for name in ("DocumentWorkbench.exe", "DocumentWorkbench.pri", "backend/bridge.py", "runtime/python.exe", "Assets/Workbench.ico"):
        if not (payload / name).is_file():
            parser.error(f"Published application is missing {name}")
    output.parent.mkdir(parents=True, exist_ok=True)
    script = Path(__file__).resolve().with_name("Workbench.nsi")
    prefix = "/" if os.name == "nt" else "-"
    with TemporaryDirectory(dir=args.scratch, prefix="setup-") as directory:
        manifest = Path(directory).resolve() / "uninstall.nsh"
        manifest.write_text(uninstall_commands(payload), encoding="utf-8-sig")
        command = [
            str(args.makensis.resolve()), f"{prefix}INPUTCHARSET", "UTF8", f"{prefix}V2",
            f"{prefix}DPAYLOAD={nsis_path(payload)}", f"{prefix}DSETUP_OUTPUT={nsis_path(output)}",
            f"{prefix}DUNINSTALL_MANIFEST={nsis_path(manifest)}", str(script),
        ]
        subprocess.run(command, check=True)
    print(output)


if __name__ == "__main__":
    main()
