import argparse
import json
import math
from datetime import datetime
from pathlib import PurePosixPath
from zipfile import BadZipFile, ZipFile


def read_member(archive, name, *, optional=False):
    matches = [
        item for item in archive.namelist()
        if PurePosixPath(item).name == name and not item.endswith("/")
    ]
    if not matches and optional:
        return None
    if len(matches) != 1:
        raise ValueError(f"Expected one {name} in the artifact, found {len(matches)}")
    return archive.read(matches[0]).decode("utf-8-sig")


def read_timestamp(value):
    timestamp = datetime.fromisoformat(value)
    if timestamp.tzinfo is None:
        raise ValueError("The audit timestamp has no UTC offset")
    return timestamp


def verify(path, report_name, expected_source, requested_seconds):
    with ZipFile(path) as archive:
        source = read_member(archive, "commit.txt").strip()
        report = json.loads(read_member(archive, report_name))
        wpf_payload = read_member(archive, "wpf-audit.json", optional=True)
    if source.lower() != expected_source.lower():
        raise ValueError(f"Unexpected source: {source}")
    if report["Completed"] is not True:
        raise ValueError("The run has not completed")
    if report["RequestedSeconds"] != requested_seconds:
        raise ValueError("The report has a different requested interval")
    duration = report["DurationSeconds"]
    if not math.isfinite(duration) or duration < requested_seconds:
        raise ValueError(f"The measured duration is insufficient: {duration}")
    start = read_timestamp(report["StartedAt"])
    finish = read_timestamp(report["UpdatedAt"])
    if finish <= start:
        raise ValueError("The reported finish does not follow the start")
    if report["Iterations"] <= 0:
        raise ValueError("The report contains no exercised cases")

    wpf = json.loads(wpf_payload) if wpf_payload is not None else []
    return {
        "commit": source,
        "started_utc": start.isoformat(),
        "finished_utc": finish.isoformat(),
        "measured_seconds": duration,
        "wall_seconds": (finish - start).total_seconds(),
        "os": report["OS"],
        "architecture": report["Architecture"],
        "scenarios": report["Iterations"],
        "cancellations": report["Cancellations"],
        "guarded": report["Guarded"],
        "engine_failures": report["FailureCount"],
        "failure_examples": report["Failures"],
        "wpf_repeat_passes": sum(item["ExitCode"] == 0 for item in wpf),
        "wpf_repeat_failures": [item for item in wpf if item["ExitCode"] != 0],
        "wpf_repeat_report_present": wpf_payload is not None,
    }


def main():
    parser = argparse.ArgumentParser(description="Verify a completed SITHI audit artifact")
    parser.add_argument("archive")
    parser.add_argument("--source", required=True, help="Full expected Git commit SHA")
    parser.add_argument("--seconds", type=int, default=18000)
    parser.add_argument("--report", default="audit.json")
    args = parser.parse_args()
    try:
        result = verify(args.archive, args.report, args.source, args.seconds)
    except (BadZipFile, OSError, KeyError, TypeError, ValueError) as error:
        parser.exit(1, f"Unverified audit artifact: {error}\n")
    print(json.dumps(result, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
