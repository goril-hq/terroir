# ADR 0008: Distribution as a pinned container image, native binary as fallback

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28. Revised twice the same day: any platform and .NET 11 (UR-08), then
container-first (UR-09, ADR 0011). The host-toolchain versions are superseded.

Amended 2026-11-28 (decision log): the base images are pinned by digest in the `Dockerfile`
itself, where Dependabot proposes new digests; `versions.json` keeps only what the `Dockerfile`
cannot pin, starting with ccusage.

**Requirement.** UR-04 (no local dependency failure, easy reinstallation), UR-08 (Windows, Linux,
macOS), UR-09 (nothing installed on the host beyond Docker and Claude Code), the user's rule 5
(machine-wide changes only through something he runs), I07 of the first Project (backups).

**Decision.**
- **Primary: one container image** (ADR 0011), built from `Dockerfile` in this repository,
  multi-stage: the .NET 11 SDK image builds `apdlc` native AOT, the final stage is a minimal
  runtime-dependencies image holding `apdlc` and the pinned Linux `ccusage`. Images for
  `linux/amd64` and `linux/arm64`. Every base image and binary is pinned by digest or SHA-256 in
  `versions.json`; ccusage runs with `--offline` and `DO_NOT_TRACK=1`.
- **On the host**, only what the user runs or already has:
  - `compose.yaml` (ports on `127.0.0.1`, the mounts of ADR 0011, a restart policy);
  - the plugin registration in Claude Code's user settings, done once by the user with the command
    the container prints (`claude plugin marketplace add <repository path>` and enabling the core
    plugin), since writing user settings from a container would reach outside its mounts;
  - nothing else: no PATH change, no runtime, no package.
- **Lifecycle commands**, all inside the container: `apdlc doctor` (image digest, mounts, path map,
  hook reachability from the host, each Project), `apdlc backup` (data root and Projects without a
  remote, to a host folder mounted for it), `apdlc uninstall-hint` (prints the host-side steps).
  Reinstall: `docker compose down`, then `up` on the pinned digest. Roll back: the previous digest.
- **Data root on the host** (ADR 0004), bind-mounted, so backups and deleting a client's data never
  depend on the container. Default per OS: `%LOCALAPPDATA%\apdlc\data` (Windows),
  `$XDG_DATA_HOME/apdlc/data` (Linux), `~/Library/Application Support/apdlc/data` (macOS);
  `APDLC_DATA` overrides it.
- **Fallback: the native binary** (ADR 0003) for a machine without Docker, built from the same code
  for every runtime identifier, serving the same endpoints from the host. It is an install on the
  metal and is documented as the exception.
- **Building** needs the .NET 11 SDK only for development (installed: 11.0.100); a user who runs the
  system needs Docker only.
- **Clean-machine test matrix**: the image on Docker Desktop for Windows and on a Linux host or VM;
  the native fallback in Windows Sandbox; macOS untested until a Mac or a hosted runner is
  available, and said so in `doctor` output and the docs.

**Alternatives.**
1. Native binary as the primary distribution (this ADR's second version): an install on the metal.
2. PowerShell scripts with a portable `pwsh` (first version).
3. Package managers (winget, Homebrew, apt).

**Trade-offs.**
- For: the host stays clean; upgrade and rollback are a digest; the same image everywhere.
- Against: Docker must run (ADR 0011); two images and six fallback binaries per release to build and
  pin; macOS coverage depends on hardware the user does not have.

**Costs.** Docker Desktop's licence depends on the company size (to check); otherwise none.

**Security and privacy.** Pinned digests and hashes; no secret in the image or compose file; ccusage
offline with telemetry off; Docker Desktop telemetry to switch off.

**Migration.** I0.

**Reason.** The user's requirement of nothing on the metal, with a fallback that keeps the system
usable where Docker is not allowed.

**Revisit when.** Docker Desktop is refused (licence, resources) on a machine: the fallback becomes
the primary there.
