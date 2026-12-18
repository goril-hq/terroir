# ADR 0003: C# on .NET 11 for the whole core, one native binary per platform

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28. Revised the same day: the user requires tools runnable on any
platform and .NET 11. The first version (PowerShell 7 rules plus a C# spine) is superseded.

**Requirement.** UR-08 (every core and pack tool runs on Windows, Linux and macOS); §15 preferences
(durable workflows, explicit transitions, idempotent operations); ECON-08 (atomic admission);
SEC-07, SEC-08; UR-04 (no local dependency failure); the inventory finding that hooks cost about
half a second per PowerShell start. Installed on 2026-11-28: .NET SDK 11.0.100, runtime 11.0.0.

**Decision.**
- The core and every pack are one **C# program on .NET 11**, `apdlc`, published **self-contained,
  native AOT** for each runtime identifier: `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`,
  `osx-arm64`, `osx-x64`. No runtime is needed on the machine that runs it.
- It holds the spine (work items, approvals, admission and ledgers, audit, kill switch, headless
  runner, control tower) **and the rule engine** the hook dispatcher runs (ADR 0005), and the pack
  tools as subcommands (for example `apdlc ado create-items`, `apdlc tfvc checkin`).
- **The existing PowerShell guards are ported by parity.** Their harness cases (about 570 command or
  edit samples with an expected verdict) are extracted into platform-neutral test vectors (JSON).
  Each C# rule passes every vector of its guard before the guard is retired on the first Project;
  vectors that encode Windows-only syntax are kept, tagged by shell, and new vectors are added for
  POSIX shells.
- Paths, processes and environment go through one platform layer (`System.IO.Path`, process APIs,
  per-OS data directories); no backslash literal, `tasklist`, WMI or registry call in core code.
- PowerShell remains **only in Project layers** that need it (a Windows-only Project keeps its own
  scripts) and in the old guards until their parity is proven.
- Tests in xUnit, run on every supported OS the test matrix covers (ADR 0008).

**Alternatives.**
1. PowerShell 7 rules plus a C# spine (the first version): `pwsh` is cross-platform but must be
   pinned on every OS, the guards are Windows-shaped, and each hook pays a PowerShell start.
2. Keep everything in PowerShell 7.
3. Rust or Go for a single static binary.
4. TypeScript on Node or Bun, close to Claude Code's own ecosystem.

**Trade-offs.**
- For: one language and one binary per platform; native start-up in tens of milliseconds, which
  removes the hook latency problem; transactions, types, a real web stack; C# and xUnit are the
  user's stack.
- Against: the port of the remote-writes engine (about 1,550 lines of shell analysis) is real work;
  parity vectors make it safe but not free. Native AOT restricts reflection, so libraries are chosen
  for AOT compatibility (`Microsoft.Data.Sqlite`, `System.Text.Json` source generation, ASP.NET Core
  minimal APIs with the AOT template).
- .NET 11 is a standard-term release (24 months of support); .NET 12 will be the next long-term one.

**Costs.** None in money. One build per runtime identifier in the release process (ADR 0008).

**Security and privacy.** The binary holds no provider credential. It reads and writes only the data
root and the Project paths it is given.

**Migration.** I0 extracts the vectors and builds the skeleton; I1 ports the rules guard by guard,
the old hook stays registered on the first Project until its rule passes every vector.

**Reason.** The cross-platform requirement turns the two-language design into a liability; one
native binary meets portability, latency and sandboxing at once.

**Revisit when.** .NET 12 (long-term support) is released: move to it within its first quarter.
