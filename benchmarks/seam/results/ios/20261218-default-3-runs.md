## iPhone12,8 iOS 27.2.1, 3 runs

- platform: ios
- runtime: .NET 11.0.0
- dynamicCodeCompiled: False
- driver: swift

Each time is the median of the runs' medians, with the lowest and the highest run beside it.

| Case | Transport | A call | Against Oahu | Read as UTF-8 | Read as UTF-16 |
| --- | --- | ---: | ---: | ---: | ---: |
| noop | oahu | 892 ns (883 ns to 931 ns) | 1.00× |  |  |
| noop | peered | 80 ns (79 ns to 84 ns) | 0.09× |  |  |
| count | oahu | 2.25 µs (2.21 µs to 2.28 µs) | 1.00× |  |  |
| count | peered | 863 ns (862 ns to 868 ns) | 0.38× |  |  |
| status | oahu | 2.62 µs (2.58 µs to 2.69 µs) | 1.00× |  |  |
| status | peered-properties | 3.98 µs (3.97 µs to 3.99 µs) | 1.52× |  |  |
| status | peered-call | 1.43 µs (1.42 µs to 1.44 µs) | 0.54× |  |  |
| rows | oahu | 1.74 ms (1.72 ms to 1.76 ms) | 1.00× | 258.08 µs (258.04 µs to 258.12 µs) | 332.56 µs (332.56 µs to 332.92 µs) |
| rows | peered | 3.32 ms (3.32 ms to 3.37 ms) | 1.91× | 424.46 µs (424.46 µs to 424.52 µs) | 511.71 µs (511.69 µs to 511.75 µs) |
| document | oahu | 2.54 ms (2.53 ms to 2.54 ms) | 1.00× | 1.57 ms (1.57 ms to 1.58 ms) | 2.44 ms (2.44 ms to 2.44 ms) |
| document | peered | 1.26 ms (1.24 ms to 1.28 ms) | 0.49× | 10.64 ms (10.64 ms to 10.64 ms) | 11.82 ms (11.82 ms to 11.82 ms) |
| blob | oahu | 255.63 µs (249.25 µs to 264.75 µs) | 1.00× | 98.96 µs (98.83 µs to 98.96 µs) |  |
| blob | peered | 116.65 µs (116.02 µs to 120.69 µs) | 0.46× | 99.08 µs (99.08 µs to 99.10 µs) |  |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 800 ns | 152 B | 0 | 0 ns | 0 B | -48.0 KB | 1.8 KB | 943.04 µs |
| noop | peered | 20000 | 197 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 640 B | 836.00 µs |
| count | oahu | 20000 | 2.44 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 128 B | 891.25 µs |
| count | peered | 20000 | 997 ns | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 831.21 µs |
| status | oahu | 20000 | 2.77 µs | 152 B | 0 | 0 ns | 0 B | 0 B | 48 B | 849.38 µs |
| status | peered-properties | 20000 | 4.16 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 64 B | 804.96 µs |
| status | peered-call | 20000 | 1.57 µs | 96 B | 0 | 0 ns | 0 B | 0 B | 128 B | 786.58 µs |
| rows | oahu | 200 | 1.87 ms | 118.4 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.23 ms | 256.0 KB | 208.0 KB | 13.4 KB | 1.21 ms |
| rows | peered | 200 | 3.71 ms | 106.4 KB | 3, of which 1 of generation 1 and 0 of 2 | 28.25 ms | 9.9 MB | 8.1 MB | 1.8 MB | 7.68 ms |
| rows | peered-kept | 200 | 3.51 ms | 228.0 KB | 3, of which 1 of generation 1 and 0 of 2 | 27.63 ms | 57.5 MB | 39.1 MB | 25.1 MB | 29.99 ms |
| document | oahu | 100 | 2.77 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.11 ms | 66.0 MB | 1.2 MB | 160 B | 1.96 ms |
| document | peered | 100 | 1.28 ms | 97 B | 0 | 0 ns | 0 B | 0 B | 96 B | 2.16 ms |
| blob | oahu | 100 | 454.41 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.83 ms | 65.5 MB | 0 B | 80 B | 1.86 ms |
| blob | peered | 100 | 269.76 µs | 899 B | 0 | 0 ns | 0 B | 0 B | 16 B | 2.27 ms |

