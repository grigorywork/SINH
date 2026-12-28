"""Check 80 same-host AB/BA pairs. Count only the six measured intervals in each pair."""
import argparse
import datetime as dt
import json
from pathlib import Path
import re
from statistics import median

BASE = "726b69fd93e20364ba3f349495d2adfe16e017d9"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def verify(folder, platform, source):
    def read(file):
        return (folder / file).read_text(encoding="utf-8").strip()

    require(read("platform.txt") == platform and read("commit.txt") == source and
            read("baseline.txt") == BASE and source != BASE, "source/platform")
    package = "sithi-1.0-fedora46-x86_64" if platform == "fedora46" else "SITHI-1.0-NixOS-x86_64"
    for artifact in ("SITHI-1.0-linux-x64", package):
        require(re.fullmatch(r"[a-f0-9]{64}  " + re.escape(artifact) + r"\.(rpm|tar\.gz)",
                             read(artifact + ".sha256")), "package digest")
    require((".fc46." if platform == "fedora46" else "/nix/store/") in read("environment.txt"), "installation")
    require("SITHI OK" in read("installed.log") and read("core.log").endswith("89/89 passed"), "preflight")
    for log in ["desktop.log"] + [f"desktop-{i}.log" for i in range(0, 80, 10)]:
        text = read(log)
        require(text.count("PASS ") == 39 and "About shows SITHI 1.0" in text and
                text.endswith("Passed 39 Linux checks"), log)
    sizes = [1, 12, 32]
    arms = ["before", "after"]
    versions = {"before": "0.7.0-preview.5+" + BASE, "after": "1.0+" + source}
    files = {"before": "baseline.sha256", "after": "installed.sha256"}
    values = {size: {arm: [] for arm in arms} for size in sizes}
    start = dt.datetime.fromisoformat(read("begin.txt"))
    end = dt.datetime.fromisoformat(read("end.txt"))
    previous = start
    measured = 0
    expected = {}
    for i in range(80):
        for arm in (arms if i % 2 == 0 else arms[::-1]):
            name = f"{i}-{arm}.json"
            result = json.loads(read(name))
            require(result["build"] == versions[arm], name + " version")
            require(result["hash"].lower() + "  SITHI.dll" in read(files[arm]).splitlines(), name + " DLL")
            require([r["size"] for r in result["rows"]] == sizes, name + " workloads")
            for r in result["rows"]:
                size, seconds = r["size"], r["elapsed"]
                utc = dt.datetime.fromisoformat(r["utc"])
                require(-0.15 < (utc-previous).total_seconds() < 60, name + " timing/order")
                require(15 <= seconds < 60 and r["iteration"] > 0 and r["bytes"] > 0 and r["cpuSeconds"] > 0,
                        name + " missing samples")
                require(expected.setdefault(size, r["fingerprint"]) == r["fingerprint"], name + " profile diff")
                measured += seconds
                previous = utc + dt.timedelta(seconds=seconds)
                values[size][arm].append(r)
    require(measured >= 7200 and (end-start).total_seconds() + 1 >= measured and
            -1 <= (end-previous).total_seconds() < 60, "incomplete measurement")

    def summarize(rows):
        return dict(calls=sum(r["iteration"] for r in rows),
                    allocated_bytes=median(r["bytes"]/r["iteration"] for r in rows),
                    cpu_ms=median(1000*r["cpuSeconds"]/r["iteration"] for r in rows),
                    wall_ms=median(1000*r["elapsed"]/r["iteration"] for r in rows))

    return dict(platform=platform, source=source, baseline=BASE, pairs=80, ui_suites=8,
                start=start.isoformat(), end=end.isoformat(), measured_seconds=measured,
                per_call={s: {k: summarize(v) for k, v in values[s].items()} for s in sizes})


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("platform", choices=["fedora46", "nixos"])
    parser.add_argument("source")
    args = parser.parse_args()
    print(json.dumps(verify(args.folder, args.platform, args.source), indent=2))
