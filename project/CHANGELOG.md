# Changelog

## Unreleased

- 0.5.2 protects settings against stale writes on both platforms. macOS
  preserves unreadable backups, handles large extension fields and counts
  cached samples only once in peak history. Windows resets peaks when the
  monitored device selection changes, relearns a raised battery limit and
  discards nonfinite saved coordinates and invalid DPI values.

- 0.5.1 keeps the macOS CPU peak across brief warmups and handles malformed
  Unicode in settings on both platforms. Windows preserves newer backups
  and disconnected disk selections, separates peaks across disks, and resumes
  charge limit learning after a reset. Clock changes no longer stall GPU or
  disk retries or mix old battery samples into new time estimates.
  On macOS, opening or closing the process details right after a sample no
  longer computes rates over a few milliseconds (spikes in CPU and network
  values and their MAX); requests within 0.4 seconds reuse the previous
  result. One delayed update no longer restarts the rates, the network MAX
  survives a brief warmup like the CPU peak, and the bundle disables App Nap.
  **Compatibility:** macOS settings are saved as format 2. 0.4.0 and earlier
  treat it as a newer file, keep it unchanged and run with defaults instead
  of dropping the unit, interval and row settings.

- 0.5.0 adds selectable network units, a 0.5–5 second sampling interval and
  individual CPU, MEM, GPU and NET rows to both macOS layouts. The app and
  SensorHost use protocol v4 and must be updated together. Windows版は機能変更なし。

- 0.4.0 lets the Windows widget scale go down to 50% (previously 75%) in both
  the standard and reduced widths; the upper limit stays at 200% and the
  default at 100%. The settings window rejects values outside 50–200% with a
  message that names the range, and reports update-interval errors separately.
  CPU, MEM, GPU and DISK peak markers stay at least one physical pixel wide
  below 100%. The settings format and schema version are unchanged.
  **Compatibility:** 0.3.x clamps a saved scale below 75% to 75% when it loads
  the file, and it can save settings on its own (layer fallback, battery
  learning). Starting an older build therefore may rewrite a 50–74% scale to
  75%. The macOS evaluation build keeps its own 50–150% scale setting.

- 0.3.5 computes Windows high-load process rates from the monotonic timer, so
  a wall-clock change no longer turns their CPU and I/O rates into `N/A`. An
  unreadable settings file (for example, denied by its ACL) now falls back to
  the backup or defaults instead of stopping the app at startup. The root
  installer BAT asks `dotnet` to resolve `project\global.json` before
  rebuilding, so an SDK that the build would reject is reported up front.

- 0.3.4 restarts the Windows recent peaks when the system clock moves
  backward; they previously stayed frozen for the length of the jump. A
  process that starts using the GPU no longer turns the Windows GPU row into
  `--` for one sample: only its new counter waits for a baseline, and the
  whole source warms up again only when no established counter remains.

- 0.3.3 recovers interrupted Windows updates, corrects GPU power attribution,
  keeps disk samples tied to the selected disk, and expires recent peaks during
  collection outages. Settings recovery handles a missing primary on Windows
  and protects future-version backups on macOS. The installer test bootstrap
  now runs on Windows PowerShell 5.1.

- 0.3.2 makes Windows CPU utilization read
  `Processor Information(_Total)\% Processor Time` (share of non-idle time)
  first and use `% Processor Utility` only when Time cannot be read; when
  neither is available the row shows `N/A`. Utility scales work by the
  current-to-nominal performance ratio, so a CPU held at 25% performance
  showed about 25% while it was saturated. Values now differ from 0.3.1
  under boost or performance limits, and recent peaks follow the new value.
  Settings, the SensorHost protocol and the macOS sampler are unchanged.

- 0.3.1 protects unmanaged files and verified backups during Windows updates,
  preserves recovered settings and future schemas, and localizes PDH wildcard queries.
  macOS now displays the actual login registration for protected settings, filters
  network interfaces before applying the protocol limit, and bundles the MIT license.

- Bumped the product version to 0.3.0. The macOS app adds manual sensor
  reconnection, single-instance locking and explicit settings recovery.
- Fixed repeated screen-change subscriptions and retained the full width of
  native network byte counters. SensorHost protocol 3 carries metric
  unavailability reasons and requests process details only while visible.

