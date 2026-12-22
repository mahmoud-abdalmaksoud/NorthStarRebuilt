#!/usr/bin/env python3
"""Validate Semantic Versioning (SemVer 2.0.0) tags, check Directory.Build.props alignment,
and emit deterministic container/release metadata for GitHub Actions."""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

SEMVER_RE = re.compile(
    r"^v?(?P<major>0|[1-9]\d*)\.(?P<minor>0|[1-9]\d*)\.(?P<patch>0|[1-9]\d*)"
    r"(?:-(?P<prerelease>(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*)"
    r"(?:\.(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*))*))?"
    r"(?:\+(?P<build>[0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*))?$"
)


def read_props_version_prefix(props_path: Path) -> str | None:
    if not props_path.is_file():
        return None
    tree = ET.parse(props_path)
    root = tree.getroot()
    for elem in root.iter("VersionPrefix"):
        if elem.text and elem.text.strip():
            return elem.text.strip()
    return None


def main() -> int:
    parser = argparse.ArgumentParser(description="Validate Semantic Version tag and emit release metadata.")
    parser.add_argument("version_or_tag", help="Tag (e.g. v1.0.0) or semver string (e.g. 1.0.0-rc.1).")
    parser.add_argument(
        "--require-v-prefix",
        action="store_true",
        help="Require leading 'v' prefix (standard Git release tag convention).",
    )
    parser.add_argument(
        "--props-file",
        type=Path,
        default=Path("Directory.Build.props"),
        help="Path to Directory.Build.props to verify VersionPrefix alignment for stable releases.",
    )
    parser.add_argument(
        "--check-props-match",
        action="store_true",
        help="Fail if core MAJOR.MINOR.PATCH does not match <VersionPrefix> in Directory.Build.props.",
    )
    parser.add_argument("--github-output", type=Path, default=None, help="Optional GITHUB_OUTPUT file path.")
    args = parser.parse_args()

    raw = args.version_or_tag.strip()
    if args.require_v_prefix and not raw.startswith("v"):
        print(f"ERROR: Release tag '{raw}' must start with 'v' (e.g. v1.0.0).", file=sys.stderr)
        return 1

    match = SEMVER_RE.match(raw)
    if not match:
        print(f"ERROR: '{raw}' is not a valid Semantic Version (MAJOR.MINOR.PATCH[-prerelease]).", file=sys.stderr)
        return 1

    major = match.group("major")
    minor = match.group("minor")
    patch = match.group("patch")
    prerelease = match.group("prerelease") or ""
    core_version = f"{major}.{minor}.{patch}"
    full_version = f"{core_version}-{prerelease}" if prerelease else core_version
    is_prerelease = bool(prerelease)
    git_tag = f"v{full_version}"

    props_version = read_props_version_prefix(args.props_file)
    if args.check_props_match:
        if not props_version:
            print(f"ERROR: <VersionPrefix> not found in {args.props_file}.", file=sys.stderr)
            return 1
        if props_version != core_version:
            print(
                f"ERROR: Release tag core version '{core_version}' does not match "
                f"<VersionPrefix>{props_version}</VersionPrefix> in {args.props_file}.",
                file=sys.stderr,
            )
            return 1

    result = {
        "version": full_version,
        "core_version": core_version,
        "major": major,
        "minor": f"{major}.{minor}",
        "patch": patch,
        "prerelease": prerelease,
        "is_prerelease": is_prerelease,
        "git_tag": git_tag,
        "props_version_prefix": props_version,
        "publish_latest": not is_prerelease,
    }

    print(json.dumps(result, indent=2))

    out_path = args.github_output or (Path(os.environ["GITHUB_OUTPUT"]) if os.environ.get("GITHUB_OUTPUT") else None)
    if out_path:
        with out_path.open("a", encoding="utf-8") as fh:
            for k, v in result.items():
                val = str(v).lower() if isinstance(v, bool) else ("" if v is None else str(v))
                fh.write(f"{k}={val}\n")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
