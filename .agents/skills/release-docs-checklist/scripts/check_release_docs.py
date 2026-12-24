#!/usr/bin/env python3
"""Validate FastEbAfit release documentation, changelog integrity, credits, and API coverage."""

from __future__ import annotations

import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parents[4]


def read_text(rel_path: str) -> str:
    return (ROOT / rel_path).read_text(encoding="utf-8")


def parse_changelog_sections(changelog: str) -> list[tuple[str, str]]:
    matches = list(re.finditer(r"^## \[([^\]]+)\]", changelog, re.MULTILINE))
    sections: list[tuple[str, str]] = []
    for idx, m in enumerate(matches):
        ver = m.group(1)
        start = m.start()
        end = matches[idx + 1].start() if idx + 1 < len(matches) else len(changelog)
        sections.append((ver, changelog[start:end]))
    return sections


def main() -> int:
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
    if not sections:
        errors.append("CHANGELOG.md contains no '## [version]' sections.")
    else:
        versions = [v for v, _ in sections]
        if version not in versions:
            errors.append(f"CHANGELOG.md is missing section '## [{version}]' matching Directory.Build.props.")

        # Check duplicate subsection headings within each version block.
        for ver, body in sections:
            subheadings = re.findall(r"^###\s+(.+?)\s*$", body, re.MULTILINE)
            seen: set[str] = set()
            for heading in subheadings:
                if heading in seen:
                    errors.append(f"CHANGELOG.md [{ver}] has duplicate subsection heading '### {heading}'.")
                seen.add(heading)

        # Check no top-level bold bullet from the current/latest version is duplicated in older versions.
        latest_ver, latest_body = sections[0]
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

    # Check NuGet.org README image compatibility: all images must use absolute HTTPS URLs.
    for m in re.finditer(r"!\[[^\]]*\]\(([^)]+)\)", readme):
        img_url = m.group(1).strip()
        if not img_url.startswith("https://"):
            errors.append(f"README.md image URL must be absolute https:// for NuGet.org: '{img_url}'.")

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

    if errors:
        print(f"FAIL: release-docs check failed for v{version}:")
        for err in errors:
            print(f"  - {err}")
        return 1

    print(
        f"PASS: release-docs check succeeded for v{version} "
        f"({len(sections)} changelog sections, {len(enum_names)} public enums verified)."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
