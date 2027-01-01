# Aurorix desktop performance baseline

This benchmark records a repeatable WinForms screenshot-navigation scenario before and after the Settings/UI performance work. It is a CI reference measurement, not a substitute for validation on the target 8 GB Windows 10 PC.

## Environment and method

Both runs used a GitHub-hosted Windows runner with:

- Windows: `Microsoft Windows NT 10.0.26100.0`
- .NET runtime: `10.0.16`
- Installed RAM: `16,384 MiB`
- Scenario: one GameData title, 20 BC3 screenshots at 320×180, and 30 screenshot-tab navigation cycles with screenshot slot 8 selected.
- Measurements: MainForm startup, GameData title-ID folder enumeration, cold screenshot load, cached tab-navigation median/P95, working set, private bytes, managed heap, and GDI/USER object counts.

Baseline source commit: `0fb0b2f91f13772e9da62e4c4867cb39bf9f1630`  
Updated PR branch head: `a857c535d4708a89354b6e3b1ef787ed61fc0e30`  
The updated CI run checked out merge ref `c5230d1b38c9df776acda972da56959ac95052e9`.

Runs:
- [Baseline Windows run](https://github.com/mamamiagit/Aurorix/actions/runs/53177946748)
- [Updated Windows run](https://github.com/mamamiagit/Aurorix/actions/runs/53179879695)

## Results

| Metric | Baseline | Updated |
|---|---:|---:|
| MainForm startup | 1,245.45 ms | 764.16 ms |
| GameData title-ID folder enumeration | 1.61 ms | 0.33 ms |
| Cold screenshot load | 43.47 ms | 29.10 ms |
| Cached screenshot-tab navigation median | 28.97 ms | 21.37 ms |
| Cached screenshot-tab navigation P95 | 34.16 ms | 25.23 ms |
| Selected screenshot index after 30 cycles | 0 | 7 |
| GDI objects before → after | 253 → 253 | 267 → 267 |
| USER objects before → after | 68 → 67 | 74 → 73 |
| Working set before → after | 156.73 → 148.20 MiB | 227.95 → 229.99 MiB |
| Private bytes before → after | 75.72 → 65.29 MiB | 131.61 → 133.22 MiB |
| Managed heap before → after | 8.14 → 8.21 MiB | 14.68 → 17.95 MiB |

## Interpretation and limits

The updated run measured lower startup, cold-load, and cached-navigation times in this pair of runs. Cached-navigation median and P95 were approximately 26% lower. Treat these values as directional only: this is one baseline run and one updated run on separate hosted processes, not a statistically controlled benchmark.

The directly verified behavior change is that the selected screenshot slot remains at index 7 after repeated tab navigation; the baseline returned to index 0. GDI object counts did not grow during the 30-cycle scenario in either run. Absolute memory snapshots differ between the two processes and should not be interpreted as a memory reduction or increase caused by the code change.

The hosted runner had 16 GB RAM. The target 8 GB Windows 10 machine has not been measured here; repeat this benchmark on that hardware before making a target-device performance claim.
