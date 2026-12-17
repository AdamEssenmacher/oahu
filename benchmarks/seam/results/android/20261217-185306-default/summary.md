## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: True
- driver: kotlin
- processors: 8
- checked, both models holding the same values after: noop, count, status, rows, document

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 3.74 µs | 4.47 µs | 3.74 µs | 1.00× |  | 0 | 200 |
| noop | peered | 1.25 µs | 2.02 µs | 1.47 µs | 0.33× |  | 0 | 200 |
| count | oahu | 5.27 µs | 9.31 µs | 6.03 µs | 1.00× |  | 0 | 200 |
| count | peered | 1.41 µs | 1.81 µs | 1.43 µs | 0.27× |  | 0 | 200 |
| status | oahu | 8.09 µs | 10.32 µs | 8.05 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 2.95 µs | 3.76 µs | 3.07 µs | 0.36× |  | 0 | 200 |
| status | peered-call | 2.28 µs | 2.56 µs | 2.19 µs | 0.28× |  | 0 | 200 |
| rows | oahu | 6.24 ms | 7.32 ms | 6.37 ms | 1.00× | 63.97 µs | 0 | 60 |
| rows | peered | 3.49 ms | 3.81 ms | 3.51 ms | 0.56× | 59.47 µs | 0 | 60 |
| document | oahu | 4.13 ms | 4.36 ms | 4.08 ms | 1.00× | 1.50 ms | 0 | 40 |
| document | peered | 1.63 ms | 1.90 ms | 1.63 ms | 0.40× | 1.46 ms | 0 | 40 |

