#!/usr/bin/env python3
"""Aggregate .NET Roslyn SARIF 2.1 security analyzer reports and emit a GitHub Actions Job Summary."""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import sys
from pathlib import Path

SECURITY_RULE_PREFIX = re.compile(r"^(CA21|CA23|CA30|CA31|CA53|CA54)\d+$")


def collect_rule_categories(run: dict) -> dict[str, str]:
    categories: dict[str, str] = {}
    tool = run.get("tool", {})
    sources = [tool.get("driver", {})] + list(tool.get("extensions", []) or [])
    for src in sources:
        for rule in src.get("rules", []) or []:
            rule_id = rule.get("id")
            if not rule_id:
                continue
            props = rule.get("properties", {}) or {}
            category = str(props.get("category", ""))
            if category:
                categories[rule_id] = category
    return categories


def format_location(result: dict) -> str:
    locations = result.get("locations") or []
    if not locations:
        return "(no location)"
    phys = (locations[0] or {}).get("physicalLocation") or {}
    uri = ((phys.get("artifactLocation") or {}).get("uri")) or "(unknown)"
    line = ((phys.get("region") or {}).get("startLine"))
    if uri.startswith("file:///"):
        uri = uri[len("file:///"):]
    return f"{uri}:{line}" if line else uri


def main() -> int:
    parser = argparse.ArgumentParser(description="Summarize Roslyn SARIF 2.1 security diagnostics.")
    parser.add_argument(
        "--root",
        type=Path,
        default=Path("."),
        help="Repository root to search for SARIF files (default: current directory).",
    )
    parser.add_argument(
        "--glob",
        dest="glob_pattern",
        default="**/obj/security.sarif",
        help="Glob pattern relative to --root (default: **/obj/security.sarif).",
    )
    parser.add_argument(
        "--copy-to",
        type=Path,
        default=None,
        help="Optional directory where discovered SARIF files are copied with unique <Project>.sarif names.",
    )
    parser.add_argument(
        "--title",
        default="Roslyn Security SAST (.NET 10)",
        help="Markdown section title for the summary.",
    )
    parser.add_argument(
        "--fail-on-findings",
        action="store_true",
        help="Exit non-zero if any unsuppressed Security analyzer finding is detected.",
    )
    args = parser.parse_args()

    sarif_files = sorted(args.root.glob(args.glob_pattern))
    if not sarif_files:
        print(f"ERROR: No SARIF files matched '{args.glob_pattern}' under {args.root}", file=sys.stderr)
        return 1

    if args.copy_to is not None:
        args.copy_to.mkdir(parents=True, exist_ok=True)

    findings: list[dict] = []
    suppressed_count = 0
    total_diagnostics = 0

    for idx, sarif_path in enumerate(sarif_files):
        project_name = sarif_path.parent.parent.name or f"project-{idx}"
        if args.copy_to is not None:
            dest = args.copy_to / f"{project_name}.sarif"
            if dest.exists():
                dest = args.copy_to / f"{project_name}-{idx}.sarif"
            shutil.copy2(sarif_path, dest)

        with sarif_path.open("r", encoding="utf-8-sig") as fh:
            data = json.load(fh)

        for run in data.get("runs", []) or []:
            categories = collect_rule_categories(run)
            for result in run.get("results", []) or []:
                total_diagnostics += 1
                rule_id = str(result.get("ruleId") or "")
                category = categories.get(rule_id, "")
                is_security = category == "Security" or bool(SECURITY_RULE_PREFIX.match(rule_id))
                if not is_security:
                    continue

                if result.get("suppressions"):
                    suppressed_count += 1
                    continue

                level = str(result.get("level") or "warning").lower()
                msg = str((result.get("message") or {}).get("text") or "").strip().splitlines()[0]
                findings.append(
                    {
                        "project": project_name,
                        "rule": rule_id,
                        "level": level,
                        "location": format_location(result),
                        "message": msg[:240],
                    }
                )

    errors = [f for f in findings if f["level"] == "error"]
    warnings = [f for f in findings if f["level"] != "error"]

    lines = [
        f"## {args.title}",
        "",
        "| Metric | Count |",
        "| :--- | ---: |",
        f"| Projects analyzed (SARIF 2.1) | {len(sarif_files)} |",
        f"| Unsuppressed Security Errors | {len(errors)} |",
        f"| Unsuppressed Security Warnings | {len(warnings)} |",
        f"| Documented/Suppressed Security Findings | {suppressed_count} |",
        f"| Total Compiler/Analyzer Diagnostics Scanned | {total_diagnostics} |",
    ]

    if findings:
        lines.extend(
            [
                "",
                "### Unsuppressed Security Findings",
                "",
                "| Project | Rule | Level | Location | Message |",
                "| :--- | :--- | :--- | :--- | :--- |",
            ]
        )
        for item in findings[:100]:
            lines.append(
                f"| `{item['project']}` | `{item['rule']}` | `{item['level']}` | "
                f"`{item['location']}` | {item['message']} |"
            )

    markdown = "\n".join(lines) + "\n"
    print(markdown)

    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as fh:
            fh.write(markdown + "\n")

    if args.fail_on_findings and findings:
        print(
            f"ERROR: Found {len(findings)} unsuppressed .NET Security Analyzer finding(s).",
            file=sys.stderr,
        )
        return 1

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
