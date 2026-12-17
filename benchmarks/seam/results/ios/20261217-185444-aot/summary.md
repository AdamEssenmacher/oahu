## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: False
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 754 ns | 1.10 µs | 898 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 78 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.89 µs | 2.06 µs | 1.90 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.63 µs | 1.67 µs | 1.64 µs | 0.86× |  |  | 0 | 200 |
| status | oahu | 2.22 µs | 2.26 µs | 2.23 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.36 µs | 7.55 µs | 7.38 µs | 3.32× |  |  | 0 | 200 |
| status | peered-call | 1.94 µs | 1.97 µs | 1.95 µs | 0.88× |  |  | 0 | 200 |
| rows | oahu | 1.60 ms | 1.76 ms | 1.63 ms | 1.00× | 258.42 µs | 328.50 µs | 0 | 60 |
| rows | peered | 4.99 ms | 7.72 ms | 5.20 ms | 3.11× | 424.44 µs | 512.17 µs | 4 | 60 |
| document | oahu | 2.52 ms | 4.40 ms | 2.66 ms | 1.00× | 1.59 ms | 2.46 ms | 0 | 40 |
| document | peered | 1.22 ms | 1.49 ms | 1.23 ms | 0.49× | 10.78 ms | 11.94 ms | 0 | 40 |

