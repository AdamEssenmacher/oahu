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
| noop | oahu | 774 ns | 1.11 µs | 926 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 78 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.92 µs | 1.96 µs | 1.93 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.61 µs | 1.62 µs | 1.61 µs | 0.84× |  |  | 0 | 200 |
| status | oahu | 2.21 µs | 2.27 µs | 2.22 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.39 µs | 7.63 µs | 7.41 µs | 3.35× |  |  | 0 | 200 |
| status | peered-call | 1.94 µs | 1.97 µs | 1.95 µs | 0.88× |  |  | 0 | 200 |
| rows | oahu | 1.59 ms | 1.61 ms | 1.59 ms | 1.00× | 258.29 µs | 328.29 µs | 0 | 60 |
| rows | peered | 4.97 ms | 7.65 ms | 5.17 ms | 3.12× | 424.48 µs | 511.88 µs | 4 | 60 |
| document | oahu | 2.54 ms | 2.65 ms | 2.55 ms | 1.00× | 1.58 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.23 ms | 1.37 ms | 1.22 ms | 0.49× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 679 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 689.17 µs |
| noop | peered | 20000 | 165 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 631.33 µs |
| count | oahu | 20000 | 2.09 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 699.12 µs |
| count | peered | 20000 | 1.74 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 632.83 µs |
| status | oahu | 20000 | 2.36 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 688.50 µs |
| status | peered-properties | 20000 | 7.52 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 705.88 µs |
| status | peered-call | 20000 | 2.07 µs | 0 B | 0 | 0 ns | 0 B | -64.0 KB | 128 B | 585.29 µs |
| rows | oahu | 200 | 1.74 ms | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.08 ms | 80.0 KB | 64.0 KB | 13.5 KB | 1.10 ms |
| rows | peered | 200 | 5.50 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 45.01 ms | 9.0 MB | 6.1 MB | 377.1 KB | 10.39 ms |
| rows | peered-kept | 200 | 5.78 ms | 552.2 KB | 21, of which 10 of generation 1 and 3 of 2 | 127.77 ms | 51.2 MB | 40.2 MB | 25.6 MB | 25.50 ms |
| document | oahu | 100 | 2.81 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.15 ms | 55.0 MB | 1.0 MB | 160 B | 2.21 ms |
| document | peered | 100 | 1.27 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.07 ms |

