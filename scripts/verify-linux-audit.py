"""Validate the full Linux audit, including GUI runs inside the measured interval."""
import argparse
import datetime as dt
import json
from pathlib import Path
import re


def require(value, reason):
    if not value:
        raise ValueError(reason)


def verify(folder, platform, source):
    def read(name):
        return (folder / name).read_text(encoding="utf-8").strip()

    require(read("platform.txt") == platform and read("commit.txt") == source, "wrong target")
    require(re.fullmatch(r"[a-f0-9]{40}", source), "incomplete commit")
    require(re.fullmatch(r".+@sha256:[a-f0-9]{64}", read("image.txt")), "image digest")
    package = "sithi-1.0-fedora46-x86_64" if platform == "fedora46" else "SITHI-1.0-NixOS-x86_64"
    for artifact in ("SITHI-1.0-linux-x64", package):
        require(re.fullmatch(r"[a-f0-9]{64}  " + re.escape(artifact) + r"\.(rpm|tar\.gz)",
                             read(artifact + ".sha256")), "package digest")
    os_id = ".fc46." if platform == "fedora46" else "/nix/store/"
    require(os_id in read("environment.txt"), "wrong installation")
    require("SITHI OK" in read("installed.log"), "installed package smoke test")
    require(read("core.log").endswith("89/89 passed"), "engine checks")
    report = json.loads(read("soak.json"))
    require(report["Completed"] and report["RequestedSeconds"] == 7200 and report["DurationSeconds"] >= 7200, "partial audit")
    require(not report["FailureCount"] and not report["Failures"], "engine failure")
    require(report["Architecture"] == "X64" and report["Iterations"] > 0 and
            report["Guarded"] > 0 and report["Cancellations"] > 0, "scenario coverage")
    require(report["CoreSHA256"].lower() + "  Sinh.Core.dll" in read("installed.sha256"), "core mismatch")
    start = dt.datetime.fromisoformat(report["StartedAt"])
    end = dt.datetime.fromisoformat(report["UpdatedAt"])
    require(abs((end - start).total_seconds() - report["DurationSeconds"]) < 5, "inconsistent clocks")
    elapsed = iterations = 0
    for sample in report["Samples"]:
        require(0 < sample["ElapsedSeconds"] - elapsed < 90 and sample["Iterations"] > iterations and
                not sample["Failures"], "interrupted or failed sample")
        elapsed, iterations = sample["ElapsedSeconds"], sample["Iterations"]
    require(0 <= report["DurationSeconds"] - elapsed < 90, "missing final samples")
    require("failures=0 report=" in read("soak.log").splitlines()[-1], "incomplete process log")
    for offset in range(0, 7200, 900):
        when = dt.datetime.fromisoformat(read(f"ui-{offset}.start"))
        require(abs((when - start).total_seconds() - offset) < 20 and when < end, "GUI coverage")
    for name in ["desktop"] + [f"ui-{i}" for i in range(0, 7200, 900)]:
        log = read(name + ".log")
        require(log.endswith("Passed 39 Linux checks") and log.count("PASS ") == 39, name)
    return dict(platform=platform, source=source, desktop_suites=8,
                **{k: report[k] for k in ("StartedAt", "UpdatedAt", "DurationSeconds", "Iterations",
                                         "Cancellations", "Guarded", "FailureCount", "CoreSHA256")})


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("platform", choices=["fedora46", "nixos"])
    parser.add_argument("source")
    args = parser.parse_args()
    print(json.dumps(verify(args.folder, args.platform, args.source), indent=2))
