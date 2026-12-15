#!/usr/bin/env python3
"""Runs native order planning against an isolated copy of the built Godot preview."""

import argparse
import json
import shutil
import subprocess
import tempfile
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--godot", default="godot")
    parser.add_argument("--project", type=Path)
    arguments = parser.parse_args()
    repository = Path(__file__).resolve().parents[2]
    original = (arguments.project or repository / "src/GalaxyCommand.Godot").resolve()
    script = Path(__file__).with_name("OrderPlanning.gd").resolve()
    with tempfile.TemporaryDirectory(prefix="galaxy-order-planning-integration-") as directory:
        scratch = Path(directory)
        project = scratch / "project"
        shutil.copytree(original, project, ignore=shutil.ignore_patterns("bin", "obj", "*.sln", "*.csproj"))
        build = Path(".godot/mono/temp/bin")
        shutil.copytree(original / build, project / build)
        fixture = project / build / "Debug/DevelopmentContent/galaxy-command.preview/visual-preview.json"
        scenario = json.loads(fixture.read_text(encoding="utf-8"))
        template = scenario["values"]["ships"][0]
        scenario["values"]["ships"] = [
            dict(template, id=f"fleet-{index + 1}", cargo=[], x=-240 + 80 * (index % 4), y=120 - 80 * (index // 4))
            for index in range(8)
        ]
        fixture.write_text(json.dumps(scenario), encoding="utf-8")
        (project / "override.cfg").write_text(
            '[application]\nconfig/use_custom_user_dir=true\nconfig/custom_user_dir_name="GalaxyCommandOrderPlanningIntegration"\n',
            encoding="utf-8",
        )
        return subprocess.run(
            [arguments.godot, "--headless", "--fixed-fps", "60", "--log-file", str(scratch / "godot.log"),
             "--path", str(project), "--script", str(script)],
            cwd=repository, timeout=120,
        ).returncode


if __name__ == "__main__":
    raise SystemExit(main())
