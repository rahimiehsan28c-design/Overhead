# Overhead

Low-overhead Windows hardware monitor, read-only overclocking telemetry, and pre-game resource optimizer. C# / .NET 8 / WPF / MVVM. Fully offline, no telemetry, no background service.

## Architecture
| Layer | Source |
|---|---|
| CPU/GPU sensors (temps, clocks, loads, power, fan RPM, GDDR6X junction) | LibreHardwareMonitorLib 0.9.3 |
| NVIDIA VRAM total/used/free, power limit, perf-cap (throttle) reasons, PCIe link, fan % | NVML (`nvml.dll`, P/Invoke) |
| Per-process dedicated/shared GPU memory, per-process GPU engine %, adapter shared usage | Windows `GPU Process Memory` / `GPU Engine` / `GPU Adapter Memory` performance counters |
| RAM, commit, cache | `GetPerformanceInfo` (psapi) |
| Process identity, CPU time, I/O, critical flag | `OpenProcess(QUERY_LIMITED)`, `QueryFullProcessImageName`, `GetProcessTimes`, `GetProcessIoCounters`, `IsProcessCritical` |
| UI | WPF, CommunityToolkit.Mvvm, custom lightweight `Sparkline` (no chart library) |

## Build
Requires the .NET 8 SDK.
```
.\build.ps1
```
Runs the tests, then writes `publish\Overhead.exe` (self-contained, single file) and `Overhead-portable-win-x64.zip`. Or open `Overhead.sln` in Visual Studio 2022. Settings are stored in `%AppData%\Overhead\settings.json`.

Overhead works with any game. Each game gets its own profile.

## Shortcuts
- **Ctrl+Shift+O** shows or hides the main window. **Ctrl+Shift+P** toggles the compact overlay: a small always-on-top strip showing FPS, 1% low, GPU busy, CPU/GPU load, temperatures, VRAM and the current verdict. Both shortcuts can be changed in Settings, and neither takes focus from the game.
- The Dashboard's per-thread heatmap shows every logical processor over time. One thread that stays red while the others are cool means a main-thread CPU limit.

## Using the Game Optimizer
1. Settings › Game Profiles: set the game or launcher path and any arguments. You can leave **game process name** empty: after Optimize & Launch, Overhead detects the new process using the most VRAM and asks to save it. "Detect running game" does the same while a game is already running. Save.
2. Game Optimizer: rows sort by dedicated VRAM. Click **Select recommended** or tick rows yourself. Red rows cannot be selected.
3. **OPTIMIZE SELECTED**: you confirm first, then a graceful close is requested. Apps that refuse get a separate force-close prompt. Exits are verified by PID + start time + path, then a before/after table is shown.
4. **OPTIMIZE & LAUNCH** does the same, waits for the profile delay, then starts the launcher. While the game runs: tray, ≥5 s polling, no process scans. A summary appears when it exits.
5. **Restore Closed Apps** reopens the executables. Unsaved documents and previous state are not restored.

Safety classification uses the critical-process flag, session 0, executable path (Windows dir, NVIDIA/Defender/Realtek), whether identity can be verified, your protected list, and the active profile's game/launcher. Names only decide between green and yellow. Protected rules always override the allowlist.

## Administrator privileges
Overhead runs as a standard user (`asInvoker`). Running elevated (Settings › Restart as administrator) is needed for:
- CPU package temperature/power/voltage on some systems (LibreHardwareMonitor's kernel driver)
- Reading the path of, and closing, elevated or other users' processes (otherwise they are shown red: "identity cannot be verified")

Start with Windows uses HKCU and does not need admin.

## Sensor limitations (shown as "Unavailable", with tooltips)
- Intel thermal/power-limit throttle flags, PL1/PL2, effective clock: not exposed by LibreHardwareMonitor 0.9.x.
- GPU core voltage and applied clock/memory offsets: not exposed by NVML on GeForce. Use MSI Afterburner (button provided).
- Memory frequency/timings: needs SPD/driver access, not implemented.
- The game's DXGI memory budget: budgets are per-process. Querying from Overhead would return Overhead's own budget, so it is not shown.
- Shared GPU memory max is shown as ½ installed RAM (the Windows default), not read from the driver.
- Per-process GPU memory comes from Windows' own accounting. It is an estimate, and shared allocations can be attributed to more than one process.

## Frame telemetry & bottleneck detection (Performance tab)
Download the **PresentMon 2.x console** exe from github.com/GameTechDev/PresentMon and set its path in Settings. Overhead does not download it for you. PresentMon reads Windows event tracing and injects nothing into the game. It needs admin rights or membership in the "Performance Log Users" group (log out and back in after joining).
- Shows average FPS, rendered FPS (excludes frame-generation frames when PresentMon reports FrameType), 1% low, frame time, GPU busy time, spikes, and a frame-time graph.
- **Verdict:** GPU busy ≥90% of frame time in most frames → GPU-bound. GPU idle much of each frame → CPU/engine-bound. Frame-time spikes during shared-memory growth → VRAM overflow.
- **A/B benchmarks:** record the same route before and after each change. Deltas are shown against the first run, and differences under 3% are flagged as noise.

## Setup checklist
These checks are read-only: XMP (DDR5 above 4800 MT/s), dual channel, Resizable BAR (NVML BAR1 > 256 MB), HAGS, Game Mode, PCIe link, driver, power plan, disk space and overlays. There are also manual items (BIOS, memory stability test, NVCP, DLSS/textures, undervolt, fan curves), and your ticks are saved.

## Remaining limitations
- **VODKA log integration is not implemented.** The log format is unknown and could not be verified.
- Process trees are not shown. "Group by application" groups processes by executable name instead.
- Session history is held in memory (30 min ring). Auto-logging writes CSV in batches of about 16 KB.
- Hardware-dependent features have not been verified on the target hardware (i5-12400F / RTX 3070 Ti / B760M). Use Settings › Diagnostics › Scan sensors to see exactly what your machine exposes.

## License
MIT. See [LICENSE](LICENSE).
