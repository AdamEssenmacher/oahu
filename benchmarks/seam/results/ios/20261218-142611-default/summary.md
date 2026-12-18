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
| noop | oahu | 931 ns | 1.31 µs | 954 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 84 ns | 88 ns | 80 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.28 µs | 2.41 µs | 2.30 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 863 ns | 889 ns | 869 ns | 0.38× |  |  | 0 | 200 |
| status | oahu | 2.69 µs | 2.72 µs | 2.69 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.99 µs | 4.04 µs | 4.00 µs | 1.49× |  |  | 0 | 200 |
| status | peered-call | 1.44 µs | 1.46 µs | 1.44 µs | 0.54× |  |  | 0 | 200 |
| rows | oahu | 1.76 ms | 1.94 ms | 1.78 ms | 1.00× | 258.08 µs | 332.92 µs | 0 | 60 |
| rows | peered | 3.37 ms | 3.45 ms | 3.37 ms | 1.92× | 424.46 µs | 511.69 µs | 0 | 60 |
| document | oahu | 2.54 ms | 2.64 ms | 2.56 ms | 1.00× | 1.58 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.28 ms | 1.37 ms | 1.25 ms | 0.50× | 10.64 ms | 11.82 ms | 0 | 40 |
| blob | oahu | 255.63 µs | 322.08 µs | 263.57 µs | 1.00× | 98.96 µs |  | 0 | 40 |
| blob | peered | 120.69 µs | 137.04 µs | 122.74 µs | 0.47× | 99.10 µs |  | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 823 ns | 152 B | 0 | 0 ns | 0 B | -48.0 KB | 1.8 KB | 943.04 µs |
| noop | peered | 20000 | 194 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 512 B | 836.00 µs |
| count | oahu | 20000 | 2.47 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 877.29 µs |
| count | peered | 20000 | 1.02 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 864.21 µs |
| status | oahu | 20000 | 2.84 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 817.54 µs |
| status | peered-properties | 20000 | 4.20 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 825.71 µs |
| status | peered-call | 20000 | 1.57 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 786.58 µs |
| rows | oahu | 200 | 1.90 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.23 ms | 256.0 KB | 208.0 KB | 1.8 KB | 1.23 ms |
| rows | peered | 200 | 3.77 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.24 ms | 9.6 MB | 7.8 MB | 1.8 MB | 7.69 ms |
| rows | peered-kept | 200 | 3.56 ms | 228.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.90 ms | 57.5 MB | 39.1 MB | 25.1 MB | 30.35 ms |
| document | oahu | 100 | 2.79 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.06 ms | 66.0 MB | 1.2 MB | 160 B | 1.96 ms |
| document | peered | 100 | 1.28 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.16 ms |
| blob | oahu | 100 | 453.94 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.77 ms | 65.5 MB | 0 B | 80 B | 1.77 ms |
| blob | peered | 100 | 269.76 µs | 899 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.24 ms |

