---
name: release-docs-checklist
description: >-
  Runbook for updating and verifying CHANGELOG.md, README.md (including new public API docs
  and AI model/verifier credits), llms.txt, ROADMAP.md, NuGet assets, and GitHub Releases
  whenever adding features, making late release-gate fixes, or preparing a FastEbAfit release tag.
---

# FastEbAfit Release & Documentation Checklist

Use this skill before committing or tagging any feature release or post-review release-gate fix.

## Steps

1. **Keep `CHANGELOG.md` strictly scoped to the active version:**
   - Ensure the **topmost** heading is `## [X.Y.Z] - YYYY-MM-DD`, matching `<Version>` in `Directory.Build.props` (this section is extracted verbatim as the GitHub Release notes).
   - Use **exact surrounding context** when editing `CHANGELOG.md` — never apply broad edits that could insert a bullet under an older version block (`[1.2.0]`, `[1.1.0]`, etc.).
   - Never repeat subsection headings (`### Added`, `### Fixed`, `### Changed`) within the same version section.
   - Include **all late release-gate fixes** (commits made after the initial docs PR) before tagging.

2. **Document every new public API in `README.md` and `llms.txt`:**
   - Every new `public enum` / `public record` / `public struct` option or overload in `src/FastEbAfit/` must be documented in both `README.md` and `llms.txt` with accurate signatures and defaults.
   - Clearly distinguish cross-container ordering options from intra-container physical stacking rules.
   - Keep all `README.md` image and repository links as absolute `https://` URLs (e.g., `https://raw.githubusercontent.com/kritollm/FastEbAfit/main/...` and `https://github.com/kritollm/FastEbAfit/blob/main/...`) and keep `<PackageIcon>icon.png</PackageIcon>` in both shipped `.csproj` files so NuGet.org renders everything cleanly.

3. **Record release contributors and AI verifiers in `README.md`:**
   - Add a `- **vX.Y.Z:**` entry under `### AI Models & Thinking Levels Used` listing:
     - Orchestrator / architect / conductor model and thinking level.
     - Parallel implementation / `/swarm` worker models.
     - Independent red-team / verifier models that reviewed and gated the release.

4. **Update `ROADMAP.md`:**
   - Mark shipped items as *Implemented* in `vX.Y.Z` and keep sample corpus descriptions accurate.

5. **Run the automated validator script (including tag parity before tagging):**
   ```powershell
   python .agents/skills/release-docs-checklist/scripts/check_release_docs.py --tag vX.Y.Z
   ```
   Confirm it exits with code `0` (`PASS`). This same script runs in `.github/workflows/ci-and-publish.yml`, which auto-detects `GITHUB_REF_NAME` on `v*` tags and fails before NuGet publish if the tag and `<Version>` disagree.

6. **Verify NuGet + GitHub Release sync after pushing `vX.Y.Z`:**
   - Pushing `refs/tags/vX.Y.Z` runs `build-test-pack` (tests + NuGet Trusted Publishing) and then `github-release` (automatically creates/updates the GitHub Release from `CHANGELOG.md` and attaches `.nupkg`/`.snupkg` artifacts).
   - Confirm both publish cleanly:
     ```powershell
     gh run list -R kritollm/FastEbAfit -L 3
     gh release list -R kritollm/FastEbAfit -L 5
     ```
     Ensure `vX.Y.Z` appears as `Latest` on GitHub Releases and matches the published version on NuGet.org.
