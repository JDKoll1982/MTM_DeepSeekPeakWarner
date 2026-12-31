<!--
Sync Impact Report
==================
Version change: unfilled template (no version) -> 1.0.0 (initial adoption)
Modified principles: all placeholder principles replaced with project-specific principles:
  I. Peak Windows Are Computed in UTC
  II. Local-Only, Privacy-Preserving Operation
  III. Tray-First Lifecycle
  IV. Minimal WinUI 3 Platform Surface
  V. Testable Core Logic and Verified Builds
Added sections: Core Principles, Platform Constraints, Development Workflow, Governance
Removed sections: none (template placeholders only)
Templates requiring updates: none; dependent templates read this file at runtime
Follow-up TODOs: none
-->

# DeepSeek Peak Warner Constitution

This constitution governs DeepSeek Peak Warner, a local Windows tray application that warns when
VS Code is open during DeepSeek's peak pricing windows. It applies to every spec, plan, task, and
code change in this repository.

## Core Principles

### I. Peak Windows Are Computed in UTC (NON-NEGOTIABLE)

All peak-window arithmetic MUST be performed in UTC. The defined windows are 01:00-04:00 UTC and
06:00-10:00 UTC, Monday through Friday; Saturday and Sunday are always off-peak. Local time MUST
be used only at the presentation boundary (status text, tray tooltip, notification text, and the
display values for when a peak window ends or starts).

- Pure calculations MUST accept a UTC `DateTime` argument instead of reading `DateTime.UtcNow`
  directly, so boundaries remain testable without clock control.
- Daylight saving MUST stay automatic through UTC conversion. The code MUST NOT hardcode a local
  offset such as CST or CDT.
- A peak window MUST be inclusive of its start hour and exclusive of its end hour. Any change to
  window hours, days, or pricing MUST be treated as a behavior change and covered by boundary
  tests.
- Chinese public holidays are out of scope until a tracked holiday calendar is introduced; the UI
  MUST NOT claim they are handled.

Rationale: DeepSeek defines pricing in UTC. Local-time shortcuts reintroduce DST defects and shift
the warning by an hour twice a year.

### II. Local-Only, Privacy-Preserving Operation

The application MUST operate fully offline and MUST NOT transmit data to any third party.

- No network calls, telemetry, analytics, crash reporting, or auto-update endpoints.
- No credential, token, or user-content storage.
- System access MUST be limited to the per-user Run key
  (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `DeepSeekPeakWarner`) for the startup
  toggle, and to process-name inspection (`Code`) for VS Code detection.
- Any proposed dependency that would contact a network endpoint MUST be rejected.

Rationale: The app observes developer activity and must remain a trustworthy, self-contained
utility.

### III. Tray-First Lifecycle

The app is a background tray resident whose window is shown on demand.

- On launch the process MUST start hidden to the tray, with the tray icon and timer loaded even
  while the window is hidden.
- Closing the window MUST hide it to the tray. Only the explicit Exit action MAY terminate the
  process.
- Exit MUST stop the timer, dispose the tray icon, and close the window.
- The status check MUST run once at startup and then on a 60-second timer. Notifications MUST
  respect a 30-minute cooldown so a single peak window does not re-notify on every tick.
- A warning notification MUST appear only while peak is active, VS Code is running, and the warn
  toggle is on.

Rationale: A monitoring utility that steals focus or exits when its window closes fails its
purpose.

### IV. Minimal WinUI 3 Platform Surface

The app MUST remain a single WinUI 3 project targeting `net10.0-windows10.0.19041.0`, x64,
unpackaged, with a self-contained Windows App SDK.

- Third-party packages MUST be justified in the plan and limited to capabilities WinUI 3 does not
  provide natively. The current dependency set is `Microsoft.WindowsAppSDK` and
  `H.NotifyIcon.WinUI`.
- UI changes MUST follow the repository's WinUI 3 scaling guidance: resolution-independent layout
  that adapts to display scaling, and text that wraps rather than clips.
- User-facing text MUST state the pricing facts accurately: windows in local time, the daylight
  saving shift, and whether VS Code is open.

Rationale: This is a small utility; every added framework or layer increases startup cost and
maintenance burden.

### V. Testable Core Logic and Verified Builds

Time logic MUST remain separate from UI so it can be verified without an interactive desktop.

- Peak-window logic MUST have automated tests covering each boundary (start inclusive, end
  exclusive), the gap between the two windows, weekend days, and next-peak calculation across day
  and weekend boundaries.
- Tests MUST be placed in the existing test project when one exists. Creating a test project MUST
  be recorded as a task in the plan.
- A change is complete only after `dotnet build DeepSeekPeakWarner.csproj` succeeds for x64 and the
  tests covering the changed logic pass.

Rationale: The clock is the product; a boundary error directly produces a wrong price warning.

## Platform Constraints

- Target framework: `net10.0-windows10.0.19041.0`; minimum `10.0.17763.0`; platform and runtime
  identifier x64 (`win-x64`).
- Stack: WinUI 3 via Windows App SDK 2.7.0, `H.NotifyIcon.WinUI` 2.1.0, C# latest with nullable
  reference types and implicit usings enabled.
- Root namespace: `DeepSeekPeakWarner`.
- Distribution is a self-contained, unpackaged (`WindowsPackageType=None`) executable; MSIX
  packaging is not required.
- Monitoring inputs: the system UTC clock, the process list, and the per-user Run registry key.

## Development Workflow

- Specs, plans, and tasks live under `specs/` and are produced through the Spec Kit commands. The
  constitution is the first gate every plan must pass.
- Every plan MUST include a Constitution Check that addresses each Core Principle and records how
  the change satisfies or avoids it.
- `Service_PeakTime` MUST stay free of UI and ambient-clock side effects in its pure methods; UI
  behavior stays in `MainWindow`.
- Behavioral changes require building the project and running the tests that cover the affected
  logic.
- Complexity MUST be justified: extend existing classes before adding new layers or projects.

## Governance

- This constitution supersedes ad-hoc practices. When a change conflicts with it, either change
  the approach or amend the constitution first.
- Amendments require a written proposal in the change description, a version bump per the policy
  below, and an updated Sync Impact Report. The temporary report comment is removed before the
  amended constitution is committed.
- Versioning follows semantic versioning:
  - MAJOR: removal of, or incompatible redefinition of, a principle or governance rule.
  - MINOR: a new principle or section, or materially expanded guidance.
  - PATCH: clarifications, wording, or typo fixes with no semantic change.
- Every plan, task list, and pull request MUST verify compliance with the Core Principles;
  unresolved violations block completion.
- Runtime guidance: follow the repository's WinUI 3 scaling conventions for XAML changes and the
  Markdown style conventions for documentation.

**Version**: 1.0.0 | **Ratified**: 2026-12-31 | **Last Amended**: 2026-12-31
