"""Verify paired measurements and compare cost per completed call, excluding setup."""
import argparse
from datetime import datetime
import json
from pathlib import Path
from statistics import median
import math

parser=argparse.ArgumentParser()
parser.add_argument("folder", type=Path)
parser.add_argument("--source", required=True)
parser.add_argument("--baseline", default="577ae68ddf34f7b1f40a20b7e4fa4bf9e88664d7")
parser.add_argument("--seconds", type=int, default=18000)
parser.add_argument("--span", type=int, default=15)
args=parser.parse_args()

def text(name):
    return (args.folder/name).read_text(encoding="utf-8-sig").strip()

def read(name):
    return json.loads(text(name))

def require(value, message):
    if not value:
        raise ValueError(message)

def stamp(s):
    return datetime.fromisoformat(s)

require(text("before.txt")==args.baseline and text("after.txt")==args.source,"Wrong source revisions")
summary=read("optimization.json")
passes=[json.loads(line) for line in text("passes.jsonl").splitlines()]
cycles=summary["cycles"]
require(summary["completed"] and cycles>0 and len(passes)==2*(cycles+1), "Incomplete pairs")
require(summary["wpf"]>=max(1,args.seconds//900), "Insufficient WPF coverage")
for n in range(1,summary["wpf"]+1):
    w=text(f"wpf-{n}.log")
    require(not text(f"wpf-{n}-errors.log") and sum(l.startswith("PASS ") for l in w.splitlines())>=33, f"WPF {n}")
    for needle in ["tray-only default", "PASS native USB", "PASS Skipped automatic pair", "PASS Failed automatic pair",
                   "PASS Deferred automatic pair", "PASS exclusive Windows file lock", "PASS MSS9LN", "PASS transfer preparation"]:
        require(needle in w,f"Missing {needle} in WPF {n}")
cases=["updates-identical","updates-sparse","mirror-sparse","two-way-identical","two-way-sparse","disk-real-save"]
metrics=["ms","cpu_ms","allocated_bytes"]
raw={case:{key:[] for key in metrics} for case in cases}
total=0
last=None
start=stamp(summary["start"])
end=stamp(summary["end"])
for i in range(-1,cycles):
    order=["before","after"] if i<0 or i%2==0 else ["after","before"]
    samples={}
    for j,build in enumerate(order):
        info=passes[2*(i+1)+j]
        require(info["build"]==build and info["cycle"]==i,"Wrong order")
        t0,t1=stamp(info["start"]),stamp(info["end"])
        if last is not None:
            require(0<=(t0-last).total_seconds()<300, "Overlap or interruption")
        last=t1
        data=read(f"cycle-{i}-{build}.json")
        require(data["cycle"]==i and [r["name"] for r in data["rows"]]==cases, "Unexpected cases")
        measured=sum(r["seconds"] for r in data["rows"])
        require(abs(measured-info["seconds"])<0.001 and measured<=(t1-t0).total_seconds()+0.1, "Clock mismatch")
        if i<0:
            require(t1<=start,"Warmup counted")
        else:
            require(start<=t0<t1<=end,"Invalid interval")
            total+=measured
        for r in data["rows"]:
            require(r["iterations"]>=1 and r["seconds"]>=(1 if i<0 else args.span) and r["cpuMs"]>=0 and r["bytes"]>0,
                    "Invalid sample")
        samples[build]=data["rows"]
    for a,b in zip(samples["before"], samples["after"]):
        for key in ["name","SourceBytes","DestinationBytes","DestinationChanged","expected"]:
            require(a[key]==b[key],f"Different plan: cycle {i}, {key}")
        if i<0: continue
        for metric,prop,scale in zip(metrics,["seconds","cpuMs","bytes"],[1000,1,1]):
            raw[a["name"]][metric].append([r[prop]*scale/r["iterations"] for r in (a,b)])
duration=(end-start).total_seconds()
require(total>=args.seconds and abs(total-summary["seconds"])<0.01 and abs(duration-summary["wall"])<5 and duration>=total, "Incomplete duration")
comparison={}
for name,values in raw.items():
    comparison[name]={}
    for metric,rows in values.items():
        first=median(x for x,y in rows)
        second=median(y for x,y in rows)
        require(first>0 and math.isfinite(first) and math.isfinite(second),"Invalid median")
        comparison[name][metric]=dict(before=first,after=second,paired_change_pct=median((y/x-1)*100 for x,y in rows if x>0))
print(json.dumps(dict(baseline=args.baseline,source=args.source,summary=summary,verified_seconds=total,results=comparison),indent=2))
