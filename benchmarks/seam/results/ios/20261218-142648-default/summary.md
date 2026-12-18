## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document, blob, memory
- checked before the record was timed: each transport made both changes

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 883 ns | 1.27 µs | 942 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 80 ns | 88 ns | 79 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.21 µs | 2.26 µs | 2.21 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 862 ns | 897 ns | 870 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.58 µs | 2.78 µs | 2.59 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.98 µs | 4.02 µs | 3.98 µs | 1.54× |  |  | 0 | 200 |
| status | peered-call | 1.42 µs | 1.51 µs | 1.43 µs | 0.55× |  |  | 0 | 200 |
| rows | oahu | 1.72 ms | 1.76 ms | 1.73 ms | 1.00× | 258.12 µs | 332.56 µs | 0 | 60 |
| rows | peered | 3.32 ms | 3.40 ms | 3.32 ms | 1.92× | 424.52 µs | 511.75 µs | 0 | 60 |
| document | oahu | 2.53 ms | 2.65 ms | 2.54 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.26 ms | 1.37 ms | 1.23 ms | 0.50× | 10.64 ms | 11.82 ms | 0 | 40 |
| blob | oahu | 249.25 µs | 342.54 µs | 260.85 µs | 1.00× | 98.96 µs |  | 0 | 40 |
| blob | peered | 116.02 µs | 126.33 µs | 117.26 µs | 0.47× | 99.08 µs |  | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 800 ns | 152 B | 0 | 0 ns | 0 B | -48.0 KB | 1.9 KB | 929.17 µs |
| noop | peered | 20000 | 200 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 640 B | 800.50 µs |
| count | oahu | 20000 | 2.36 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 128 B | 908.96 µs |
| count | peered | 20000 | 995 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 822.21 µs |
| status | oahu | 20000 | 2.73 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 48 B | 865.17 µs |
| status | peered-properties | 20000 | 4.16 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 64 B | 804.96 µs |
| status | peered-call | 20000 | 1.56 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 824.67 µs |
| rows | oahu | 200 | 1.86 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.23 ms | 272.0 KB | 224.0 KB | 13.4 KB | 1.16 ms |
| rows | peered | 200 | 3.70 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.27 ms | 9.9 MB | 8.1 MB | 1.8 MB | 7.62 ms |
| rows | peered-kept | 200 | 3.49 ms | 228.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.59 ms | 57.4 MB | 39.0 MB | 25.1 MB | 29.99 ms |
| document | oahu | 100 | 2.77 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.11 ms | 66.0 MB | 1.2 MB | 160 B | 1.97 ms |
| document | peered | 100 | 1.30 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 96 B | 2.12 ms |
| blob | oahu | 100 | 454.41 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.83 ms | 65.5 MB | 0 B | 80 B | 1.86 ms |
| blob | peered | 100 | 270.75 µs | 899 B | 0 | 0 ns | 16.0 KB | 0 B | 16 B | 2.31 ms |

