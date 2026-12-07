# Modbus TCP comparison

Loopback FC03 Read Holding Registers; one outstanding request per connection. Setup excluded. Each cell is the median of separate process rounds.

| Library | Registers | Connections | p50 µs | p95 µs | p99 µs | requests/s | B/op | CPU ms |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| FluentModbus | 1 | 1 | 103.40 | 147.80 | 187.30 | 9686 | 1501 | 15.6 |
| KableModbus | 1 | 1 | 111.20 | 172.20 | 383.10 | 7175 | 1626 | 453.1 |
| FluentModbus | 1 | 16 | 174.60 | 246.90 | 330.60 | 73517 | 1504 | 140.6 |
| KableModbus | 1 | 16 | 205.90 | 268.90 | 461.60 | 70086 | 1605 | 203.1 |
| FluentModbus | 16 | 1 | 100.20 | 141.50 | 178.40 | 9559 | 1499 | 46.9 |
| KableModbus | 16 | 1 | 114.50 | 161.70 | 199.00 | 8722 | 1679 | 125.0 |
| FluentModbus | 16 | 16 | 189.00 | 355.10 | 712.30 | 51560 | 1503 | 203.1 |
| KableModbus | 16 | 16 | 182.40 | 221.20 | 291.40 | 81405 | 1661 | 234.4 |
| FluentModbus | 100 | 1 | 90.10 | 178.20 | 353.50 | 8797 | 1480 | 343.8 |
| KableModbus | 100 | 1 | 102.90 | 151.60 | 313.70 | 8578 | 2015 | 562.5 |
| FluentModbus | 100 | 16 | 165.00 | 241.10 | 376.10 | 82221 | 1480 | 500.0 |
| KableModbus | 100 | 16 | 456.80 | 843.50 | 1767.60 | 29011 | 1998 | 546.9 |
