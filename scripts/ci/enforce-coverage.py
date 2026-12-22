#!/usr/bin/env python3
"""Enforce Cobertura line, branch, and layer coverage thresholds and report PR changed-code coverage."""

from __future__ import annotations

import argparse
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

BRANCH_RE = re.compile(r"\((\d+)/(\d+)\)")
HUNK_RE = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@")


def parse_cobertura(xml_path: Path) -> dict:
    tree = ET.parse(xml_path)
    root = tree.getroot()

    overall_line = float(root.attrib.get("line-rate", "0")) * 100.0
    overall_branch = float(root.attrib.get("branch-rate", "0")) * 100.0
    lines_covered = int(root.attrib.get("lines-covered", "0"))
    lines_valid = int(root.attrib.get("lines-valid", "0"))
    branches_covered = int(root.attrib.get("branches-covered", "0"))
    branches_valid = int(root.attrib.get("branches-valid", "0"))

    layer_stats: dict[str, dict[str, int]] = defaultdict(lambda: {"lc": 0, "lv": 0, "bc": 0, "bv": 0})
    file_line_hits: dict[str, dict[int, int]] = defaultdict(dict)

    for pkg in root.findall(".//package"):
        pname = pkg.attrib.get("name", "")
        layer = None
        if pname.startswith("NorthStar.Domain."):
            layer = "Domain"
        elif pname.startswith("NorthStar.Application."):
            layer = "Application"
        elif pname.startswith("NorthStar.Api."):
            layer = "Api"
        elif pname.startswith("NorthStar.Infrastructure."):
            layer = "Infrastructure"
        elif pname.startswith("NorthStar.Persistence."):
            layer = "Persistence"

        pkg_lines: dict[tuple[str, int], int] = {}
        pkg_branches: dict[tuple[str, int], tuple[int, int]] = {}

        for cls in pkg.findall(".//class"):
            raw_file = cls.attrib.get("filename", "").replace("\\", "/")
            norm_file = normalize_repo_path(raw_file)
            for line in cls.findall(".//line"):
                num = int(line.attrib["number"])
                hits = int(line.attrib.get("hits", "0"))
                key = (norm_file, num)
                if hits > pkg_lines.get(key, -1):
                    pkg_lines[key] = hits
                if hits > file_line_hits[norm_file].get(num, -1):
                    file_line_hits[norm_file][num] = hits

                if line.attrib.get("branch") == "true":
                    m = BRANCH_RE.search(line.attrib.get("condition-coverage", ""))
                    if m:
                        bc, bt = int(m.group(1)), int(m.group(2))
                        prev_c, prev_t = pkg_branches.get(key, (0, 0))
                        pkg_branches[key] = (max(prev_c, bc), max(prev_t, bt))

        if layer is not None:
            layer_stats[layer]["lv"] += len(pkg_lines)
            layer_stats[layer]["lc"] += sum(1 for h in pkg_lines.values() if h > 0)
            layer_stats[layer]["bc"] += sum(c for c, _ in pkg_branches.values())
            layer_stats[layer]["bv"] += sum(t for _, t in pkg_branches.values())

    return {
        "line_pct": overall_line,
        "branch_pct": overall_branch,
        "lines_covered": lines_covered,
        "lines_valid": lines_valid,
        "branches_covered": branches_covered,
        "branches_valid": branches_valid,
        "layers": dict(layer_stats),
        "file_line_hits": dict(file_line_hits),
    }


def normalize_repo_path(path: str) -> str:
    p = path.replace("\\", "/")
    idx = p.find("src/")
    return p[idx:] if idx >= 0 else p.lstrip("/")


def compute_changed_code_coverage(diff_base: str, file_line_hits: dict[str, dict[int, int]]) -> tuple[int, int] | None:
    try:
        proc = subprocess.run(
            ["git", "diff", "--unified=0", f"{diff_base}...HEAD", "--", "src/**/*.cs"],
            capture_output=True,
            text=True,
            check=False,
        )
    except OSError:
        return None

    if proc.returncode != 0:
        return None

    changed_lines: dict[str, set[int]] = defaultdict(set)
    current_file: str | None = None
    for raw in proc.stdout.splitlines():
        if raw.startswith("+++ b/"):
            candidate = raw[6:].strip()
            current_file = None if "/Migrations/" in candidate else candidate
        elif current_file and raw.startswith("@@ "):
            m = HUNK_RE.match(raw)
            if m:
                start = int(m.group(1))
                count = int(m.group(2)) if m.group(2) is not None else 1
                for ln in range(start, start + count):
                    changed_lines[current_file].add(ln)

    covered = 0
    coverable = 0
    for file_path, lines in changed_lines.items():
        hits_map = file_line_hits.get(file_path)
        if not hits_map:
            continue
        for ln in lines:
            if ln in hits_map:
                coverable += 1
                if hits_map[ln] > 0:
                    covered += 1

    return (covered, coverable)


