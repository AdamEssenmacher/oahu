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
| noop | oahu | 898 ns | 1.29 µs | 968 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 82 ns | 85 ns | 79 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.18 µs | 2.27 µs | 2.21 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 874 ns | 900 ns | 877 ns | 0.40× |  |  | 0 | 200 |
| status | oahu | 2.52 µs | 2.55 µs | 2.52 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 3.97 µs | 4.03 µs | 3.97 µs | 1.58× |  |  | 0 | 200 |
| status | peered-call | 1.44 µs | 1.46 µs | 1.44 µs | 0.57× |  |  | 0 | 200 |
| rows | oahu | 1.73 ms | 1.75 ms | 1.73 ms | 1.00× | 258.58 µs | 329.21 µs | 0 | 60 |
| rows | peered | 3.28 ms | 3.39 ms | 3.29 ms | 1.89× | 424.52 µs | 512.04 µs | 0 | 60 |
| document | oahu | 2.46 ms | 2.54 ms | 2.47 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.27 ms | 1.39 ms | 1.24 ms | 0.52× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 830 ns | 152 B | 0 | 0 ns | 0 B | -48.0 KB | 1.8 KB | 949.08 µs |
| noop | peered | 20000 | 201 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 755.21 µs |
| count | oahu | 20000 | 2.37 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 128 B | 803.58 µs |
| count | peered | 20000 | 1.02 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 731.71 µs |
| status | oahu | 20000 | 2.70 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 48 B | 815.54 µs |
| status | peered-properties | 20000 | 4.19 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 64 B | 716.54 µs |
| status | peered-call | 20000 | 1.59 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 771.38 µs |
| rows | oahu | 200 | 1.88 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.17 ms | 176.0 KB | 160.0 KB | 8.0 KB | 1.17 ms |
| rows | peered | 200 | 3.72 ms | 100.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.28 ms | 9.1 MB | 7.6 MB | 1.5 MB | 10.95 ms |
| rows | peered-kept | 200 | 3.61 ms | 240.8 KB | 4, of which 2 of generation 1 and 1 of 2 | 44.91 ms | 49.9 MB | 38.4 MB | 25.3 MB | 32.21 ms |
| document | oahu | 100 | 2.63 ms | 153 B | 0 | 0 ns | 240.0 KB | 0 B | 128 B | 1.92 ms |
| document | peered | 100 | 1.29 ms | 97 B | 0 | 0 ns | 0 B | -32.0 KB | 128 B | 2.11 ms |

