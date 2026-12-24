#!/usr/bin/env python3
"""Validate FastEbAfit release documentation, changelog integrity, credits, API coverage,
NuGet packaging invariants, and GitHub Release workflow automation.

Also supports extracting GitHub Release notes directly from CHANGELOG.md (--extract-notes).
"""

from __future__ import annotations

import argparse
import os
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parents[4]
REPO_SLUG = "kritollm/FastEbAfit"
NUGET_PACKAGES = ("FastEbAfit", "FastEbAfit.CromulentBisgetti")


def read_text(rel_path: str) -> str:
    return (ROOT / rel_path).read_text(encoding="utf-8")


def parse_changelog_sections(changelog: str) -> list[tuple[str, str]]:
    matches = list(re.finditer(r"^## \[([^\]]+)\].*$", changelog, re.MULTILINE))
    sections: list[tuple[str, str]] = []
    for idx, m in enumerate(matches):
        ver = m.group(1).strip()
        start = m.start()
        end = matches[idx + 1].start() if idx + 1 < len(matches) else len(changelog)
        sections.append((ver, changelog[start:end]))
    return sections


def extract_release_notes(sections: list[tuple[str, str]], tag_or_version: str) -> str:
    ver = tag_or_version.lstrip("v")
    for idx, (sec_ver, raw_section) in enumerate(sections):
        if sec_ver != ver:
            continue
        lines = raw_section.splitlines()
        body = "\n".join(lines[1:]).strip()
        if not body:
            raise ValueError(f"CHANGELOG.md section '## [{ver}]' is empty.")

        parts = [body, "", "### NuGet Packages"]
        for pkg in NUGET_PACKAGES:
            parts.append(f"- [{pkg} {ver}](https://www.nuget.org/packages/{pkg}/{ver})")

        if idx + 1 < len(sections):
            prev_ver = sections[idx + 1][0]
            parts.append("")
            parts.append(
                f"**Full Changelog:** https://github.com/{REPO_SLUG}/compare/v{prev_ver}...v{ver}"
            )
        return "\n".join(parts) + "\n"

    raise ValueError(f"CHANGELOG.md does not contain section '## [{ver}]'.")


