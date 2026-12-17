#!/usr/bin/env python3
"""Summarizes one run of the seam benchmark.

Usage: summarize.py RESULT [RESULT...]

RESULT is a run's result file: lines of comma-separated fields, each optionally after any text that ends with
"SEAMBENCH ", as a device's log gives them. It prints a Markdown summary of each file: what ran, and for each case and
transport the time of one call, with the time of one read of what arrived where the case measures it. A read is of
every character: on iOS once as UTF-8 and once as UTF-16, on Android once.
"""
import statistics
import sys

PREFIX = "SEAMBENCH "


def lines(path):
    with open(path, encoding="utf-8", errors="replace") as file:
        for line in file:
            line = line.rstrip("\n")
            if PREFIX in line:
                line = line.split(PREFIX, 1)[1]
            elif not line.startswith(("info,", "sample,", "gc,", "check,", "fail,")):
                continue
            yield line.split(",")


def percentile(values, fraction):
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, int(fraction * len(ordered)))]


def duration(nanoseconds):
    if nanoseconds >= 1_000_000:
        return f"{nanoseconds / 1_000_000:.2f} ms"
    if nanoseconds >= 1_000:
        return f"{nanoseconds / 1_000:.2f} µs"
    return f"{nanoseconds:.0f} ns"


def summarize(path):
    info, samples, collections, checks, failures, order = {}, {}, {}, [], [], []
    for fields in lines(path):
        kind = fields[0]
        if kind == "info":
            info[fields[1]] = ",".join(fields[2:])
        elif kind == "sample":
            key = (fields[1], fields[2])
            if key not in samples:
                samples[key] = ([], [], [])
                order.append(key)
            batch = int(fields[5])
            for index in range(3):
                samples[key][index].append(int(fields[6 + index]) / batch)
        elif kind == "gc":
            collections[(fields[1], fields[2])] = int(fields[3])
        elif kind == "check":
            checks.append(fields[1])
        elif kind == "fail":
            failures.append(",".join(fields[1:]))

    print(f"## {info.get('device', path)}\n")
    for name in ("platform", "runtime", "mono", "dynamicCodeSupported", "dynamicCodeCompiled", "nativeAot", "driver", "processors"):
        if name in info:
            print(f"- {name}: {info[name]}")
    print(f"- checked, both models holding the same values after: {', '.join(checks) or 'nothing'}")
    for failure in failures:
        print(f"- FAILED: {failure}")
    print()
    swift = info.get("driver") == "swift"
    reads = ["Read as UTF-8", "Read as UTF-16"] if swift else ["Read"]
    print(f"| Case | Transport | Median | 95th | Mean | Against Oahu | {' | '.join(reads)} | Collections | Samples |")
    print(f"| --- | --- | ---: | ---: | ---: | ---: | {' | '.join('---:' for _ in reads)} | ---: | ---: |")
    baseline = {}
    for case, transport in order:
        delivered, read, read16 = samples[(case, transport)]
        median = statistics.median(delivered)
        if transport == "oahu":
            baseline[case] = median
        ratio = f"{median / baseline[case]:.2f}×" if baseline.get(case) else ""
        cells = [duration(statistics.median(values)) if any(values) else "" for values in ([read, read16] if swift else [read])]
        print(
            f"| {case} | {transport} | {duration(median)} | {duration(percentile(delivered, 0.95))} | "
            f"{duration(statistics.fmean(delivered))} | {ratio} | {' | '.join(cells)} | "
            f"{collections.get((case, transport), '')} | {len(delivered)} |")
    print()
    return not failures and bool(samples)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    sys.exit(0 if all([summarize(path) for path in sys.argv[1:]]) else 1)
