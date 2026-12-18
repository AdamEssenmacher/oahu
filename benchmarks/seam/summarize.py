#!/usr/bin/env python3
"""Summarizes one run of the seam benchmark.

Usage: summarize.py RESULT [RESULT...]
       summarize.py --across RESULT RESULT [RESULT...]

RESULT is a run's result file: lines of comma-separated fields, each optionally after any text that ends with
"SEAMBENCH ", as a device's log gives them. It prints a Markdown summary of each file: what ran, and for each case and
transport the time of one call, with the time of one read of what arrived where the case measures it. A read is of
every character: on iOS once as UTF-8 and once as UTF-16, on Android once.

Where a run made the cases twice, the table is the second pass, and another gives the first beside it. Where a run
timed the parts of an Oahu call apart, a second table gives each part's time and its share of the whole
call, and the crossing as what the whole call takes beyond the parts. Where a run counted memory, a last table gives
what each case's calls allocated and what the collectors did.

With --across the files are runs of one build on one device, and it prints one summary of them all: for each time the
median of the runs' own medians with the lowest and the highest beside it, and for each memory figure the median of
the runs' figures.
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
            elif not line.startswith(("info,", "sample,", "gc,", "check,", "fail,", "memory,")):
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


def size(count):
    if abs(count) >= 1_048_576:
        return f"{count / 1_048_576:.1f} MB"
    if abs(count) >= 1024:
        return f"{count / 1024:.1f} KB"
    return f"{count:.0f} B"


def parse_memory(path):
    """A run's memory figures: for each case and transport, in the run's order, each figure by its name."""
    figures = {}
    for fields in lines(path):
        if fields[0] == "memory":
            figures.setdefault((fields[1], fields[2]), {})[fields[3]] = int(fields[4])
    return figures


# A memory figure the tables give that is one reading of a run less another of the same run.
DELTAS = {
    "nativeHeapGrowth": ("nativeHeapPeakBytes", "nativeHeapBeforeBytes"),
    "javaHeapGrowth": ("javaHeapPeakBytes", "javaHeapBeforeBytes"),
    "footprintGrowth": ("footprintPeakBytes", "footprintBeforeBytes"),
    "footprintKept": ("footprintSettledBytes", "footprintBeforeBytes"),
    "mallocGrowth": ("mallocPeakBytes", "mallocBeforeBytes"),
}
# One that is a reading of a run over that run's calls.
RATES = {
    "takenEach": "takenNs",
    "csAllocatedEach": "csAllocatedBytes",
    "artAllocatedEach": "artAllocatedBytes",
}


def derive(block):
    """A block's figures with those the tables give that take two of its readings, each worked out within its run."""
    derived = dict(block)
    for name, (reading, baseline) in DELTAS.items():
        if reading in block and baseline in block:
            derived[name] = block[reading] - block[baseline]
    for name, reading in RATES.items():
        if reading in block and block.get("calls"):
            derived[name] = block[reading] / block["calls"]
    return derived


def memory(runs):
    """Prints what each case's calls cost in memory, each figure the median of the runs'.

    A figure that takes two readings, such as a heap's growth over its start, is worked out within each run first:
    the median of the runs' growths, not the growth between two medians, which may come from different runs.
    """
    if not runs or not runs[0]:
        return
    runs = [{key: derive(block) for key, block in run.items()} for run in runs]

    def figure(key, name):
        values = [run[key][name] for run in runs if name in run.get(key, {})]
        return statistics.median(values) if values else None

    android = any("grefsPeak" in block for block in runs[0].values())
    print("What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand")
    print("between them; both sides were collected before it, and again after it, which the last column times.\n")
    if android:
        heads = ["C# allocated, a call", "C# collections", "C# paused", "Java allocated, a call", "ART collections",
                 "ART collecting", "Global references: before, highest, after collecting", "Native heap, highest over start",
                 "Java heap, highest over start"]
    else:
        heads = ["C# allocated, a call", "C# collections", "C# paused", "Footprint, highest over start",
                 "Footprint after collecting, over start", "Malloc in use, highest over start"]
    print(f"| Case | Transport | Calls | Time, a call | {' | '.join(heads)} | Collecting after |")
    print(f"| --- | --- | ---: | ---: | {' | '.join('---:' for _ in heads)} | ---: |")
    for key in runs[0]:
        get = lambda name: figure(key, name)
        collections = f"{get('csCollections'):g}, of which {get('csGeneration1'):g} of generation 1 and {get('csGeneration2'):g} of 2" \
            if get("csGeneration1") else f"{get('csCollections'):g}"
        cells = [size(get("csAllocatedEach")), collections, duration(get("csPausedNs"))]
        if android:
            blocking = get("artBlockingCollections")
            cells += [
                size(get("artAllocatedEach")),
                f"{get('artCollections'):g}" + (f", {blocking:g} blocking" if blocking else ""),
                f"{get('artCollectingMs'):g} ms",
                f"{get('grefsBefore'):g}, {get('grefsPeak'):g}, {get('grefsSettled'):g}",
                size(get("nativeHeapGrowth")),
                size(get("javaHeapGrowth")),
            ]
        else:
            cells += [size(get("footprintGrowth")), size(get("footprintKept")), size(get("mallocGrowth"))]
        print(f"| {key[0]} | {key[1]} | {get('calls'):g} | {duration(get('takenEach'))} | {' | '.join(cells)} | {duration(get('settleNs'))} |")
    print()


