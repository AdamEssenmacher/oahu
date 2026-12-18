## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: False
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document, memory

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 743 ns | 1.06 µs | 884 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 77 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.88 µs | 2.02 µs | 1.89 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.60 µs | 1.63 µs | 1.61 µs | 0.85× |  |  | 0 | 200 |
| status | oahu | 2.19 µs | 2.21 µs | 2.19 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.33 µs | 7.58 µs | 7.35 µs | 3.35× |  |  | 0 | 200 |
| status | peered-call | 1.93 µs | 1.96 µs | 1.94 µs | 0.88× |  |  | 0 | 200 |
| rows | oahu | 1.55 ms | 1.57 ms | 1.55 ms | 1.00× | 258.29 µs | 328.29 µs | 0 | 60 |
| rows | peered | 4.99 ms | 7.52 ms | 5.18 ms | 3.22× | 424.46 µs | 511.71 µs | 4 | 60 |
| document | oahu | 2.46 ms | 2.53 ms | 2.48 ms | 1.00× | 1.57 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.23 ms | 1.30 ms | 1.22 ms | 0.50× | 10.65 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 653 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 684.25 µs |
| noop | peered | 20000 | 170 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 591.08 µs |
| count | oahu | 20000 | 2.01 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 687.08 µs |
| count | peered | 20000 | 1.77 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 589.62 µs |
| status | oahu | 20000 | 2.33 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 724.33 µs |
| status | peered-properties | 20000 | 7.50 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 626.04 µs |
| status | peered-call | 20000 | 2.08 µs | 0 B | 0 | 0 ns | 0 B | -80.0 KB | 128 B | 587.75 µs |
| rows | oahu | 200 | 1.69 ms | 117.6 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.06 ms | 16.0 KB | 0 B | 10.8 KB | 1.09 ms |
| rows | peered | 200 | 5.53 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 44.90 ms | 9.2 MB | 6.2 MB | 363.5 KB | 10.33 ms |
| rows | peered-kept | 200 | 5.80 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 127.83 ms | 51.1 MB | 40.2 MB | 25.7 MB | 25.76 ms |
| document | oahu | 100 | 2.63 ms | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 1.81 ms |
| document | peered | 100 | 1.28 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.15 ms |

