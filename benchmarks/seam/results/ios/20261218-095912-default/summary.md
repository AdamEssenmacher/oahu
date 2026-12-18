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
| noop | oahu | 899 ns | 1.30 µs | 970 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 83 ns | 86 ns | 81 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.26 µs | 2.41 µs | 2.27 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 874 ns | 901 ns | 879 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.63 µs | 2.68 µs | 2.63 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.97 µs | 4.05 µs | 3.98 µs | 1.51× |  |  | 0 | 200 |
| status | peered-call | 1.45 µs | 1.48 µs | 1.45 µs | 0.55× |  |  | 0 | 200 |
| rows | oahu | 1.73 ms | 1.75 ms | 1.73 ms | 1.00× | 258.27 µs | 329.02 µs | 0 | 60 |
| rows | peered | 3.25 ms | 3.33 ms | 3.26 ms | 1.88× | 424.33 µs | 511.75 µs | 0 | 60 |
| document | oahu | 2.46 ms | 2.53 ms | 2.47 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.24 ms | 1.33 ms | 1.23 ms | 0.51× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 824 ns | 152 B | 0 | 0 ns | 0 B | -128.0 KB | 1.9 KB | 957.08 µs |
| noop | peered | 20000 | 213 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 822.04 µs |
| count | oahu | 20000 | 2.41 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 866.88 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 802.88 µs |
| status | oahu | 20000 | 2.78 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 816.00 µs |
| status | peered-properties | 20000 | 4.16 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 709.92 µs |
| status | peered-call | 20000 | 1.61 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 753.92 µs |
| rows | oahu | 200 | 1.88 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.18 ms | 176.0 KB | 160.0 KB | 2.7 KB | 1.17 ms |
| rows | peered | 200 | 3.70 ms | 100.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.20 ms | 9.1 MB | 7.6 MB | 1.5 MB | 10.83 ms |
| rows | peered-kept | 200 | 3.60 ms | 240.8 KB | 4, of which 2 of generation 1 and 1 of 2 | 44.80 ms | 50.0 MB | 38.4 MB | 25.3 MB | 32.19 ms |
| document | oahu | 100 | 2.63 ms | 153 B | 0 | 0 ns | 240.0 KB | 0 B | 0 B | 1.96 ms |
| document | peered | 100 | 1.28 ms | 97 B | 0 | 0 ns | 0 B | -32.0 KB | 0 B | 2.08 ms |

