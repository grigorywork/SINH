import argparse
import json
import statistics
import sys
from datetime import datetime
from pathlib import Path


def verify(folder, seconds, source):
    def read(name):
        return json.loads((folder / name).read_text(encoding="utf-8-sig"))

    report = read("soak.json")
    config = read("pressure-config.json")
    commit = (folder / "commit.txt").read_text(encoding="utf-8-sig").strip()
    if commit != source:
        raise ValueError(f"Unexpected application source: {commit}")
    start = datetime.fromisoformat(report["StartedAt"])
    finish = datetime.fromisoformat(report["UpdatedAt"])
    if report["RequestedSeconds"] != seconds or (finish - start).total_seconds() < seconds - 0.5:
        raise ValueError("The report timestamps do not cover the requested interval")
    samples = [
        json.loads(line)
        for line in (folder / "pressure.jsonl").read_text(encoding="utf-8-sig").splitlines()
    ]
    samples = [sample for sample in samples if sample["ElapsedSeconds"] <= seconds + 15]
    minimum_ui_checks = max(1, seconds // 900 - 1)
    wpf = read("wpf-audit.json")
    if not report["Completed"] or report["DurationSeconds"] < seconds or report["FailureCount"]:
        raise ValueError("The engine did not finish the required time without failures")
    if len(wpf) < minimum_ui_checks or any(item["ExitCode"] or item.get("TimedOut") for item in wpf):
        raise ValueError("The required WPF checks did not pass")
    if len(samples) < seconds // 15 or samples[0]["ElapsedSeconds"] > 20 or samples[-1]["ElapsedSeconds"] < seconds - 12:
        raise ValueError("The load was not measured throughout the run")

    processor = []
    disk = []
    for previous, current in zip(samples, samples[1:]):
        elapsed = current["ElapsedSeconds"] - previous["ElapsedSeconds"]
        if elapsed <= 0 or elapsed > 40:
            raise ValueError(f"Unexpected gap between pressure samples: {elapsed:.1f} seconds")
        processor.append((current["PressureCpuSeconds"] - previous["PressureCpuSeconds"]) / elapsed)
        disk.append((current["DiskWrittenBytes"] - previous["DiskWrittenBytes"]) / elapsed / 2**20)
    if not processor or statistics.median(processor) < config["CpuWorkers"] * 0.6:
        raise ValueError("Measured CPU pressure was below the minimum")
    if statistics.median(disk) < 8:
        raise ValueError("Measured write throughput was below 8 MiB/s")
    memory_mib = statistics.median(sample["PressureWorkingSetBytes"] for sample in samples) / 2**20
    if memory_mib < config["MemoryMiB"] * 0.75:
        raise ValueError("Measured resident memory pressure was below the minimum")

    comparisons = {}
    if seconds >= 7200:
        benchmarks = read("benchmarks.json")
        if len(benchmarks) < seconds // 3600 or any(item["ExitCode"] or item.get("TimedOut") for item in benchmarks):
            raise ValueError("The benchmark did not complete repeatedly under pressure")
        for name in ["benchmark-quiet"] + [item["Name"] for item in benchmarks]:
            measurements = read(f"{name}.json")["Measurements"]
            comparisons[name] = [
                row for row in measurements if row["Scenario"] in ("small-files", "large-streams", "mixed-documents")
            ]
    return {
        "commit": commit,
        "started_utc": start.isoformat(),
        "finished_utc": finish.isoformat(),
        "seconds": report["DurationSeconds"],
        "engine_scenarios": report["Iterations"],
        "pressure_samples": len(samples),
        "logical_cores": config["LogicalCores"],
        "median_pressure_cpu_cores": statistics.median(processor),
        "median_pressure_working_set_mib": memory_mib,
        "median_pressure_write_mib_s": statistics.median(disk),
        "pressure_total_written_gib": samples[-1]["DiskWrittenBytes"] / 2**30,
        "core_peak_working_set_mib": max(sample["CoreWorkingSetBytes"] or 0 for sample in samples) / 2**20,
        "wpf_passes": len(wpf),
        "benchmarks": comparisons,
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Check pressure telemetry and test results")
    parser.add_argument("folder", type=Path)
    parser.add_argument("--seconds", type=int, required=True)
    parser.add_argument("--source", required=True)
    args = parser.parse_args()
    try:
        print(json.dumps(verify(args.folder, args.seconds, args.source), indent=2))
    except (OSError, KeyError, TypeError, ValueError) as error:
        sys.exit(f"Unverified pressure audit: {error}")
