#!/usr/bin/env python3
"""Summarizes one run of the seam benchmark.

Usage: summarize.py RESULT [RESULT...]

RESULT is a run's result file: lines of comma-separated fields, each optionally after any text that ends with
"SEAMBENCH ", as a device's log gives them. It prints a Markdown summary of each file: what ran, and for each case and
transport the time of one call, with the time of one read of what arrived where the case measures it. A read is of
every character: on iOS once as UTF-8 and once as UTF-16, on Android once.

Where a run made the cases twice, the table is the second pass, and another gives the first beside it. Where a run
timed the parts of an Oahu call apart, a second table gives each part's time and its share of the whole
call, and the crossing as what the whole call takes beyond the parts.
"""
import statistics
import sys

PREFIX = "SEAMBENCH "
SPLIT = "split-"
FIRST = "first-"
PARTS = (
    ("call", "Kotlin: encode and call"),
    ("csharp", "C#: run and encode"),
    ("receive", "Kotlin: decode and apply"),
)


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
    if abs(nanoseconds) >= 1_000_000:
        return f"{nanoseconds / 1_000_000:.2f} ms"
    if abs(nanoseconds) >= 1_000:
        return f"{nanoseconds / 1_000:.2f} µs"
    return f"{nanoseconds:.0f} ns"


def summarize(path):
    info, samples, collections, checks, failures, order, split_checks = {}, {}, {}, [], [], [], []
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
        elif kind == "check" and fields[1] == "split":
            split_checks.append(",".join(fields[2:]))
        elif kind == "check":
            checks.append(fields[1])
        elif kind == "fail":
            failures.append(",".join(fields[1:]))

    print(f"## {info.get('device', path)}\n")
    for name in ("platform", "runtime", "mono", "dynamicCodeSupported", "dynamicCodeCompiled", "nativeAot", "driver", "processors", "mainThreadCpu"):
        if name in info:
            print(f"- {name}: {info[name]}")
    print(f"- checked, both models holding the same values after: {', '.join(checks) or 'nothing'}")
    for check in split_checks:
        print(f"- checked in the split: {check}")
    for failure in failures:
        print(f"- FAILED: {failure}")
    print()
    swift = info.get("driver") == "swift"
    reads = ["Read as UTF-8", "Read as UTF-16"] if swift else ["Read"]
    print(f"| Case | Transport | Median | 95th | Mean | Against Oahu | {' | '.join(reads)} | Collections | Samples |")
    print(f"| --- | --- | ---: | ---: | ---: | ---: | {' | '.join('---:' for _ in reads)} | ---: | ---: |")
    baseline = {}
    for case, transport in order:
        if transport.startswith((SPLIT, FIRST)):
            continue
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
    first(samples, order)
    split(samples, order)
    return not failures and bool(samples)


def first(samples, order):
    """Prints the first pass beside the second, for a run that made the cases twice."""
    pairs = [(case, transport) for case, transport in order if (case, FIRST + transport) in samples]
    if not pairs:
        return
    print("The cases ran twice, and the table above is the second pass. The first, beside it:\n")
    print("| Case | Transport | First pass | Second pass | First against second |")
    print("| --- | --- | ---: | ---: | ---: |")
    for case, transport in pairs:
        before = statistics.median(samples[(case, FIRST + transport)][0])
        after = statistics.median(samples[(case, transport)][0])
        print(f"| {case} | {transport} | {duration(before)} | {duration(after)} | {before / after:.2f}× |")
    print()


def split(samples, order):
    """Prints where an Oahu call's time goes, for a run that timed its parts apart."""
    cases = [case for case, transport in order if transport == SPLIT + "whole"]
    if not cases:
        return
    print("Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call")
    print("takes beyond them.\n")
    print(f"| Case | Whole call | {' | '.join(title for _, title in PARTS)} | Crossing, by subtraction |")
    print(f"| --- | ---: | {' | '.join('---:' for _ in PARTS)} | ---: |")
    for case in cases:
        whole = statistics.median(samples[(case, SPLIT + "whole")][0])
        rest = whole
        cells = []
        for name, _ in PARTS:
            taken = samples.get((case, SPLIT + name))
            if taken is None:
                cells.append("")
                continue
            median = statistics.median(taken[0])
            rest -= median
            cells.append(f"{duration(median)} ({median / whole:.0%})")
        print(f"| {case} | {duration(whole)} | {' | '.join(cells)} | {duration(rest)} ({rest / whole:.0%}) |")
    print()


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    sys.exit(0 if all([summarize(path) for path in sys.argv[1:]]) else 1)
