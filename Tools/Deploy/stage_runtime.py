"""Copy the WebGL Kafka bridge runtime from the verified project and pinned SDK."""
from argparse import ArgumentParser
from hashlib import file_digest
import json
from pathlib import Path
from shutil import copy2

PROJECT = Path(__file__).resolve().parents[2]


def copy(source, output):
    output.parent.mkdir(parents=True, exist_ok=True)
    copy2(source, output)


def stage(observatory, requirements, output):
    if output.exists() and any(output.iterdir()):
        raise ValueError("Use an empty directory for the bridge build context.")
    output.mkdir(parents=True, exist_ok=True)
    for name in ("fab-live.mjs", "fab-kafka.mjs", "fab-kafka.py"):
        path = Path("Tools") / name
        copy(PROJECT / path, output / path)
    for name in ("fab_layout.json", "source_validation.json"):
        path = Path("Assets/OHTFab/Resources/OHTFab") / name
        copy(PROJECT / path, output / path)
    for name in ("package.json", "package-lock.json", "LICENSE", "src/live.ts", "src/model.ts"):
        copy(observatory / name, output / "observatory" / name)
    copy(requirements, output / "requirements.txt")
    copy(PROJECT / "Tools/Deploy/Dockerfile", output / "Dockerfile")
    manifest = {}
    for path in sorted(output.rglob("*")):
        if path.is_file():
            with path.open("rb") as data:
                manifest[path.relative_to(output).as_posix()] = file_digest(data, "sha256").hexdigest()
    (output / "SHA256SUMS.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--observatory", type=Path, required=True)
    parser.add_argument("--requirements", type=Path, required=True,
                        help="Team services/ingestion/requirements.txt")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    stage(args.observatory, args.requirements, args.output)