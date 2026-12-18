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
| noop | oahu | 744 ns | 1.07 µs | 871 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 77 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.87 µs | 1.90 µs | 1.88 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.60 µs | 1.64 µs | 1.61 µs | 0.86× |  |  | 0 | 200 |
| status | oahu | 2.20 µs | 2.23 µs | 2.20 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.33 µs | 7.39 µs | 7.34 µs | 3.33× |  |  | 0 | 200 |
| status | peered-call | 1.94 µs | 1.95 µs | 1.94 µs | 0.88× |  |  | 0 | 200 |
| rows | oahu | 1.56 ms | 1.59 ms | 1.59 ms | 1.00× | 258.27 µs | 328.25 µs | 0 | 60 |
| rows | peered | 5.00 ms | 7.51 ms | 5.19 ms | 3.20× | 424.44 µs | 511.75 µs | 4 | 60 |
| document | oahu | 2.46 ms | 2.53 ms | 2.47 ms | 1.00× | 1.58 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.25 ms | 1.35 ms | 1.23 ms | 0.51× | 10.64 ms | 11.83 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 675 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 715.42 µs |
| noop | peered | 20000 | 169 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 602.12 µs |
| count | oahu | 20000 | 2.03 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 662.88 µs |
| count | peered | 20000 | 1.75 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 580.08 µs |
| status | oahu | 20000 | 2.33 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 726.42 µs |
| status | peered-properties | 20000 | 7.49 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 612.12 µs |
| status | peered-call | 20000 | 2.07 µs | 0 B | 0 | 0 ns | 0 B | -16.0 KB | 128 B | 609.71 µs |
| rows | oahu | 200 | 1.71 ms | 117.6 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.12 ms | 16.0 KB | 0 B | 12.3 KB | 1.03 ms |
| rows | peered | 200 | 5.54 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 45.07 ms | 9.2 MB | 6.4 MB | 381.0 KB | 10.32 ms |
| rows | peered-kept | 200 | 5.81 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 127.81 ms | 51.0 MB | 40.1 MB | 25.6 MB | 26.30 ms |
| document | oahu | 100 | 2.63 ms | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 1.83 ms |
| document | peered | 100 | 1.29 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.04 ms |

