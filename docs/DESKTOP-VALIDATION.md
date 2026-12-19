# Desktop validation

## Scheduler microbenchmark

Windows amd64, Intel Core i9-11900KF, Go 1.27.4. Baseline is upstream commit
`2b333a3ad820996ba337588adfa8f7259a45baec` with the same benchmark copied into an isolated worktree.
Three runs per case, using two links and automatic weighting. Each operation acquires and releases
a scheduling slot. Existing TCP flows are idle and sampled before timing.

| Retained idle flows | Upstream ns/op (3 runs) | Desktop branch ns/op (3 runs) | Upstream allocations | Desktop allocations |
| --- | --- | --- | --- | --- |
| 0 | 89.66 / 105.9 / 128.0 | 80.79 / 79.46 / 82.02 | 24 B, 2 allocs/op | 0 B, 0 allocs/op |
| 1,000 | 7814 / 8124 / 6790 | 80.75 / 91.65 / 78.76 | 24 B, 2 allocs/op | 0 B, 0 allocs/op |
| 20,000 | 155578 / 187248 / 158031 | 83.26 / 82.19 / 80.52 | 24 B, 2 allocs/op | 0 B, 0 allocs/op |

The desktop numbers above are the 0.4.1 adaptive scheduler. With known reference capacities and
learned transfer history, `BenchmarkAcquireCompletionForecast` took 283.0 / 238.7 / 243.3 ns/op,
with zero allocations. The unknown-capacity cases above use exploration instead of a completion forecast.

This measures new-flow selection, not overall application throughput, total CPU use, or ISP speed.
The improvement removes a per-new-flow scan and temporary tier slices. Activity sampling still
scans retained flows once per tick. Internet throughput and physical-link failover need validation
with two independent uplinks and elevated TUN mode.

## Automated coverage

- Existing engine, relay, state, tray, TUN and update tests.
- Primary, backup, excluded, strict pin and fallback routing; quota enforcement; latency and metered presets.
- Cached busy accounting, stale probes after DHCP, recreated interface indexes, IPv6 policy coverage.
- UDP load accounting, admission limits and exactly-once release; shorter plain-DNS deadlines.
- Independent download/upload weights, manual reference capacities, blocked/down links and speed limits.
- Heavy transfers on fast spare capacity, saturated-link spillover, small pending work and traffic from other apps.
- Bounded transfer history, direction learning, reset, same-address cache restore and stale-cache rejection.
- Real TCP request half-close followed by a response: the response still contributes to load and training.
- Live Windows TCP and UDP process ownership and full executable-path rule matching.
- Actual loopback outbound sockets pinned to the selected source address, including TUN proxy integration.
- Billing periods, counter resets, saved usage and settings after restart.
- API authentication, browser Origin rejection, invalid settings, session lifecycle and report redaction.

## Desktop UI checks

The native WPF interface was inspected on real adapter data in inspect mode, including dashboard,
adapter settings, app discovery and diagnostics. Per-link HTTP diagnostics succeeded on both detected adapters.
The standard diagnostic ZIP was generated and its entries inspected.

The original low-contrast navigation hover has been replaced by explicit control templates.
`dotnet run --project desktop/NetMerge.Desktop.Checks -c Release` passes 14 contrast and control checks:
normal hover 12.16:1, pressed 10.93:1, selected/action gradient 5.37:1–6.78:1, disabled action 4.56:1.
The templates also preserve dropdown selection and inherited navigation-label colors.

The 0.4.1 binary was then started in elevated TUN mode with both physical adapters reporting up.
The authenticated live API reported `merging`, balancing version 2, 16 logical CPUs and 16 parallel
CPU execution slots. Reference capacities were 100/100 Mbps and 60/10 Mbps; diagnostics displayed
download weights 1/0.6 and upload weights 1/0.1, WPF rendering Tier 2, changing headroom and a
growing workload history (27 endpoint models in one observed snapshot). Both links received new
assignments. Settings and monthly usage were retained across the upgrade. This confirms live
activation and telemetry, not a measured improvement in combined WAN speed.

## Limits of validation

Loopback tests do not reproduce the behavior of two physical uplinks, captive portals, every VPN,
or ISP billing counters. GUI inspection uses real adapter counters in `--inspect` mode, which does
not install a virtual adapter or change the computer's routes.

## CPU and GPU evaluation

The production Go service sets `GOMAXPROCS` to `runtime.NumCPU()`: this machine exposes 16 logical CPUs.
This permits parallel relaying, probing and control work; it does not reserve all cores or run idle work.
The WPF rendering tier is shown in diagnostics. No CUDA dependency is added to the application.

An optional development benchmark (`scripts/benchmark-routing-device.py`) evaluated the same
completion-time tensor formula using installed PyTorch 2.10.0+cu126 on CPU (8 threads) and RTX 3070:

| Candidate links | CPU, microseconds | CUDA resident inputs | CUDA transfers and result retrieval |
| --- | --- | --- | --- |
| 2 | 50.43 | 199.53 | 273.55 |
| 32,768 | 377.90 | 255.60 | 444.18 |

These are PyTorch-versus-PyTorch timings, not a direct Go-versus-CUDA comparison or WAN speed test.
For two adapters, launch and transfer overhead exceeds useful GPU computation, so live routing uses
scalar CPU arithmetic. GPU rendering remains available through WPF. Internet throughput must be
compared separately with the same test server and repeated single-link/combined runs.

## Desktop 0.4.2 usability and installer validation

- All Go tests and Windows/Linux `go vet` passed. Added bounded download/upload accounting,
  cancellation and server-error cases, preserved quotas and app-rule deletion after calibration/restart.
- A live Windows socket-owner test confirms that deleting a saved rule removes its pin from the
  next routing decision; existing established sockets retain their route.
- The WPF checks now cover 38 contrast/control/state cases, including scroll chaining from a short
  table and from the end of a long table, loading visibility, calibration value notification, private
  editor identity and correct one-link/two-link/standby status text.
- Glass secondary text passed at 5.42:1 or higher on the tested black, white, blue and red backgrounds.
- Real-window inspection confirmed Desktop Acrylic, simplified headings, wheel scrolling over a table,
  a skippable first-run measurement panel and immediate connection loading feedback. The first-run
  skip was persisted and the measurement byte counter remained zero. Communication resumed afterward.
- The per-user installer was installed into a fresh, verified workspace directory. Installed GUI,
  engine and driver hashes matched the payload; uninstall registration was present in HKCU.
  Uninstall succeeded, removed its registration and preserved the production settings file byte-for-byte.
- The optional `NETMERGE_LIVE_CALIBRATION` test explicitly selected Ethernet 4 and successfully sent
  1,310,720 payload bytes against the real Cloudflare endpoints with no settings saved. This small
  smoke test verifies native client/adapter connectivity, not maximum ISP speed.
- The full 80 MB native measurement then completed and saved 79.5 Mbps download / 93.8 Mbps upload
  for Ethernet 4 in one observed run. A separate real-window cancellation stopped after 59,417,783
  payload bytes, preserved the previous 92.2/94.47 Mbps references and returned the controls to idle.
  These figures reflect that endpoint and current competing traffic, not guaranteed circuit capacity.
- Large native requests received HTTP 403 from the endpoint. Requests are now split into at most
  1 MB each without increasing the total budget; a regression server refuses larger requests.
- Windows engine launch runs off the UI dispatcher with a bounded wait, keeping the interface
  responsive even when the shell delays startup. The updated engine resumed communication.

The installer is unsigned. Installer tests used the same script with the release payload; publishing
to GitHub and code-signing are not performed by these local build scripts.
