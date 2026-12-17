"""Keep the consumer index, source links and acceptance table in sync."""

import re
from pathlib import Path

here = Path(__file__).resolve().parent
app = here.parents[2] / "samples/ReferenceApp"
index = app / "README.md"
acceptance = here / "acceptance.md"
guides = set((app / "Guides").glob("*.md"))
errors = []


def links(page):
    for href in re.findall(r"\]\(([^)]+)\)", page.read_text()):
        if "://" in href:
            continue
        path, _, anchor = href.partition("#")
        target = (page.parent / path).resolve() if path else page
        if not target.exists():
            errors.append(f"{page.name} links to missing {href}")
        elif anchor:
            headings = re.findall(r"^#+ (.+)$", target.read_text(), re.MULTILINE)
            if anchor not in {title.lower().replace(" ", "-") for title in headings}:
                errors.append(f"{page.name} links to missing heading {href}")
        yield target


for page in [index, acceptance, *guides]:
    destinations = set(links(page))
    if page in (index, acceptance):
        for missing in guides - destinations:
            errors.append(f"{page.name} omits {missing.name}")

tests = set(re.findall(r"func (test\w+)\(", (here / "ReferenceAppTests.swift").read_text()))
mapped = set()
for row in acceptance.read_text().splitlines():
    if "/Guides/" in row:
        cases = re.findall(r"`(test\w+)`", row)
        if not cases:
            errors.append(f"Missing acceptance case in {row}")
        mapped.update(cases)

for name in tests - mapped:
    errors.append(f"No guide listed for {name}")
for name in mapped - tests:
    errors.append(f"Unknown acceptance case {name}")
android = here.parents[1] / "android/ReferenceApp"
table = android / "acceptance.md"
targets = set(links(table))
for missing in guides - targets:
    errors.append(f"Android acceptance omits {missing.name}")
for missing in set(android.glob("check_*.py")) - targets:
    errors.append(f"No Android guide listed for {missing.name}")
for row in table.read_text().splitlines():
    if "/Guides/" in row and not re.search(r"\(check_\w+\.py\)", row):
        errors.append(f"Missing Android check in {row}")
if errors:
    raise SystemExit("\n".join(sorted(errors)))
print(f"Checked links for {len(guides)} guides and {len(tests)} UI tests.")
