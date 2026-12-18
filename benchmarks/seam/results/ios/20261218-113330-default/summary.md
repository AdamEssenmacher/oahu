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
| noop | oahu | 876 ns | 1.26 µs | 929 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 82 ns | 86 ns | 78 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.24 µs | 2.31 µs | 2.23 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 869 ns | 929 ns | 873 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.56 µs | 2.64 µs | 2.57 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.95 µs | 4.04 µs | 3.96 µs | 1.54× |  |  | 0 | 200 |
| status | peered-call | 1.42 µs | 1.46 µs | 1.43 µs | 0.56× |  |  | 0 | 200 |
| rows | oahu | 1.77 ms | 1.80 ms | 1.77 ms | 1.00× | 258.71 µs | 329.31 µs | 0 | 60 |
| rows | peered | 3.30 ms | 3.41 ms | 3.31 ms | 1.87× | 430.38 µs | 516.29 µs | 0 | 60 |
| document | oahu | 2.55 ms | 2.72 ms | 2.56 ms | 1.00× | 1.58 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.19 ms | 1.33 ms | 1.21 ms | 0.47× | 10.65 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 764 ns | 152 B | 0 | 0 ns | 0 B | -48.0 KB | 1.9 KB | 1.00 ms |
| noop | peered | 20000 | 197 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 988.21 µs |
| count | oahu | 20000 | 2.36 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 879.79 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 702.62 µs |
| status | oahu | 20000 | 2.76 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 5.1 KB | 890.54 µs |
| status | peered-properties | 20000 | 4.11 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 760.79 µs |
| status | peered-call | 20000 | 1.57 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 821.50 µs |
| rows | oahu | 200 | 1.90 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.33 ms | 288.0 KB | 224.0 KB | 12.6 KB | 1.21 ms |
| rows | peered | 200 | 3.74 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.42 ms | 9.8 MB | 8.0 MB | 1.8 MB | 7.60 ms |
| rows | peered-kept | 200 | 3.58 ms | 228.0 KB | 4, of which 2 of generation 1 and 1 of 2 | 38.51 ms | 46.8 MB | 35.3 MB | 25.1 MB | 34.09 ms |
| document | oahu | 100 | 2.76 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.89 ms | 55.0 MB | 960.0 KB | 160 B | 2.35 ms |
| document | peered | 100 | 1.29 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.14 ms |

