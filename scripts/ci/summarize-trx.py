#!/usr/bin/env python3
"""Parse xUnit/VSTest TRX files, emit a GitHub Actions Job Summary, and guard against silent skips."""

from __future__ import annotations

import argparse
import os
import sys
import xml.etree.ElementTree as ET
from datetime import datetime
from pathlib import Path

NS = {"trx": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def parse_iso_duration_seconds(start_s: str | None, finish_s: str | None) -> float:
    if not start_s or not finish_s:
        return 0.0
    try:
        start = datetime.fromisoformat(start_s.replace("Z", "+00:00"))
        finish = datetime.fromisoformat(finish_s.replace("Z", "+00:00"))
        return max(0.0, (finish - start).total_seconds())
    except ValueError:
        return 0.0


def parse_trx(path: Path) -> dict:
    tree = ET.parse(path)
    root = tree.getroot()

    counters = root.find(".//trx:ResultSummary/trx:Counters", NS)
    total = int(counters.attrib.get("total", "0")) if counters is not None else 0
    executed = int(counters.attrib.get("executed", "0")) if counters is not None else 0
    passed = int(counters.attrib.get("passed", "0")) if counters is not None else 0
    failed = int(counters.attrib.get("failed", "0")) if counters is not None else 0
    error = int(counters.attrib.get("error", "0")) if counters is not None else 0
    timeout = int(counters.attrib.get("timeout", "0")) if counters is not None else 0
    aborted = int(counters.attrib.get("aborted", "0")) if counters is not None else 0
    not_executed = int(counters.attrib.get("notExecuted", "0")) if counters is not None else 0
    skipped = max(not_executed, total - executed)

    times = root.find("trx:Times", NS)
    duration_sec = parse_iso_duration_seconds(
        times.attrib.get("start") if times is not None else None,
        times.attrib.get("finish") if times is not None else None,
    )

    failures: list[tuple[str, str]] = []
    skipped_tests: list[str] = []
    for result in root.findall(".//trx:UnitTestResult", NS):
        outcome = result.attrib.get("outcome", "")
        test_name = result.attrib.get("testName", "unknown")
        if outcome in ("Failed", "Error", "Timeout", "Aborted"):
            msg_el = result.find(".//trx:ErrorInfo/trx:Message", NS)
            msg = (msg_el.text or "").strip().splitlines()[0] if msg_el is not None and msg_el.text else outcome
            failures.append((test_name, msg[:200]))
        elif outcome == "NotExecuted":
            skipped_tests.append(test_name)

    return {
        "project": path.stem,
        "total": total,
        "executed": executed,
        "passed": passed,
        "failed": failed + error + timeout + aborted,
        "skipped": skipped,
        "duration": duration_sec,
        "failures": failures,
        "skipped_tests": skipped_tests,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Summarize TRX test results for CI.")
    parser.add_argument("results_dir", type=Path, help="Directory containing *.trx files.")
    parser.add_argument("--title", default="Test Results", help="Markdown section title.")
    parser.add_argument(
        "--fail-on-skipped",
        action="store_true",
        help="Exit non-zero if any test was skipped (prevents silent skips in mandatory jobs).",
    )
    parser.add_argument(
        "--min-executed",
        type=int,
        default=1,
        help="Minimum number of executed tests required (default: 1).",
    )
    args = parser.parse_args()

    trx_files = sorted(args.results_dir.rglob("*.trx"))
    if not trx_files:
        print(f"ERROR: No .trx files found under {args.results_dir}", file=sys.stderr)
        return 1

    rows = [parse_trx(f) for f in trx_files]
    sum_total = sum(r["total"] for r in rows)
    sum_executed = sum(r["executed"] for r in rows)
    sum_passed = sum(r["passed"] for r in rows)
    sum_failed = sum(r["failed"] for r in rows)
    sum_skipped = sum(r["skipped"] for r in rows)
    sum_duration = sum(r["duration"] for r in rows)

    lines = [
        f"## {args.title}",
        "",
        "| Project | Discovered | Executed | Passed | Failed | Skipped | Duration (s) |",
        "| :--- | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    for r in rows:
        status_icon = "✅" if r["failed"] == 0 and r["skipped"] == 0 else ("❌" if r["failed"] > 0 else "⚠️")
        lines.append(
            f"| {status_icon} `{r['project']}` | {r['total']} | {r['executed']} | "
            f"{r['passed']} | {r['failed']} | {r['skipped']} | {r['duration']:.2f} |"
        )
    lines.append(
        f"| **Total** | **{sum_total}** | **{sum_executed}** | **{sum_passed}** | "
        f"**{sum_failed}** | **{sum_skipped}** | **{sum_duration:.2f}** |"
    )

    all_failures = [(r["project"], name, msg) for r in rows for name, msg in r["failures"]]
    if all_failures:
        lines.extend(["", "### Failed Tests", ""])
        for proj, name, msg in all_failures[:50]:
            lines.append(f"- **`{proj}`** `{name}`: {msg}")

    all_skipped = [(r["project"], name) for r in rows for name in r["skipped_tests"]]
    if all_skipped:
        lines.extend(["", "### Skipped Tests", ""])
        for proj, name in all_skipped[:50]:
            lines.append(f"- **`{proj}`** `{name}`")

    markdown = "\n".join(lines) + "\n"
    print(markdown)

    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as fh:
            fh.write(markdown + "\n")

    if sum_failed > 0:
        print(f"ERROR: {sum_failed} test(s) failed.", file=sys.stderr)
        return 1
    if sum_executed < args.min_executed:
        print(f"ERROR: Only {sum_executed} test(s) executed (minimum required: {args.min_executed}).", file=sys.stderr)
        return 1
    if args.fail_on_skipped and sum_skipped > 0:
        print(f"ERROR: {sum_skipped} mandatory test(s) were skipped unexpectedly.", file=sys.stderr)
        return 1

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
