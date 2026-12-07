# Fault comparison observations

raw = existing sample adapters, NOT exhaustive native-library testing. guarded = identical application policy for every library, including Kable. NotTested does not mean failure.

No winner score. SafeRejected preserves correctness by sacrificing reuse; CorrectReply preserves both. Caller cancellation deadline is not native timeout behavior. With 20 samples, p99 is the maximum. Latency excludes disposal, which is recorded separately.

| Mode | Library | Scenario | Pass/tested | Outcomes | p95 ms | p99 ms | max cleanup ms | max deadline overshoot ms |
|---|---|---|---:|---|---:|---:|---:|---:|
| guarded | DotNet | cancel-inflight | 20/20 | Pass=20 | 0.198 | 1.304 | 0.122 | 0.000 |
| guarded | DotNet | deadline | 20/20 | Pass=20 | 170.190 | 173.830 | 1.004 | 73.830 |
| guarded | DotNet | disconnect | 20/20 | Pass=20 | 0.149 | 0.331 | 0.154 | 0.000 |
| guarded | DotNet | late-reply | 20/20 | SafeRejected=20 | 0.234 | 32.808 | 0.165 | 0.000 |
| guarded | DotNet | pre-cancel | 20/20 | Pass=20 | 0.158 | 3.938 | 1.545 | 0.000 |
| guarded | DotNet | queued-disconnect | 20/20 | Pass=20 | 0.634 | 2.024 | 2.812 | 0.000 |
| guarded | DotNetty | cancel-inflight | 20/20 | Pass=20 | 0.665 | 1.686 | 0.718 | 0.000 |
| guarded | DotNetty | deadline | 20/20 | Pass=20 | 119.065 | 120.612 | 0.445 | 20.612 |
| guarded | DotNetty | disconnect | 20/20 | Pass=20 | 0.761 | 2.848 | 0.165 | 0.000 |
| guarded | DotNetty | late-reply | 20/20 | SafeRejected=20 | 0.072 | 0.075 | 0.277 | 0.000 |
| guarded | DotNetty | pre-cancel | 20/20 | Pass=20 | 0.529 | 0.988 | 4.132 | 0.000 |
| guarded | DotNetty | queued-disconnect | 20/20 | Pass=20 | 0.620 | 1.076 | 0.026 | 0.000 |
| guarded | Kable | cancel-inflight | 20/20 | Pass=20 | 14.724 | 14.837 | 0.073 | 0.000 |
| guarded | Kable | deadline | 20/20 | Pass=20 | 123.106 | 124.986 | 0.129 | 24.986 |
| guarded | Kable | disconnect | 20/20 | Pass=20 | 0.375 | 0.921 | 0.138 | 0.000 |
| guarded | Kable | late-reply | 20/20 | SafeRejected=20 | 13.095 | 14.436 | 0.114 | 0.000 |
| guarded | Kable | pre-cancel | 20/20 | Pass=20 | 0.147 | 3.419 | 14.698 | 0.000 |
| guarded | Kable | queued-disconnect | 20/20 | Pass=20 | 0.524 | 1.046 | 0.007 | 0.000 |
| guarded | SuperSocket | cancel-inflight | 20/20 | Pass=20 | 0.118 | 3.248 | 0.569 | 0.000 |
| guarded | SuperSocket | deadline | 20/20 | Pass=20 | 138.501 | 140.289 | 0.684 | 40.289 |
| guarded | SuperSocket | disconnect | 20/20 | Pass=20 | 0.868 | 7.942 | 0.016 | 0.000 |
| guarded | SuperSocket | late-reply | 20/20 | SafeRejected=20 | 0.074 | 0.104 | 0.499 | 0.000 |
| guarded | SuperSocket | pre-cancel | 20/20 | Pass=20 | 0.078 | 5.613 | 12.624 | 0.000 |
| guarded | SuperSocket | queued-disconnect | 20/20 | Pass=20 | 1.179 | 1.502 | 0.008 | 0.000 |
| guarded | TouchSocket | cancel-inflight | 20/20 | Pass=20 | 0.281 | 1.686 | 1029.413 | 0.000 |
| guarded | TouchSocket | deadline | 20/20 | Pass=20 | 110.009 | 119.879 | 1019.412 | 19.879 |
| guarded | TouchSocket | disconnect | 20/20 | Pass=20 | 0.373 | 0.417 | 0.027 | 0.000 |
| guarded | TouchSocket | late-reply | 20/20 | SafeRejected=20 | 0.058 | 0.061 | 0.490 | 0.000 |
| guarded | TouchSocket | pre-cancel | 20/20 | Pass=20 | 0.111 | 3.240 | 16.465 | 0.000 |
| guarded | TouchSocket | queued-disconnect | 20/20 | Pass=20 | 0.340 | 0.689 | 0.016 | 0.000 |
| guarded | TouchSocketWaiting | cancel-inflight | 20/20 | Pass=20 | 0.182 | 2.056 | 1022.417 | 0.000 |
| guarded | TouchSocketWaiting | deadline | 20/20 | Pass=20 | 109.230 | 109.541 | 1015.230 | 9.541 |
| guarded | TouchSocketWaiting | disconnect | 20/20 | Pass=20 | 0.365 | 2.269 | 0.025 | 0.000 |
| guarded | TouchSocketWaiting | late-reply | 20/20 | SafeRejected=20 | 0.076 | 0.104 | 0.394 | 0.000 |
| guarded | TouchSocketWaiting | pre-cancel | 20/20 | Pass=20 | 0.094 | 2.406 | 11.654 | 0.000 |
| guarded | TouchSocketWaiting | queued-disconnect | 20/20 | Pass=20 | 0.508 | 0.736 | 0.016 | 0.000 |
| raw | DotNet | cancel-inflight | 20/20 | Pass=20 | 0.221 | 0.910 | 0.057 | 0.000 |
| raw | DotNet | deadline | 20/20 | Pass=20 | 124.110 | 125.030 | 0.281 | 25.030 |
| raw | DotNet | disconnect | 20/20 | Pass=20 | 0.202 | 0.224 | 0.253 | 0.000 |
| raw | DotNet | late-reply | 0/20 | WrongReply=20 | 0.054 | 0.055 | 0.174 | 0.000 |
| raw | DotNet | pre-cancel | 20/20 | Pass=20 | 0.103 | 2.347 | 0.458 | 0.000 |
| raw | DotNet | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | DotNetty | cancel-inflight | 20/20 | Pass=20 | 0.460 | 0.647 | 1.247 | 0.000 |
| raw | DotNetty | deadline | 20/20 | Pass=20 | 108.682 | 108.766 | 0.593 | 8.766 |
| raw | DotNetty | disconnect | 20/20 | Pass=20 | 0.340 | 2.187 | 0.194 | 0.000 |
| raw | DotNetty | late-reply | 0/20 | WrongReply=20 | 0.044 | 0.066 | 0.200 | 0.000 |
| raw | DotNetty | pre-cancel | 20/20 | Pass=20 | 0.081 | 0.936 | 3.521 | 0.000 |
| raw | DotNetty | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | Kable | cancel-inflight | 20/20 | Pass=20 | 14.529 | 14.792 | 0.102 | 0.000 |
| raw | Kable | deadline | 20/20 | Pass=20 | 124.554 | 126.434 | 0.245 | 26.434 |
| raw | Kable | disconnect | 20/20 | Pass=20 | 0.164 | 0.470 | 0.167 | 0.000 |
| raw | Kable | late-reply | 20/20 | SafeRejected=20 | 11.741 | 14.246 | 0.431 | 0.000 |
| raw | Kable | pre-cancel | 20/20 | Pass=20 | 0.080 | 3.405 | 12.441 | 0.000 |
| raw | Kable | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | SuperSocket | cancel-inflight | 20/20 | Pass=20 | 0.182 | 2.047 | 0.294 | 0.000 |
| raw | SuperSocket | deadline | 20/20 | Pass=20 | 109.438 | 113.594 | 0.815 | 13.594 |
| raw | SuperSocket | disconnect | 20/20 | Pass=20 | 0.777 | 2.078 | 0.012 | 0.000 |
| raw | SuperSocket | late-reply | 0/20 | WrongReply=20 | 0.089 | 0.091 | 0.279 | 0.000 |
| raw | SuperSocket | pre-cancel | 20/20 | Pass=20 | 0.088 | 2.652 | 6.382 | 0.000 |
| raw | SuperSocket | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | TouchSocket | cancel-inflight | 20/20 | Pass=20 | 0.569 | 1.693 | 1021.661 | 0.000 |
| raw | TouchSocket | deadline | 20/20 | Pass=20 | 109.865 | 111.220 | 1030.313 | 11.220 |
| raw | TouchSocket | disconnect | 20/20 | Pass=20 | 0.125 | 0.277 | 0.026 | 0.000 |
| raw | TouchSocket | late-reply | 0/20 | WrongReply=20 | 0.036 | 0.043 | 0.616 | 0.000 |
| raw | TouchSocket | pre-cancel | 20/20 | Pass=20 | 0.082 | 2.062 | 17.348 | 0.000 |
| raw | TouchSocket | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |
| raw | TouchSocketWaiting | cancel-inflight | 20/20 | Pass=20 | 0.162 | 3.846 | 1025.016 | 0.000 |
| raw | TouchSocketWaiting | deadline | 20/20 | Pass=20 | 128.259 | 128.786 | 1032.914 | 28.786 |
| raw | TouchSocketWaiting | disconnect | 20/20 | Pass=20 | 0.353 | 1.650 | 0.026 | 0.000 |
| raw | TouchSocketWaiting | late-reply | 0/20 | WrongReply=20 | 0.055 | 0.061 | 1.944 | 0.000 |
| raw | TouchSocketWaiting | pre-cancel | 20/20 | Pass=20 | 0.085 | 3.893 | 86.390 | 0.000 |
| raw | TouchSocketWaiting | queued-disconnect | 0/0 | NotTested=20 | 0.000 | 0.000 | 0.000 | 0.000 |