def pct(num: int, den: int) -> float:
    return (num * 100.0 / den) if den > 0 else 100.0


def main() -> int:
    parser = argparse.ArgumentParser(description="Enforce Cobertura coverage quality gates.")
    parser.add_argument("cobertura_xml", type=Path, help="Path to merged Cobertura.xml.")
    parser.add_argument("--min-line", type=float, default=75.0, help="Minimum overall line coverage %%.")
    parser.add_argument("--min-branch", type=float, default=55.0, help="Minimum overall branch coverage %%.")
    parser.add_argument("--min-domain-line", type=float, default=82.0, help="Minimum Domain layer line coverage %%.")
    parser.add_argument("--min-application-line", type=float, default=80.0, help="Minimum Application layer line coverage %%.")
    parser.add_argument("--diff-base", default=None, help="Optional git base ref for changed-code coverage reporting.")
    parser.add_argument("--min-changed-line", type=float, default=70.0, help="Target changed-code line coverage %%.")
    parser.add_argument("--enforce-changed", action="store_true", help="Fail if changed-code coverage is below --min-changed-line.")
    args = parser.parse_args()

    if not args.cobertura_xml.is_file():
        print(f"ERROR: Cobertura report not found at '{args.cobertura_xml}'.", file=sys.stderr)
        return 1

    data = parse_cobertura(args.cobertura_xml)
    domain = data["layers"].get("Domain", {"lc": 0, "lv": 0, "bc": 0, "bv": 0})
    app = data["layers"].get("Application", {"lc": 0, "lv": 0, "bc": 0, "bv": 0})

    domain_line_pct = pct(domain["lc"], domain["lv"])
    app_line_pct = pct(app["lc"], app["lv"])

    checks = [
        ("Overall Line Coverage", data["line_pct"], args.min_line, f"{data['lines_covered']}/{data['lines_valid']}"),
        ("Overall Branch Coverage", data["branch_pct"], args.min_branch, f"{data['branches_covered']}/{data['branches_valid']}"),
        ("Domain Layer Line Coverage", domain_line_pct, args.min_domain_line, f"{domain['lc']}/{domain['lv']}"),
        ("Application Layer Line Coverage", app_line_pct, args.min_application_line, f"{app['lc']}/{app['lv']}"),
    ]

    failures: list[str] = []
    md_lines = [
        "### Coverage Quality Gate",
        "",
        "| Metric | Measured | Ratio | Minimum Gate | Status |",
        "| :--- | ---: | ---: | ---: | :---: |",
    ]

    for label, measured, minimum, ratio in checks:
        passed = measured >= minimum
        status = "PASS" if passed else "FAIL"
        md_lines.append(f"| {label} | `{measured:.2f}%` | `{ratio}` | `>= {minimum:.2f}%` | **{status}** |")
        if not passed:
            failures.append(f"{label} {measured:.2f}% is below mandatory threshold {minimum:.2f}%.")

    if args.diff_base:
        changed = compute_changed_code_coverage(args.diff_base, data["file_line_hits"])
        if changed is not None:
            c_cov, c_tot = changed
            if c_tot > 0:
                c_pct = pct(c_cov, c_tot)
                c_ok = c_pct >= args.min_changed_line
                c_status = "PASS" if c_ok else ("FAIL" if args.enforce_changed else "WARN")
                md_lines.append(
                    f"| Changed-Code Line Coverage (`{args.diff_base}...HEAD`) | `{c_pct:.2f}%` | `{c_cov}/{c_tot}` | `>= {args.min_changed_line:.2f}%` | **{c_status}** |"
                )
                if args.enforce_changed and not c_ok:
                    failures.append(f"Changed-code line coverage {c_pct:.2f}% is below {args.min_changed_line:.2f}%.")
            else:
                md_lines.append(f"| Changed-Code Line Coverage (`{args.diff_base}...HEAD`) | `N/A` | `0/0` | `>= {args.min_changed_line:.2f}%` | **SKIP** |")

    md = "\n".join(md_lines) + "\n"
    print(md)

    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as fh:
            fh.write("\n" + md)

    if failures:
        for msg in failures:
            print(f"ERROR: {msg}", file=sys.stderr)
        return 1

    print("Coverage Quality Gate PASSED.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
