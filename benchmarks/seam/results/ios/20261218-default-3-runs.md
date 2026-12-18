## iPhone12,8 iOS 27.2.1, 3 runs

- platform: ios
- runtime: .NET 11.0.0
- dynamicCodeCompiled: False
- driver: swift

Each time is the median of the runs' medians, with the lowest and the highest run beside it.

| Case | Transport | A call | Against Oahu | Read as UTF-8 | Read as UTF-16 |
| --- | --- | ---: | ---: | ---: | ---: |
| noop | oahu | 888 ns (876 ns to 896 ns) | 1.00× |  |  |
| noop | peered | 83 ns (82 ns to 83 ns) | 0.09× |  |  |
| count | oahu | 2.24 µs (2.21 µs to 2.24 µs) | 1.00× |  |  |
| count | peered | 868 ns (864 ns to 869 ns) | 0.39× |  |  |
| status | oahu | 2.60 µs (2.56 µs to 2.63 µs) | 1.00× |  |  |
| status | peered-properties | 3.96 µs (3.95 µs to 3.99 µs) | 1.52× |  |  |
| status | peered-call | 1.42 µs (1.42 µs to 1.42 µs) | 0.55× |  |  |
| rows | oahu | 1.73 ms (1.73 ms to 1.77 ms) | 1.00× | 258.50 µs (258.42 µs to 258.71 µs) | 328.96 µs (328.90 µs to 329.31 µs) |
| rows | peered | 3.27 ms (3.24 ms to 3.30 ms) | 1.89× | 424.42 µs (424.38 µs to 430.38 µs) | 511.88 µs (511.79 µs to 516.29 µs) |
| document | oahu | 2.54 ms (2.53 ms to 2.55 ms) | 1.00× | 1.57 ms (1.57 ms to 1.58 ms) | 2.44 ms (2.44 ms to 2.45 ms) |
| document | peered | 1.28 ms (1.19 ms to 1.29 ms) | 0.50× | 10.64 ms (10.64 ms to 10.65 ms) | 11.82 ms (11.82 ms to 11.82 ms) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 775 ns | 152 B | 0 | 0 ns | 0 B | -64.0 KB | 1.8 KB | 994.08 µs |
| noop | peered | 20000 | 197 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 850.62 µs |
| count | oahu | 20000 | 2.37 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 64 B | 827.92 µs |
| count | peered | 20000 | 1.01 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 734.75 µs |
| status | oahu | 20000 | 2.76 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 0 B | 890.54 µs |
| status | peered-properties | 20000 | 4.12 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 760.79 µs |
| status | peered-call | 20000 | 1.58 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 0 B | 821.50 µs |
| rows | oahu | 200 | 1.88 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.32 ms | 288.0 KB | 224.0 KB | 224 B | 1.20 ms |
| rows | peered | 200 | 3.74 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.42 ms | 9.8 MB | 8.0 MB | 1.8 MB | 7.67 ms |
| rows | peered-kept | 200 | 3.58 ms | 228.0 KB | 4, of which 2 of generation 1 and 1 of 2 | 38.51 ms | 46.8 MB | 35.4 MB | 25.1 MB | 34.27 ms |
| document | oahu | 100 | 2.78 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.97 ms | 55.0 MB | 960.0 KB | 160 B | 2.28 ms |
| document | peered | 100 | 1.29 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.17 ms |

