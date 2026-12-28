#!/usr/bin/env bash
# Host-side build. The installed binaries are compared with the assemblies used by both test suites.
set -euo pipefail
cd "$(dirname "$0")/../.."
dotnet restore tests/Sinh.LinuxChecks --locked-mode
dotnet build tests/Sinh.LinuxChecks --no-restore -c Release -warnaserror
bash scripts/publish-linux.sh
dotnet publish tests/Sinh.Checks -c Release -r linux-x64 --self-contained true -p:DebugType=None -o artifacts/checks/Sinh.Checks
dotnet publish tests/Sinh.LinuxChecks -c Release -r linux-x64 --self-contained true --no-restore -p:DebugType=None -o artifacts/checks/Sinh.LinuxChecks
mkdir -p artifacts/report
git rev-parse HEAD >artifacts/report/commit.txt
cp artifacts/SITHI-1.0-linux-x64.sha256 artifacts/report/
