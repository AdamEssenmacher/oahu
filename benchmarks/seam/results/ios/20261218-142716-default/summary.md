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
| noop | oahu | 892 ns | 1.28 µs | 913 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 79 ns | 88 ns | 79 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.25 µs | 2.33 µs | 2.27 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 868 ns | 880 ns | 869 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.62 µs | 2.75 µs | 2.62 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.97 µs | 4.05 µs | 3.98 µs | 1.52× |  |  | 0 | 200 |
| status | peered-call | 1.43 µs | 1.46 µs | 1.43 µs | 0.54× |  |  | 0 | 200 |
| rows | oahu | 1.74 ms | 1.76 ms | 1.74 ms | 1.00× | 258.04 µs | 332.56 µs | 0 | 60 |
| rows | peered | 3.32 ms | 3.41 ms | 3.33 ms | 1.91× | 424.46 µs | 511.71 µs | 0 | 60 |
| document | oahu | 2.54 ms | 2.63 ms | 2.55 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.24 ms | 1.35 ms | 1.21 ms | 0.49× | 10.64 ms | 11.82 ms | 0 | 40 |
| blob | oahu | 264.75 µs | 385.21 µs | 274.76 µs | 1.00× | 98.83 µs |  | 0 | 40 |
| blob | peered | 116.65 µs | 159.04 µs | 119.22 µs | 0.44× | 99.08 µs |  | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 799 ns | 152 B | 0 | 0 ns | 0 B | -64.0 KB | 0 B | 947.08 µs |
| noop | peered | 20000 | 197 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 640 B | 840.21 µs |
| count | oahu | 20000 | 2.44 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 128 B | 891.25 µs |
| count | peered | 20000 | 997 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 831.21 µs |
| status | oahu | 20000 | 2.77 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 48 B | 849.38 µs |
| status | peered-properties | 20000 | 4.12 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 64 B | 769.88 µs |
| status | peered-call | 20000 | 1.57 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 780.00 µs |
| rows | oahu | 200 | 1.87 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.18 ms | 256.0 KB | 192.0 KB | 13.4 KB | 1.21 ms |
| rows | peered | 200 | 3.71 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.25 ms | 9.9 MB | 8.1 MB | 1.8 MB | 7.68 ms |
| rows | peered-kept | 200 | 3.51 ms | 228.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.63 ms | 57.5 MB | 39.1 MB | 25.1 MB | 29.83 ms |
| document | oahu | 100 | 2.76 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.18 ms | 66.0 MB | 1.2 MB | 160 B | 1.96 ms |
| document | peered | 100 | 1.28 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.17 ms |
| blob | oahu | 100 | 458.16 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.06 ms | 65.5 MB | 0 B | 80 B | 1.86 ms |
| blob | peered | 100 | 264.32 µs | 899 B | 0 | 0 ns | 0 B | 0 B | 48 B | 2.27 ms |