- Added common version information and copying to Windows WPF and macOS
  Avalonia settings. The 0.2.0 update synchronized the product version across OS/architectures;
  Git identity, dirty state and UTC build time are embedded at compilation.
  macOS bundle versions are generated from Directory.Build.props, and the
  Windows publish step rejects an executable whose VERSIONINFO differs.

- Protected Use current position from capturing a mismatched native frame;
  it preserves the placement draft until size verification succeeds.
  Per-monitor diagnostic entries now include physical bounds, work areas and
  independently measured effective DPI, with unavailable values marked
  explicitly. Added full bitmap comparisons after synthetic DPI frame repair
  for standard/reduced layouts, UI scales and edge-fade backgrounds.
  Physical display-connect acceptance and installed-build updates remain pending.

- Fixed the Windows widget keeping a 100%-sized native frame after a display
  was connected, which clipped the 175%-scaled CPU, memory, and other rows.
  A `WM_DPICHANGED` whose suggested rectangle still has the previous DPI's
  pixel size leaves WPF at the new DPI with an unchanged `Width`, so the
  existing position correction reported success for a frame that was inside
  the work area but too small. Each placement attempt now synchronizes the
  native size with the size derived from the appearance settings (WPF size
  first, then an exact pixel size through a separate size-only API) at a
  confirmed window DPI, and succeeds only when size and position both match.
  The split background now follows the information window's native pixel
  rectangle. Captures from a mismatched frame are not saved. Opt-in
  diagnostics now record placement geometry, DPI, monitor device names, and
  the arrival order of DPI/size notifications through an allowlisted detail
  field; other exception messages are still not written.
- Fixed the Windows network speed being reported several times too high.
  `GetIfTable2` also returns NDIS filter / intermediate-driver rows that carry
  the same traffic as the physical adapter, and the automatic mode summed every
  Up row; on the affected machine the total was exactly 7x the physical
  adapter. The automatic mode now sums only hardware interfaces that are not
  NDIS filters (`InterfaceAndOperStatusFlags`), decided on every sample, and
  falls back to all non-filter rows when no Up hardware interface exists.
  Rows that stay in the table keep their rate state when the selection
  switches. Explicitly selected adapter LUIDs are still summed as specified.
  Remaining limits (overlapping non-filter rows in the fallback mode,
  hardware-flag-less adapters such as Bluetooth PAN) are documented in the
  README and `docs/adr/001-metrics.md`.
- Excluded `tests/integration/Mac/` from the Windows integration test project
  so that it builds; that folder has its own project.
- Fixed the object-initializer formatting that made
  `dotnet format --verify-no-changes` fail in the Avalonia app and the Mac
  sensor host.
- Added headless tests for the Avalonia main window (context-menu actions,
  detail windows, live timer, screen changes, diagnostic logging) so that
  `App.Avalonia.Tests` meets its 90% line-coverage gate on Windows. The
  coverage script now excludes the Avalonia process entry point
  (`Program.cs`); the macOS-only branches are still measured only on macOS.
  `Program.Diagnostics` gained an internal setter so tests can redirect the
  log away from the user profile.
- Made two tests independent of the machine they run on: the PDH CPU counter
  integration test now collects again until PDH returns a valid sample (about
  one read in five was transiently invalid), and the Mac path provider test
  no longer assumes that a non-macOS host has no home directory.
- Fixed the settings window (and the high-load-processes window) sinking
  behind other applications when the widget's layer mode is "デスクトップ上"
  (`OnDesktop`/BottomMost). The settings window is owned by the widget, and
  the widget's periodic BottomMost repair was pulling its owned dialog down
  with it every two seconds. The settings dialog now suspends the widget's
  layer repair for the duration it is open — tracked by reason, so an
  overlapping session lock/unlock does not resume repair early — and the
  high-load-processes window is no longer owned by the widget at all.
- Rebuild now derives the portable output and installer payload from one
  single-file publish contract.
- Installer payloads use schema v2, include explicit layout and publish
  contract metadata, and reject loose runtime files.
- Canonical payload replacement is staged and transactional: a cross-session
  payload lock, pending transaction marker, payload-first promotion, and
  portable-output rollback prevent an old ZIP from being reused silently.
- The root launcher no longer performs an unprotected payload existence check;
  payload validation and copying are performed by the installer while holding
  the payload lock.
