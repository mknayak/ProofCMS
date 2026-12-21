#!/usr/bin/env bash
# Fails when two tracked files differ only by letter case once the extension is dropped, e.g. ChangeSets.tsx and changeSets.ts.
# Linux tells them apart, but on Windows and macOS (case-insensitive) an import of "./ChangeSets" can load the wrong one, so a
# build that passes in CI breaks on a developer's machine.
set -euo pipefail
clashes=$(git ls-files | sed -E 's#\.[^./]+$##' | sort -u | tr '[:upper:]' '[:lower:]' | sort | uniq -d)
if [ -n "$clashes" ]; then
  echo "::error::These names differ only by letter case, which breaks builds on Windows and macOS. Rename one of each:"
  for c in $clashes; do git ls-files | grep -i -E "^${c}\.[^./]+$" | sed 's/^/  /'; done
  exit 1
fi
echo "No file names that differ only by case."