def strip_fenced_code_blocks(markdown: str) -> str:
    return re.sub(r"```.*?```", "", markdown, flags=re.DOTALL)


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Validate FastEbAfit release docs and optionally extract CHANGELOG release notes."
    )
    parser.add_argument(
        "--tag",
        help="Expected git tag (e.g. v1.3.2) to verify against Directory.Build.props <Version>.",
    )
    parser.add_argument(
        "--extract-notes",
        dest="extract_notes",
        help="Version or tag (e.g. v1.3.2 or 1.3.2) whose CHANGELOG.md notes should be extracted.",
    )
    parser.add_argument(
        "--out",
        help="Output file path for --extract-notes (defaults to stdout).",
    )
    args = parser.parse_args()

    errors: list[str] = []

    props = read_text("Directory.Build.props")
    ver_match = re.search(r"<Version>([^<]+)</Version>", props)
    if not ver_match:
        print("FAIL: Could not find <Version> in Directory.Build.props")
        return 1
    version = ver_match.group(1).strip()

    changelog = read_text("CHANGELOG.md")
    readme = read_text("README.md")
    llms = read_text("llms.txt")

    sections = parse_changelog_sections(changelog)

    # Note extraction mode skips full-repo version lock ONLY when extracting an older version.
    # If --tag is also passed, tag parity is always verified strictly.
    effective_tag = args.tag
    if not effective_tag and os.environ.get("GITHUB_REF_TYPE") == "tag":
        ref_name = os.environ.get("GITHUB_REF_NAME", "")
        if ref_name.startswith("v"):
            effective_tag = ref_name

    if effective_tag and effective_tag != f"v{version}":
        errors.append(
            f"Tag '{effective_tag}' does not match Directory.Build.props <Version>{version}</Version> "
            f"(expected 'v{version}')."
        )

    if args.extract_notes:
        if errors:
            print(f"FAIL: release-docs check failed for v{version}:")
            for err in errors:
                print(f"  - {err}")
            return 1
        try:
            notes = extract_release_notes(sections, args.extract_notes)
        except ValueError as exc:
            print(f"FAIL: {exc}")
            return 1

        if args.out:
            out_path = pathlib.Path(args.out)
            out_path.parent.mkdir(parents=True, exist_ok=True)
            out_path.write_text(notes, encoding="utf-8")
            print(f"OK: Wrote release notes for {args.extract_notes} to {out_path}")
        else:
            sys.stdout.write(notes)
        return 0

    if not sections:
        errors.append("CHANGELOG.md contains no '## [version]' sections.")
    else:
        latest_ver, latest_body = sections[0]
        if latest_ver != version:
            errors.append(
                f"CHANGELOG.md topmost section is '## [{latest_ver}]', expected '## [{version}]' "
                "matching Directory.Build.props."
            )

        latest_content = "\n".join(latest_body.splitlines()[1:]).strip()
        if not latest_content:
            errors.append(f"CHANGELOG.md section '## [{latest_ver}]' has no release notes body.")

        # Check duplicate subsection headings within each version block.
        for ver, body in sections:
            subheadings = re.findall(r"^###\s+(.+?)\s*$", body, re.MULTILINE)
            seen: set[str] = set()
            for heading in subheadings:
                if heading in seen:
                    errors.append(f"CHANGELOG.md [{ver}] has duplicate subsection heading '### {heading}'.")
                seen.add(heading)

        # Check no top-level bold bullet from the current/latest version is duplicated in older versions.
        latest_bullets = set(re.findall(r"^- \*\*.+", latest_body, re.MULTILINE))
        for older_ver, older_body in sections[1:]:
            older_bullets = set(re.findall(r"^- \*\*.+", older_body, re.MULTILINE))
            dups = sorted(latest_bullets & older_bullets)
            for dup in dups:
                preview = dup[:90] + ("..." if len(dup) > 90 else "")
                errors.append(
                    f"CHANGELOG.md [{older_ver}] duplicates a bullet from [{latest_ver}]: {preview}"
                )

    # Check AI Models & Thinking Levels Used contains current version.
    credits_match = re.search(r"^### AI Models & Thinking Levels Used\s*$", readme, re.MULTILINE)
    if not credits_match:
        errors.append("README.md is missing '### AI Models & Thinking Levels Used' section.")
    else:
        credits_tail = readme[credits_match.end():]
        next_h2 = re.search(r"^##\s+", credits_tail, re.MULTILINE)
        credits_block = credits_tail[: next_h2.start()] if next_h2 else credits_tail
        if not re.search(rf"^- \*\*v{re.escape(version)}:\*\*", credits_block, re.MULTILINE):
            errors.append(
                f"README.md '### AI Models & Thinking Levels Used' is missing '- **v{version}:**'."
            )

    # Check every public enum in src/FastEbAfit/*.cs is documented in README.md and llms.txt.
    enum_names: set[str] = set()
    for cs_file in sorted((ROOT / "src" / "FastEbAfit").glob("*.cs")):
        text = cs_file.read_text(encoding="utf-8")
        for m in re.finditer(r"^\s*public\s+enum\s+(\w+)", text, re.MULTILINE):
            enum_names.add(m.group(1))

    for enum_name in sorted(enum_names):
        if enum_name not in readme:
            errors.append(f"Public enum '{enum_name}' is not mentioned in README.md.")
        if enum_name not in llms:
            errors.append(f"Public enum '{enum_name}' is not mentioned in llms.txt.")

    # Check NuGet.org README image and link compatibility (no relative links outside code fences).
    readme_prose = strip_fenced_code_blocks(readme)
    for m in re.finditer(r"!\[[^\]]*\]\(([^)]+)\)", readme_prose):
        img_url = m.group(1).strip()
        if not img_url.startswith("https://"):
            errors.append(f"README.md image URL must be absolute https:// for NuGet.org: '{img_url}'.")

    for m in re.finditer(r"(?<!!)\[[^\]]+\]\(([^)]+)\)", readme_prose):
        target = m.group(1).strip()
        if not target.startswith(("https://", "http://", "#", "mailto:")):
            errors.append(
                f"README.md link target must be absolute URL for NuGet.org compatibility: '{target}'."
            )

    # Check shipped NuGet packages declare <PackageIcon>icon.png</PackageIcon> and icon exists.
    icon_path = ROOT / "docs" / "assets" / "icon.png"
    if not icon_path.is_file():
        errors.append("docs/assets/icon.png is missing.")
    for csproj_rel in (
        "src/FastEbAfit/FastEbAfit.csproj",
        "src/FastEbAfit.CromulentBisgetti/FastEbAfit.CromulentBisgetti.csproj",
    ):
        csproj_text = read_text(csproj_rel)
        if "<PackageIcon>icon.png</PackageIcon>" not in csproj_text:
            errors.append(f"{csproj_rel} is missing '<PackageIcon>icon.png</PackageIcon>'.")

    # Check GitHub Release automation job exists in ci-and-publish.yml.
    workflow_rel = ".github/workflows/ci-and-publish.yml"
    workflow_text = read_text(workflow_rel)
    if not re.search(r"^\s{2}github-release:\s*$", workflow_text, re.MULTILINE):
        errors.append(f"{workflow_rel} is missing 'github-release:' job.")
    else:
        job_match = re.search(r"^\s{2}github-release:\s*$(.*)", workflow_text, re.MULTILINE | re.DOTALL)
        job_body = job_match.group(1) if job_match else ""
        if not re.search(r"^\s{4}needs:\s*build-test-pack\s*$", job_body, re.MULTILINE):
            errors.append(f"{workflow_rel} 'github-release' job must declare 'needs: build-test-pack'.")
        if not re.search(r"contents:\s*write", job_body):
            errors.append(f"{workflow_rel} 'github-release' job must declare 'contents: write' permission.")

    if errors:
        print(f"FAIL: release-docs check failed for v{version}:")
        for err in errors:
            print(f"  - {err}")
        return 1

    tag_note = f", tag {effective_tag}" if effective_tag else ""
    print(
        f"PASS: release-docs check succeeded for v{version}{tag_note} "
        f"({len(sections)} changelog sections, {len(enum_names)} public enums verified)."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
