#!/usr/bin/env python3
"""Fails CI when Semgrep reports an ERROR-severity finding (Diagnóstico 8).

Usage: semgrep-gate.py semgrep.json

WARNING, MEDIUM and lower findings are printed for review and kept in the SARIF artifact, but do not fail the build.
A Semgrep run error (rules that could not be fetched, a crash) also fails, so the gate never passes silently.
"""
import json
import sys
from collections import Counter

# Classic Semgrep severity ERROR; newer rules report the same level as HIGH or CRITICAL.
BLOCKING = {"ERROR", "HIGH", "CRITICAL"}


def main(path: str) -> int:
    with open(path, encoding="utf-8") as fh:
        report = json.load(fh)

    results = report.get("results", [])
    by_severity = Counter(r.get("extra", {}).get("severity", "UNKNOWN") for r in results)
    print("Semgrep findings by severity:", dict(by_severity) or "none")

    for r in results:
        extra = r.get("extra", {})
        severity = extra.get("severity", "UNKNOWN")
        level = "error" if severity in BLOCKING else "warning"
        line = r.get("start", {}).get("line", 1)
        message = " ".join(extra.get("message", "").split())
        # GitHub annotation, visible in the job summary and on the PR diff.
        print(f"::{level} file={r.get('path')},line={line},title={r.get('check_id')}::{message}")

    fatal = [e for e in report.get("errors", []) if e.get("level") == "error"]
    for e in fatal:
        print(f"::error title=semgrep::{e.get('type')}: {e.get('message', '')[:300]}")

    blocking = sum(by_severity.get(s, 0) for s in BLOCKING)
    if blocking or fatal:
        print(f"Semgrep gate failed: {blocking} ERROR findings, {len(fatal)} run errors.")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "semgrep.json"))
