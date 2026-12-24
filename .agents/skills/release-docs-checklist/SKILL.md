---
name: release-docs-checklist
description: >-
  Runbook for updating and verifying CHANGELOG.md, README.md (including new public API docs
  and AI model/verifier credits), llms.txt, and ROADMAP.md whenever adding features, making
  late release-gate fixes, or preparing a FastEbAfit release tag.
---

# FastEbAfit Release & Documentation Checklist

Use this skill before committing or tagging any feature release or post-review release-gate fix.

## Steps

1. **Keep `CHANGELOG.md` strictly scoped to the active version:**
   - Ensure `## [X.Y.Z] - YYYY-MM-DD` matches `<Version>` in `Directory.Build.props`.
   - Use **exact surrounding context** when editing `CHANGELOG.md` — never apply broad edits that could insert a bullet under an older version block (`[1.2.0]`, `[1.1.0]`, etc.).
   - Never repeat subsection headings (`### Added`, `### Fixed`, `### Changed`) within the same version section.
   - Include **all late release-gate fixes** (commits made after the initial docs PR) before tagging.

2. **Document every new public API in `README.md` and `llms.txt`:**
   - Every new `public enum` / `public record` / `public struct` option or overload in `src/FastEbAfit/` must be documented in both `README.md` and `llms.txt` with accurate signatures and defaults.
   - Clearly distinguish cross-container ordering options from intra-container physical stacking rules.
   - Keep all `README.md` image URLs as absolute `https://` URLs (e.g., `https://raw.githubusercontent.com/kritollm/FastEbAfit/main/...`) and keep `<PackageIcon>icon.png</PackageIcon>` in both shipped `.csproj` files so NuGet.org renders everything cleanly.

3. **Record release contributors and AI verifiers in `README.md`:**
   - Add a `- **vX.Y.Z:**` entry under `### AI Models & Thinking Levels Used` listing:
     - Orchestrator / architect / conductor model and thinking level.
     - Parallel implementation / `/swarm` worker models.
     - Independent red-team / verifier models that reviewed and gated the release.

4. **Update `ROADMAP.md`:**
   - Mark shipped items as *Implemented* in `vX.Y.Z` and keep sample corpus descriptions accurate.

5. **Run the automated validator script:**
   ```powershell
   python .agents/skills/release-docs-checklist/scripts/check_release_docs.py
   ```
   Confirm it exits with code `0` (`PASS`). This same script runs in `.github/workflows/ci-and-publish.yml`.
