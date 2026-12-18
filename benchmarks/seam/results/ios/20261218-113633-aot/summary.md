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
| noop | oahu | 774 ns | 1.14 µs | 867 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 77 ns | 58 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.91 µs | 1.97 µs | 1.92 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.61 µs | 1.63 µs | 1.61 µs | 0.84× |  |  | 0 | 200 |
| status | oahu | 2.23 µs | 2.29 µs | 2.23 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.34 µs | 7.53 µs | 7.36 µs | 3.30× |  |  | 0 | 200 |
| status | peered-call | 1.92 µs | 1.96 µs | 1.94 µs | 0.86× |  |  | 0 | 200 |
| rows | oahu | 1.56 ms | 1.57 ms | 1.56 ms | 1.00× | 258.33 µs | 328.29 µs | 0 | 60 |
| rows | peered | 5.02 ms | 7.56 ms | 5.21 ms | 3.22× | 424.40 µs | 511.81 µs | 4 | 60 |
| document | oahu | 2.54 ms | 2.65 ms | 2.55 ms | 1.00× | 1.57 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.25 ms | 1.35 ms | 1.23 ms | 0.49× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 707 ns | 48 B | 0 | 0 ns | 0 B | -64.0 KB | 128 B | 921.00 µs |
| noop | peered | 20000 | 165 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 619.96 µs |
| count | oahu | 20000 | 2.05 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 773.83 µs |
| count | peered | 20000 | 1.76 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 636.17 µs |
| status | oahu | 20000 | 2.36 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 732.00 µs |
| status | peered-properties | 20000 | 7.56 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 633.25 µs |
| status | peered-call | 20000 | 2.07 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 557.75 µs |
| rows | oahu | 200 | 1.70 ms | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.08 ms | 80.0 KB | 64.0 KB | 13.5 KB | 1.07 ms |
| rows | peered | 200 | 5.54 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 44.97 ms | 9.0 MB | 6.1 MB | 356.5 KB | 10.35 ms |
| rows | peered-kept | 200 | 5.80 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 128.37 ms | 51.2 MB | 40.2 MB | 25.6 MB | 26.54 ms |
| document | oahu | 100 | 2.78 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.77 ms | 55.0 MB | 1.0 MB | 160 B | 2.23 ms |
| document | peered | 100 | 1.28 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.05 ms |

