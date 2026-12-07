# Modbus TCP comparison

Loopback FC03 Read Holding Registers; one outstanding request per connection. Setup excluded. Each cell is the median of separate process rounds.

| Library | Registers | Connections | p50 µs | p95 µs | p99 µs | requests/s | B/op | CPU ms |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| FluentModbus | 1 | 1 | 38.40 | 91.90 | 141.10 | 21781 | 1501 | 15.6 |
| KableModbus | 1 | 1 | 66.60 | 120.90 | 161.50 | 14510 | 618 | 15.6 |
| FluentModbus | 1 | 16 | 137.30 | 260.80 | 362.50 | 102995 | 1504 | 187.5 |
| KableModbus | 1 | 16 | 155.50 | 243.90 | 377.60 | 94087 | 597 | 46.9 |
| FluentModbus | 16 | 1 | 37.20 | 73.60 | 120.60 | 23776 | 1499 | 0.0 |
| KableModbus | 16 | 1 | 63.60 | 100.00 | 153.70 | 15265 | 671 | 46.9 |
| FluentModbus | 16 | 16 | 135.00 | 249.70 | 417.00 | 102868 | 1503 | 203.1 |
| KableModbus | 16 | 16 | 153.20 | 269.50 | 498.90 | 86117 | 653 | 171.9 |
| FluentModbus | 100 | 1 | 39.40 | 87.80 | 130.70 | 21255 | 1498 | 0.0 |
| KableModbus | 100 | 1 | 53.30 | 103.60 | 167.80 | 15728 | 1007 | 46.9 |
| FluentModbus | 100 | 16 | 139.10 | 238.90 | 438.90 | 99004 | 1504 | 109.4 |
| KableModbus | 100 | 16 | 148.40 | 235.80 | 428.90 | 91819 | 989 | 93.8 |
