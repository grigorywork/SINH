#!/usr/bin/env bash
# Inject only the identical measurement harness into the reference test project.
set -euo pipefail
cd "$(dirname "$0")/../.."
base=726b69fd93e20364ba3f349495d2adfe16e017d9
out=$PWD/artifacts
mkdir -p "$out/report"
tmp=$(mktemp -d)
git worktree add --detach "$tmp" "$base"
trap 'git worktree remove --force "$tmp"' EXIT
cp tests/Sinh.LinuxChecks/GroupMeasure.cs "$tmp/tests/Sinh.LinuxChecks/"
sed -i 's/public static int Main()/public static int Main(string[] args)/; /if (!OperatingSystem.IsLinux()) return 1;/a\        if (args is ["--measure-group", var folder, var span]) return GroupMeasure.Run(folder, int.Parse(span));' "$tmp/tests/Sinh.LinuxChecks/Program.cs"
git -C "$tmp" diff --exit-code -- src
git -C "$tmp" rev-parse HEAD >"$out/report/baseline.txt"
(
    cd "$tmp"
    dotnet restore tests/Sinh.LinuxChecks --locked-mode
    dotnet publish tests/Sinh.LinuxChecks -c Release -r linux-x64 --no-restore --self-contained true -p:DebugType=None -o "$out/checks/baseline"
)
(cd "$out/checks/baseline" && sha256sum SITHI.dll >"$out/report/baseline.sha256")
