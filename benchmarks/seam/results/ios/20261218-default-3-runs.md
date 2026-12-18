## iPhone12,8 iOS 27.2.1, 3 runs

- platform: ios
- runtime: .NET 11.0.0
- dynamicCodeCompiled: False
- driver: swift

Each time is the median of the runs' medians, with the lowest and the highest run beside it.

| Case | Transport | A call | Against Oahu | Read as UTF-8 | Read as UTF-16 |
| --- | --- | ---: | ---: | ---: | ---: |
| noop | oahu | 898 ns (892 ns to 899 ns) | 1.00× |  |  |
| noop | peered | 82 ns (82 ns to 83 ns) | 0.09× |  |  |
| count | oahu | 2.20 µs (2.18 µs to 2.26 µs) | 1.00× |  |  |
| count | peered | 874 ns (871 ns to 874 ns) | 0.40× |  |  |
| status | oahu | 2.56 µs (2.52 µs to 2.63 µs) | 1.00× |  |  |
| status | peered-properties | 3.97 µs (3.96 µs to 3.97 µs) | 1.55× |  |  |
| status | peered-call | 1.45 µs (1.44 µs to 1.46 µs) | 0.57× |  |  |
| rows | oahu | 1.73 ms (1.73 ms to 1.75 ms) | 1.00× | 258.58 µs (258.27 µs to 259.50 µs) | 329.21 µs (329.02 µs to 330.71 µs) |
| rows | peered | 3.28 ms (3.25 ms to 3.28 ms) | 1.89× | 424.48 µs (424.33 µs to 424.52 µs) | 511.79 µs (511.75 µs to 512.04 µs) |
| document | oahu | 2.46 ms (2.46 ms to 2.46 ms) | 1.00× | 1.57 ms (1.57 ms to 1.57 ms) | 2.44 ms (2.44 ms to 2.44 ms) |
| document | peered | 1.24 ms (1.24 ms to 1.27 ms) | 0.50× | 10.64 ms (10.64 ms to 10.64 ms) | 11.82 ms (11.82 ms to 11.82 ms) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 829 ns | 152 B | 0 | 0 ns | 0 B | -128.0 KB | 1.9 KB | 957.08 µs |
| noop | peered | 20000 | 207 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 756.29 µs |
| count | oahu | 20000 | 2.37 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 850.46 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 802.88 µs |
| status | oahu | 20000 | 2.73 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 816.00 µs |
| status | peered-properties | 20000 | 4.17 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 716.54 µs |
| status | peered-call | 20000 | 1.60 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 771.38 µs |
| rows | oahu | 200 | 1.88 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.17 ms | 176.0 KB | 160.0 KB | 2.7 KB | 1.17 ms |
| rows | peered | 200 | 3.72 ms | 100.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.28 ms | 9.1 MB | 7.6 MB | 1.5 MB | 10.85 ms |
| rows | peered-kept | 200 | 3.61 ms | 240.8 KB | 4, of which 2 of generation 1 and 1 of 2 | 44.80 ms | 50.0 MB | 38.4 MB | 25.3 MB | 32.19 ms |
| document | oahu | 100 | 2.63 ms | 153 B | 0 | 0 ns | 240.0 KB | 0 B | 0 B | 1.95 ms |
| document | peered | 100 | 1.29 ms | 97 B | 0 | 0 ns | 0 B | -32.0 KB | 0 B | 2.08 ms |

