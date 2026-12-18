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
| noop | oahu | 888 ns | 1.29 µs | 920 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 83 ns | 86 ns | 81 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.21 µs | 2.34 µs | 2.22 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 864 ns | 880 ns | 866 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.60 µs | 2.66 µs | 2.61 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.96 µs | 4.13 µs | 3.97 µs | 1.52× |  |  | 0 | 200 |
| status | peered-call | 1.42 µs | 1.45 µs | 1.42 µs | 0.55× |  |  | 0 | 200 |
| rows | oahu | 1.73 ms | 1.75 ms | 1.73 ms | 1.00× | 258.50 µs | 328.90 µs | 0 | 60 |
| rows | peered | 3.24 ms | 3.34 ms | 3.25 ms | 1.87× | 424.42 µs | 511.88 µs | 0 | 60 |
| document | oahu | 2.53 ms | 2.67 ms | 2.54 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.28 ms | 1.35 ms | 1.24 ms | 0.51× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 824 ns | 152 B | 0 | 0 ns | 0 B | -48.0 KB | 1.8 KB | 949.46 µs |
| noop | peered | 20000 | 202 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 850.62 µs |
| count | oahu | 20000 | 2.37 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 64 B | 827.92 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 834.42 µs |
| status | oahu | 20000 | 2.76 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 906.67 µs |
| status | peered-properties | 20000 | 4.12 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 787.88 µs |
| status | peered-call | 20000 | 1.58 µs | 96 B | 0 | 0 ns | 0 B | -48.0 KB | 0 B | 827.79 µs |
| rows | oahu | 200 | 1.88 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.32 ms | 288.0 KB | 224.0 KB | 224 B | 1.20 ms |
| rows | peered | 200 | 3.73 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.45 ms | 9.8 MB | 8.0 MB | 1.8 MB | 7.69 ms |
| rows | peered-kept | 200 | 3.56 ms | 228.0 KB | 4, of which 2 of generation 1 and 1 of 2 | 38.23 ms | 46.8 MB | 35.3 MB | 25.1 MB | 34.31 ms |
| document | oahu | 100 | 2.79 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.36 ms | 55.0 MB | 960.0 KB | 224 B | 2.28 ms |
| document | peered | 100 | 1.28 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.17 ms |

