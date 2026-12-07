# Fault comparison observations

raw = existing sample adapters, NOT exhaustive native-library testing. guarded = identical application policy for every library, including Kable. NotTested does not mean failure.

No winner score. SafeRejected preserves correctness by sacrificing reuse; CorrectReply preserves both. Caller cancellation deadline is not native timeout behavior. With 20 samples, p99 is the maximum. Latency excludes disposal, which is recorded separately.

| Mode | Library | Scenario | Pass/tested | Outcomes | p95 ms | p99 ms | max cleanup ms | max deadline overshoot ms |
|---|---|---|---:|---|---:|---:|---:|---:|
| guarded | DotNet | cancel-inflight | 20/20 | Pass=20 | 0.839 | 2.860 | 0.059 | 0.000 |
| guarded | DotNet | deadline | 20/20 | Pass=20 | 111.047 | 119.611 | 0.299 | 19.611 |
| guarded | DotNet | disconnect | 20/20 | Pass=20 | 0.407 | 0.734 | 0.368 | 0.000 |
| guarded | DotNet | late-reply | 20/20 | SafeRejected=20 | 0.201 | 0.206 | 0.197 | 0.000 |
| guarded | DotNet | pre-cancel | 20/20 | Pass=20 | 0.162 | 3.630 | 1.961 | 0.000 |
| guarded | DotNet | queued-disconnect | 20/20 | Pass=20 | 0.548 | 1.149 | 0.235 | 0.000 |
| guarded | DotNetty | cancel-inflight | 20/20 | Pass=20 | 0.731 | 0.819 | 0.859 | 0.000 |
| guarded | DotNetty | deadline | 20/20 | Pass=20 | 110.148 | 111.006 | 0.386 | 11.006 |
| guarded | DotNetty | disconnect | 20/20 | Pass=20 | 0.370 | 2.818 | 0.134 | 0.000 |
| guarded | DotNetty | late-reply | 20/20 | SafeRejected=20 | 0.109 | 0.111 | 0.262 | 0.000 |
| guarded | DotNetty | pre-cancel | 20/20 | Pass=20 | 0.071 | 1.052 | 4.502 | 0.000 |
| guarded | DotNetty | queued-disconnect | 20/20 | Pass=20 | 0.564 | 0.642 | 0.128 | 0.000 |
| guarded | Kable | cancel-inflight | 20/20 | Pass=20 | 0.237 | 1.530 | 0.387 | 0.000 |
| guarded | Kable | deadline | 20/20 | Pass=20 | 111.071 | 122.462 | 0.159 | 22.462 |
| guarded | Kable | disconnect | 20/20 | Pass=20 | 0.441 | 1.195 | 0.257 | 0.000 |
| guarded | Kable | late-reply | 20/20 | SafeRejected=20 | 0.242 | 0.351 | 0.043 | 0.000 |
| guarded | Kable | pre-cancel | 20/20 | Pass=20 | 0.051 | 3.938 | 9.868 | 0.000 |
| guarded | Kable | queued-disconnect | 20/20 | Pass=20 | 0.568 | 0.995 | 0.031 | 0.000 |
| guarded | SuperSocket | cancel-inflight | 20/20 | Pass=20 | 0.160 | 3.479 | 1.005 | 0.000 |
| guarded | SuperSocket | deadline | 20/20 | Pass=20 | 139.941 | 166.261 | 1.653 | 66.261 |
| guarded | SuperSocket | disconnect | 20/20 | Pass=20 | 0.714 | 10.212 | 0.011 | 0.000 |
| guarded | SuperSocket | late-reply | 20/20 | SafeRejected=20 | 0.095 | 0.111 | 0.569 | 0.000 |
| guarded | SuperSocket | pre-cancel | 20/20 | Pass=20 | 0.088 | 8.691 | 49.866 | 0.000 |
| guarded | SuperSocket | queued-disconnect | 20/20 | Pass=20 | 0.840 | 1.427 | 0.007 | 0.000 |
| guarded | TouchSocket | cancel-inflight | 20/20 | Pass=20 | 0.294 | 1.014 | 1013.083 | 0.000 |
| guarded | TouchSocket | deadline | 20/20 | Pass=20 | 109.564 | 112.314 | 1014.954 | 12.314 |
| guarded | TouchSocket | disconnect | 20/20 | Pass=20 | 0.304 | 0.349 | 0.024 | 0.000 |
| guarded | TouchSocket | late-reply | 20/20 | SafeRejected=20 | 0.059 | 0.064 | 0.513 | 0.000 |
| guarded | TouchSocket | pre-cancel | 20/20 | Pass=20 | 0.178 | 2.935 | 14.388 | 0.000 |
| guarded | TouchSocket | queued-disconnect | 20/20 | Pass=20 | 0.675 | 0.734 | 0.017 | 0.000 |
| guarded | TouchSocketWaiting | cancel-inflight | 20/20 | Pass=20 | 0.121 | 2.563 | 1020.216 | 0.000 |
| guarded | TouchSocketWaiting | deadline | 20/20 | Pass=20 | 109.563 | 109.746 | 1014.742 | 9.746 |
| guarded | TouchSocketWaiting | disconnect | 20/20 | Pass=20 | 0.466 | 1.794 | 0.035 | 0.000 |
| guarded | TouchSocketWaiting | late-reply | 20/20 | SafeRejected=20 | 0.098 | 0.105 | 0.478 | 0.000 |
| guarded | TouchSocketWaiting | pre-cancel | 20/20 | Pass=20 | 0.077 | 1.663 | 9.860 | 0.000 |
| guarded | TouchSocketWaiting | queued-disconnect | 20/20 | Pass=20 | 0.510 | 0.521 | 0.015 | 0.000 |
| raw | DotNet | cancel-inflight | 20/20 | Pass=20 | 0.170 | 1.017 | 0.053 | 0.000 |
| raw | DotNet | deadline | 20/20 | Pass=20 | 109.939 | 110.228 | 0.191 | 10.228 |
| raw | DotNet | disconnect | 20/20 | Pass=20 | 0.140 | 0.263 | 0.410 | 0.000 |
| raw | DotNet | late-reply | 0/20 | WrongReply=20 | 0.058 | 0.118 | 0.208 | 0.000 |
| raw | DotNet | pre-cancel | 20/20 | Pass=20 | 0.166 | 2.458 | 0.601 | 0.000 |
| raw | DotNet | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | DotNetty | cancel-inflight | 20/20 | Pass=20 | 0.672 | 1.254 | 1.093 | 0.000 |
| raw | DotNetty | deadline | 20/20 | Pass=20 | 108.862 | 117.688 | 0.479 | 17.688 |
| raw | DotNetty | disconnect | 20/20 | Pass=20 | 0.552 | 1.949 | 0.120 | 0.000 |
| raw | DotNetty | late-reply | 0/20 | WrongReply=20 | 0.050 | 0.181 | 0.212 | 0.000 |
| raw | DotNetty | pre-cancel | 20/20 | Pass=20 | 0.580 | 1.023 | 5.139 | 0.000 |
| raw | DotNetty | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | Kable | cancel-inflight | 20/20 | Pass=20 | 0.544 | 1.706 | 0.084 | 0.000 |
| raw | Kable | deadline | 20/20 | Pass=20 | 109.246 | 110.887 | 0.173 | 10.887 |
| raw | Kable | disconnect | 20/20 | Pass=20 | 0.180 | 0.330 | 0.112 | 0.000 |
| raw | Kable | late-reply | 20/20 | SafeRejected=20 | 0.115 | 0.133 | 0.013 | 0.000 |
| raw | Kable | pre-cancel | 20/20 | Pass=20 | 0.078 | 4.697 | 15.217 | 0.000 |
| raw | Kable | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | SuperSocket | cancel-inflight | 20/20 | Pass=20 | 0.112 | 1.067 | 0.302 | 0.000 |
| raw | SuperSocket | deadline | 20/20 | Pass=20 | 109.212 | 109.925 | 0.495 | 9.925 |
| raw | SuperSocket | disconnect | 20/20 | Pass=20 | 0.312 | 1.718 | 0.035 | 0.000 |
| raw | SuperSocket | late-reply | 0/20 | WrongReply=20 | 0.056 | 0.067 | 0.359 | 0.000 |
| raw | SuperSocket | pre-cancel | 20/20 | Pass=20 | 0.077 | 2.339 | 7.220 | 0.000 |
| raw | SuperSocket | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | TouchSocket | cancel-inflight | 20/20 | Pass=20 | 0.435 | 1.341 | 1016.804 | 0.000 |
| raw | TouchSocket | deadline | 20/20 | Pass=20 | 137.962 | 141.405 | 1055.558 | 41.405 |
| raw | TouchSocket | disconnect | 20/20 | Pass=20 | 0.153 | 0.845 | 0.029 | 0.000 |
| raw | TouchSocket | late-reply | 0/20 | WrongReply=20 | 0.087 | 0.096 | 81.493 | 0.000 |
| raw | TouchSocket | pre-cancel | 20/20 | Pass=20 | 0.049 | 1.519 | 8.416 | 0.000 |
| raw | TouchSocket | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | TouchSocketWaiting | cancel-inflight | 20/20 | Pass=20 | 0.118 | 1.792 | 1014.641 | 0.000 |
| raw | TouchSocketWaiting | deadline | 20/20 | Pass=20 | 108.378 | 108.526 | 1015.436 | 8.526 |
| raw | TouchSocketWaiting | disconnect | 20/20 | Pass=20 | 0.172 | 1.289 | 0.376 | 0.000 |
| raw | TouchSocketWaiting | late-reply | 0/20 | WrongReply=20 | 0.064 | 0.065 | 2.095 | 0.000 |
| raw | TouchSocketWaiting | pre-cancel | 20/20 | Pass=20 | 0.093 | 1.623 | 8.586 | 0.000 |
| raw | TouchSocketWaiting | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |

