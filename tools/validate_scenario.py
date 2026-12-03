#!/usr/bin/env python3
import json
import sys
from pathlib import Path


def validate(path: Path) -> None:
    document = json.loads(path.read_text(encoding="utf-8"))
    if document.get("schemaVersion") != 1:
        raise ValueError("schemaVersion must be 1")
    if not document.get("id"):
        raise ValueError("id is required")
    policy = document.get("policy", {})
    if policy.get("unmatched") not in {"vanilla", "error"}:
        raise ValueError("policy.unmatched must be vanilla or error")
    if policy.get("conflict") not in {"error", "first"}:
        raise ValueError("policy.conflict must be error or first")
    ids = []
    def walk(steps):
        for step in steps:
            ids.append(step["id"])
            for branch in step.get("branches", []):
                walk(branch.get("then", []))
    walk(document.get("steps", []))
    duplicate = sorted({x for x in ids if ids.count(x) > 1})
    if duplicate:
        raise ValueError(f"duplicate step ids: {', '.join(duplicate)}")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("usage: validate_scenario.py SCENARIO.json")
    validate(Path(sys.argv[1]))
    print(f"valid scenario: {sys.argv[1]}")
