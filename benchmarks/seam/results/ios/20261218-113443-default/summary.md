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
| noop | oahu | 896 ns | 1.29 µs | 948 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 83 ns | 87 ns | 81 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.24 µs | 2.30 µs | 2.24 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 868 ns | 900 ns | 874 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.63 µs | 2.79 µs | 2.67 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.99 µs | 4.23 µs | 4.04 µs | 1.52× |  |  | 0 | 200 |
| status | peered-call | 1.42 µs | 1.59 µs | 1.45 µs | 0.54× |  |  | 0 | 200 |
| rows | oahu | 1.73 ms | 1.74 ms | 1.73 ms | 1.00× | 258.42 µs | 328.96 µs | 0 | 60 |
| rows | peered | 3.27 ms | 3.35 ms | 3.28 ms | 1.89× | 424.38 µs | 511.79 µs | 0 | 60 |
| document | oahu | 2.54 ms | 2.70 ms | 2.55 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.29 ms | 1.40 ms | 1.26 ms | 0.51× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 775 ns | 152 B | 0 | 0 ns | 0 B | -64.0 KB | 1.9 KB | 994.08 µs |
| noop | peered | 20000 | 192 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 704.38 µs |
| count | oahu | 20000 | 2.38 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 816.46 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 1.5 KB | 734.75 µs |
| status | oahu | 20000 | 2.81 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 794.38 µs |
| status | peered-properties | 20000 | 4.15 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 699.00 µs |
| status | peered-call | 20000 | 1.60 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 785.29 µs |
| rows | oahu | 200 | 1.88 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.29 ms | 288.0 KB | 224.0 KB | 2.5 KB | 1.20 ms |
| rows | peered | 200 | 3.75 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.40 ms | 9.8 MB | 8.0 MB | 1.8 MB | 7.67 ms |
| rows | peered-kept | 200 | 3.61 ms | 228.0 KB | 4, of which 2 of generation 1 and 1 of 2 | 39.05 ms | 46.8 MB | 35.4 MB | 25.1 MB | 34.27 ms |
| document | oahu | 100 | 2.78 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.97 ms | 55.0 MB | 960.0 KB | 160 B | 2.23 ms |
| document | peered | 100 | 1.29 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.18 ms |

