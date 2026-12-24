# AGENTS.md — FastEbAfit Contributor & Agent Rules

These rules apply to all coding agents working in this repository (Antigravity, Codex CLI, Claude CLI, and `/swarm` workers).

## Core Invariants

1. **Open-Core MIT boundary:** Keep `FastEbAfit` strictly domain-free and MIT-licensed. Never add carrier rate cards, cartonization cost logic, REST APIs, Dockerfiles, or proprietary/Pro code to this repository.
2. **Zero-allocation hot paths (`0 B`):** `FastEbAfitPacker.Pack(...)` and `PackCountOnly(...)` `Span<T>` overloads must allocate **0 bytes** on warmed scaled-integer paths (`≤ 6` decimal places) across **.NET 8, 9, 10, and 11**.
   - Avoid multi-byte `ReadOnlySpan<int>` / `ReadOnlySpan<long>` collection expressions in hot paths — Roslyn lowers them to `RuntimeHelpers.CreateSpan<T>`, which allocates `System.RuntimeFieldInfoStub` (64 B) on `.NET 8.0` Tier-0. Prefer inline `switch` helpers or `byte`-backed LUTs.
3. **Backward compatibility:** Preserve existing public constructors, `Deconstruct` overloads, default behaviors, and struct sizes unless explicitly bumped to a new major version.
4. **No traceable data:** Never commit real-world customer/carrier order dimensions or proprietary datasets. Use deterministic synthetic FEFCO/EU standard sizes.
5. **Strict compilation:** Respect `Directory.Build.props` (`Nullable=enable`, `ImplicitUsings=disable`, `TreatWarningsAsErrors=true`, `GenerateDocumentationFile=true` on shipped libraries).

## Release & Documentation Guardrail

Before finishing any release, version bump, feature branch merge, or late release-gate fix:
- Read and follow [`.agents/skills/release-docs-checklist/SKILL.md`](.agents/skills/release-docs-checklist/SKILL.md).
- Run `python .agents/skills/release-docs-checklist/scripts/check_release_docs.py --tag vX.Y.Z` (also enforced in `.github/workflows/ci-and-publish.yml`).
- Never tag a release until `CHANGELOG.md` (topmost section = release notes), `README.md` (absolute HTTPS links/images + `### AI Models & Thinking Levels Used`), `llms.txt`, and `ROADMAP.md` match the final code and commits; after pushing `v*`, confirm both NuGet.org and GitHub Releases (`github-release` job) show `vX.Y.Z` as `Latest`.