def across(paths):
    """Prints one summary of several runs of one build on one device."""
    runs = []
    for path in paths:
        info, samples, order, failures = {}, {}, [], []
        for fields in lines(path):
            if fields[0] == "info":
                info[fields[1]] = ",".join(fields[2:])
            elif fields[0] == "sample":
                key = (fields[1], fields[2])
                if key not in samples:
                    samples[key] = ([], [], [])
                    order.append(key)
                for index in range(3):
                    samples[key][index].append(int(fields[6 + index]) / int(fields[5]))
            elif fields[0] == "fail":
                failures.append(",".join(fields[1:]))
        runs.append((info, samples, order, failures))
    info, _, order, _ = runs[0]
    print(f"## {info.get('device', paths[0])}, {len(runs)} runs\n")
    for name in ("platform", "runtime", "dynamicCodeCompiled", "driver", "mainThreadCpu"):
        if name in info:
            print(f"- {name}: {info[name]}")
    for path, (_, _, _, failures) in zip(paths, runs):
        for failure in failures:
            print(f"- FAILED in {path}: {failure}")
    print()

    def medians(key, index):
        return [statistics.median(samples[key][index]) for _, samples, _, _ in runs if key in samples and any(samples[key][index])]

    def spread(values):
        return f"{duration(statistics.median(values))} ({duration(min(values))} to {duration(max(values))})" if values else ""

    swift = info.get("driver") == "swift"
    reads = ["Read as UTF-8", "Read as UTF-16"] if swift else ["Read"]
    print("Each time is the median of the runs' medians, with the lowest and the highest run beside it.\n")
    print(f"| Case | Transport | A call | Against Oahu | {' | '.join(reads)} |")
    print(f"| --- | --- | ---: | ---: | {' | '.join('---:' for _ in reads)} |")
    baseline = {}
    for key in order:
        case, transport = key
        if transport.startswith((SPLIT, FIRST)):
            continue
        delivered = medians(key, 0)
        if transport == "oahu":
            baseline[case] = statistics.median(delivered)
        ratio = f"{statistics.median(delivered) / baseline[case]:.2f}×" if baseline.get(case) else ""
        cells = [spread(medians(key, index)) for index in ((1, 2) if swift else (1,))]
        print(f"| {case} | {transport} | {spread(delivered)} | {ratio} | {' | '.join(cells)} |")
    print()

    cases = [case for case, transport in order if transport == SPLIT + "whole"]
    if cases:
        print("Where an Oahu call's time goes, the same way.\n")
        print(f"| Case | Whole call | {' | '.join(title for _, title in PARTS)} | Crossing, by subtraction |")
        print(f"| --- | ---: | {' | '.join('---:' for _ in PARTS)} | ---: |")
        for case in cases:
            whole = medians((case, SPLIT + "whole"), 0)
            rest = list(whole)
            cells = []
            for name, _ in PARTS:
                taken = medians((case, SPLIT + name), 0)
                if len(taken) != len(whole):
                    cells.append("")
                    continue
                rest = [left - part for left, part in zip(rest, taken)]
                cells.append(spread(taken))
            print(f"| {case} | {spread(whole)} | {' | '.join(cells)} | {spread(rest)} |")
        print()
    memory([parse_memory(path) for path in paths])
    return all(samples and not failures for _, samples, _, failures in runs)


def summarize(path):
    info, samples, collections, checks, failures, order, split_checks, status_checks = {}, {}, {}, [], [], [], [], []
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
        elif kind == "check" and fields[1] == "status-changes":
            status_checks.append(",".join(fields[2:]))
        elif kind == "check":
            checks.append(fields[1])
        elif kind == "fail":
            failures.append(",".join(fields[1:]))

    print(f"## {info.get('device', path)}\n")
    for name in ("platform", "runtime", "mono", "dynamicCodeSupported", "dynamicCodeCompiled", "nativeAot", "driver", "processors", "mainThreadCpu"):
        if name in info:
            print(f"- {name}: {info[name]}")
    print(f"- checked, both models holding the same values after: {', '.join(checks) or 'nothing'}")
    for check in status_checks:
        print(f"- checked before the record was timed: {check}")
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
    memory([parse_memory(path)])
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
    if len(sys.argv) < 2 or sys.argv[1] == "--across" and len(sys.argv) < 4:
        sys.exit(__doc__)
    if sys.argv[1] == "--across":
        sys.exit(0 if across(sys.argv[2:]) else 1)
    sys.exit(0 if all([summarize(path) for path in sys.argv[1:]]) else 1)