## Resources after repeated canceled connections

Full GC and 100ms settle between checkpoints. Process-local measurements include server/harness. Deltas are observations, not proof of leaks or leak freedom.

| Mode | Library | Cycles | managed delta B | private delta B | handle delta | thread delta |
|---|---|---:|---:|---:|---:|---:|
| guarded | DotNet | 100 | 6720 | -3923968 | 1 | 0 |
| guarded | DotNetty | 100 | 3328 | 147456 | 1 | 0 |
| guarded | Kable | 100 | 38856 | 1327104 | 1 | 0 |
| guarded | SuperSocket | 100 | 576 | 733184 | 0 | 0 |
| guarded | TouchSocket | 100 | 5064 | 221184 | -4 | 1 |
| guarded | TouchSocketWaiting | 100 | -5072 | -3571712 | -9 | 0 |
| raw | DotNet | 100 | 8800 | -3141632 | 1 | 0 |
| raw | DotNetty | 100 | -5856 | 372736 | 1 | 0 |
| raw | Kable | 100 | 26216 | 1204224 | 0 | 0 |
| raw | SuperSocket | 100 | 4720 | 856064 | 0 | 0 |
| raw | TouchSocket | 100 | -10640 | -4067328 | -24 | -3 |
| raw | TouchSocketWaiting | 100 | -13032 | -3092480 | -4 | 1 |
