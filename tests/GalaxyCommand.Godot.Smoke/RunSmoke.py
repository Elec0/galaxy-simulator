#!/usr/bin/env python3
"""Run the basic Godot smoke check against a built client and a dedicated test profile."""

import argparse
import shutil
import subprocess
import tempfile
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--godot", default="godot")
    parser.add_argument("--project", type=Path)
    args = parser.parse_args()
    repository = Path(__file__).resolve().parents[2]
    original = (args.project or repository / "src/GalaxyCommand.Godot").resolve()
    assembly = original / ".godot/mono/temp/bin/Debug/GalaxyCommand.Godot.dll"
    if not assembly.is_file():
        parser.error(f"Import and build the Godot client first. Missing {assembly}")

    script = Path(__file__).with_name("StartupAndMove.gd").resolve()
    with tempfile.TemporaryDirectory(prefix="galaxy-godot-smoke-") as directory:
        scratch = Path(directory)
        project = scratch / "project"
        shutil.copytree(original, project)
        (project / "override.cfg").write_text(
            '[application]\nconfig/use_custom_user_dir=true\nconfig/custom_user_dir_name="GalaxyCommandStartupSmoke"\n',
            encoding="utf-8",
        )
        return subprocess.run(
            [args.godot, "--headless", "--language", "en", "--log-file", str(scratch / "godot.log"),
             "--path", str(project), "--script", str(script)],
            timeout=20,
        ).returncode


if __name__ == "__main__":
    raise SystemExit(main())
