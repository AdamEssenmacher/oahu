## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document, memory

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 892 ns | 1.31 µs | 951 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 82 ns | 85 ns | 79 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.20 µs | 2.26 µs | 2.21 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 871 ns | 884 ns | 872 ns | 0.40× |  |  | 0 | 200 |
| status | oahu | 2.56 µs | 2.59 µs | 2.57 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.96 µs | 4.11 µs | 3.97 µs | 1.54× |  |  | 0 | 200 |
| status | peered-call | 1.46 µs | 1.49 µs | 1.46 µs | 0.57× |  |  | 0 | 200 |
| rows | oahu | 1.75 ms | 1.77 ms | 1.75 ms | 1.00× | 259.50 µs | 330.71 µs | 0 | 60 |
| rows | peered | 3.28 ms | 3.37 ms | 3.28 ms | 1.88× | 424.48 µs | 511.79 µs | 0 | 60 |
| document | oahu | 2.46 ms | 2.59 ms | 2.47 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.24 ms | 1.42 ms | 1.25 ms | 0.50× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 829 ns | 152 B | 0 | 0 ns | 0 B | -144.0 KB | 2.0 KB | 963.46 µs |
| noop | peered | 20000 | 207 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 756.29 µs |
| count | oahu | 20000 | 2.37 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 128 B | 850.46 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 815.58 µs |
| status | oahu | 20000 | 2.73 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 48 B | 869.54 µs |
| status | peered-properties | 20000 | 4.17 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 64 B | 763.42 µs |
| status | peered-call | 20000 | 1.60 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 779.50 µs |
| rows | oahu | 200 | 1.90 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.11 ms | 160.0 KB | 144.0 KB | 1.5 KB | 1.18 ms |
| rows | peered | 200 | 3.74 ms | 100.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.36 ms | 9.1 MB | 7.6 MB | 1.5 MB | 10.85 ms |
| rows | peered-kept | 200 | 3.63 ms | 240.8 KB | 4, of which 2 of generation 1 and 1 of 2 | 44.62 ms | 49.9 MB | 38.4 MB | 25.3 MB | 32.05 ms |
| document | oahu | 100 | 2.63 ms | 153 B | 0 | 0 ns | 240.0 KB | 0 B | 128 B | 1.95 ms |
| document | peered | 100 | 1.29 ms | 97 B | 0 | 0 ns | 0 B | -32.0 KB | 128 B | 2.01 ms |