## Resources after repeated canceled connections

Full GC and 100ms settle between checkpoints. Process-local measurements include server/harness. Deltas are observations, not proof of leaks or leak freedom.

| Mode | Library | Cycles | managed delta B | private delta B | handle delta | thread delta |
|---|---|---:|---:|---:|---:|---:|
| guarded | DotNet | 100 | 552 | -3600384 | 1 | 0 |
| guarded | DotNetty | 100 | -5624 | -1355776 | 1 | 0 |
| guarded | Kable | 100 | 32048 | -2027520 | 3 | 0 |
| guarded | SuperSocket | 100 | 576 | 765952 | 0 | 0 |
| guarded | TouchSocket | 100 | -5160 | -3993600 | -9 | -1 |
| guarded | TouchSocketWaiting | 100 | -1040 | -3330048 | -9 | 0 |
| raw | DotNet | 100 | 8800 | -3244032 | 2 | 0 |
| raw | DotNetty | 100 | 17968 | 1544192 | 7 | 1 |
| raw | Kable | 100 | 21472 | 1769472 | 1 | 0 |
| raw | SuperSocket | 100 | 576 | 774144 | 0 | 0 |
| raw | TouchSocket | 100 | -2560 | -4239360 | -14 | -1 |
| raw | TouchSocketWaiting | 100 | -15840 | -3014656 | -4 | 0 |
