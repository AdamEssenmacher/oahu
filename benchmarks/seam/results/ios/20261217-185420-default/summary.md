## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 910 ns | 1.31 µs | 918 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 83 ns | 91 ns | 82 ns | 0.09× |  |  | 0 | 200 |
| count | oahu | 2.24 µs | 2.40 µs | 2.26 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 883 ns | 907 ns | 884 ns | 0.39× |  |  | 0 | 200 |
| status | oahu | 2.62 µs | 2.70 µs | 2.63 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 4.05 µs | 4.14 µs | 4.06 µs | 1.55× |  |  | 0 | 200 |
| status | peered-call | 1.46 µs | 1.54 µs | 1.46 µs | 0.56× |  |  | 0 | 200 |
| rows | oahu | 1.77 ms | 1.86 ms | 1.78 ms | 1.00× | 258.40 µs | 330.75 µs | 0 | 60 |
| rows | peered | 3.37 ms | 3.47 ms | 3.37 ms | 1.90× | 424.73 µs | 513.02 µs | 0 | 60 |
| document | oahu | 2.46 ms | 2.51 ms | 2.47 ms | 1.00× | 1.58 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.23 ms | 1.39 ms | 1.22 ms | 0.50× | 10.66 ms | 11.82 ms | 0 | 40 |

