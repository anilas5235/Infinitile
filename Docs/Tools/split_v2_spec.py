#!/usr/bin/env python3
"""Split Docs/WorldGenV2Spec.html into Docs/WorldGenV2/*.html and Docs/Decisions.html, then verify.

A pure move (docs cleanup, PR 1a, 2026-12-09): no wording changes.

* Docs/WorldGenV2/index.html       title, meta chips, §0 and the contents of every file
* Docs/WorldGenV2/design.html      §1-§9   (Part A)
* Docs/WorldGenV2/caves.html       §10
* Docs/WorldGenV2/flora-tools.html §11-§15
* Docs/WorldGenV2/plan.html        §16-§17 (Part B)
* Docs/WorldGenV2/defaults-risks.html §18-§22 (Part C): §18 and §20.2 keep their headings and
  intros, their DEC tables move to the register; §19 agent defaults, §20, §21, §22 stay whole.
* Docs/WorldGenV2/spec.css         the old inline style block, verbatim, plus a few split rules
* Docs/Decisions.html              every DEC row of §18 and §20.2 in numeric order, cells unchanged,
  with the added columns Area, Status and Source
* Docs/WorldGenV2Spec.html         becomes a small stub that forwards old links (#s10-15 ...)

§ numbers and heading ids stay as they are. Run it again on a newer spec (after merging
origin/master) at the freeze window; after PR 1a merges, edit the new files by hand.

Usage (from the repo root):
  python Docs/Tools/split_v2_spec.py                      # split Docs/WorldGenV2Spec.html, verify
  python Docs/Tools/split_v2_spec.py --from-git origin/master   # read the spec from a git ref
  python Docs/Tools/split_v2_spec.py --verify-only --from-git origin/master

Verification (always run after a split): the main text of the old file, with each moved DEC
table replaced by a marker, equals the new files' main parts in order with the added lines
dropped and the pointers replaced by the same marker (byte for byte); every moved table is
rebuilt from the register cells byte for byte; the tag-stripped text of old and new match; every
DEC and AD row is there exactly once; every id and every link resolves.
"""
from __future__ import annotations

import argparse
import datetime
import html
import re
import subprocess
from collections import Counter
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SRC_REL = "Docs/WorldGenV2Spec.html"
OUT_DIR = ROOT / "Docs" / "WorldGenV2"
REGISTER = ROOT / "Docs" / "Decisions.html"
STUB_MARK = '<meta name="split-stub" content="WorldGenV2">'

# (file, title, first h2 id of the file); the index holds everything before §1.
PARTS = [
    ("index.html", "Index · §0", None),
    ("design.html", "Part A · Design · §1–§9", "s1"),
    ("caves.html", "Part A · Design · §10 Caves, ores & lava", "s10"),
    ("flora-tools.html", "Part A · Design · §11–§15", "s11"),
    ("plan.html", "Part B · Plan · §16–§17", "s16"),
    ("defaults-risks.html", "Part C · Decisions · §18–§22", "s18"),
]

# ---------------------------------------------------------------- register settings
# Update these at the freeze window if new blocks were handed out.
NEXT_FREE = 680
RESERVED = [
    ("DEC-631…634", "V6b S3a2 (ice, sea pickles, sponges), open PR"),
    ("DEC-635…649", "V6b S3b reefs (the S3 block DEC-622…649, §18.19d); DEC-635 and DEC-636 are picked and come with S3b"),
    ("DEC-665…669", "Underwater feel (GameSpec.html)"),
    ("DEC-670…679", "V6b S3a2, open PR"),
]
# Reasons for numbers without a row here, (first, last, text). First match wins.
GAP_REASONS = [
    (209, 209, "Not used: held for V5, which ended at DEC-208 (§18.9 intro)."),
    (237, 237, "Not used; the spec has no note on it."),
    (416, 419, "Not used; the spec has no note on it (V6g ended at DEC-415, the console picks start at DEC-420)."),
    (422, 424, "Rest of the console block DEC-420…424 (§20.2); only DEC-420 and DEC-421 were used."),
    (479, 479, "Rest of the ore-rework block DEC-460…479 (§18.18 intro); not used."),
    (480, 489, "Not used; the spec has no note on it."),
    (546, 569, "Rest of the V6v block DEC-530…569 (§18.20 intro): later V6v costs take DEC-546 and up."),
    (585, 619, "Rest of the V6c block DEC-570…619 (§18.21 intro), held for V6c."),
    (631, 634, "V6b S3 block DEC-622…649 (§18.19d intro): DEC-631…634 go to V6b S3a2 (open PR)."),
    (635, 649, "V6b S3 block DEC-622…649: reserved for S3b reefs; DEC-635 and DEC-636 are picked and come with S3b."),
    (660, 662, "Defined in GameSpec.html (sky picks, GAME-37); the rows move here with the GameSpec cleanup."),
    (663, 664, "Defined in Assets/Engine/Docs/MeshAndRenderPipeline.md (caustics, PR #146); rows to be added."),
    (665, 669, "Reserved for the underwater feel (GameSpec.html)."),
    (670, 679, "V6b S3a2, open PR."),
]

# Area of the v1 decisions DEC-1…124 and the console picks (first guess of the split; the v1
# session may correct it when it adds the full text). Everything not listed is WorldGen.
V1_ENGINE = {13, 14, 15, 17, 18, 19, 20, 21, 23, 25, 27, 29, 41, 47, 48, 49, 50, 52, 62, 63, 64,
             100, 101, 102, 103, 104, 105, 106, 107, 110, 115, 116, 117, 118, 119}
V1_GAME = {24, 42, 43, 111, 112, 113, 114, 124, 420, 421}

STATUS_RE = re.compile(
    r"(?:(?:[Pp]artly|[Ww]ater part|[Ss]hare|[Ss]izes and chances|the footprint)\s+)?"
    r"(?:[Cc]hanged|[Ss]uperseded|[Rr]eplaced|[Rr]everted)"
    r"(?:\s+\d{4}-\d\d-\d\d)?\s+by\s+DEC-\d+(?:,\s*DEC-\d+)*"
    r"|Moot since \d{4}-\d\d-\d\d \(DEC-\d+\)"
)


# ---------------------------------------------------------------- helpers
def read_source(from_git: str | None) -> str:
    if from_git:
        raw = subprocess.run(["git", "show", f"{from_git}:{SRC_REL}"], cwd=ROOT, check=True,
                             capture_output=True).stdout
        src = raw.decode("utf-8")
    else:
        src = (ROOT / SRC_REL).read_bytes().decode("utf-8")
    if STUB_MARK in src:
        sys.exit(f"{SRC_REL} is already the stub. Use --from-git origin/master (or the ref that "
                 "holds the full spec).")
    return src.replace("\r\n", "\n")  # a Windows checkout (core.autocrlf) has CRLF; git holds LF


def strip_tags(s: str) -> str:
    s = re.sub(r"<!--.*?-->", "", s, flags=re.S)
    s = re.sub(r"<[^>]+>", " ", s)
    return re.sub(r"\s+", " ", html.unescape(s)).strip()


def main_of(doc: str) -> str:
    a = doc.index("<main>") + len("<main>")
    return doc[a:doc.index("</main>")]


def compact_ranges(nums: list[int]) -> str:
    out, i = [], 0
    while i < len(nums):
        j = i
        while j + 1 < len(nums) and nums[j + 1] == nums[j] + 1:
            j += 1
        out.append(str(nums[i]) if i == j else f"{nums[i]}…{nums[j]}")
        i = j + 1
    return ", ".join(out)


def moved_table_spans(main: str) -> list[tuple[int, int]]:
    """The DEC tables that move: every table in §18 and in §20.2 (h3 s20-2 up to s20-3)."""
    spans = []
    for a_mark, b_mark in (('<h2 id="s18"', '<h2 id="s19"'), ('<h3 id="s20-2"', '<h3 id="s20-3"')):
        a, b = main.index(a_mark), main.index(b_mark)
        for m in re.finditer(r"<table>.*?</table>", main[a:b], re.S):
            spans.append((a + m.start(), a + m.end()))
    return spans


TABLE_RE = re.compile(r"<table>\n<thead><tr>(.*?)</tr></thead>\n<tbody>\n((?:<tr>.*?</tr>\n)+)</tbody>\n</table>", re.S)


def parse_table(t: str) -> tuple[str, list[list[str]]]:
    m = TABLE_RE.fullmatch(t)
    if not m:
        raise ValueError("unexpected table layout: " + t[:200])
    rows = []
    for r in re.findall(r"<tr>(.*?)</tr>\n", m.group(2), re.S):
        cells = re.findall(r"<td>(.*?)</td>", r, re.S)
        if "".join(f"<td>{c}</td>" for c in cells) != r:
            raise ValueError("unexpected row layout: " + r[:200])
        if not re.fullmatch(r"DEC-\d+", cells[0]):
            raise ValueError("first cell is not a DEC id: " + r[:200])
        rows.append(cells)
    return m.group(1), rows


def rebuild_table(thead: str, rows: list[list[str]]) -> str:
    body = "".join("<tr>" + "".join(f"<td>{c}</td>" for c in cells) + "</tr>\n" for cells in rows)
    return f"<table>\n<thead><tr>{thead}</tr></thead>\n<tbody>\n{body}</tbody>\n</table>"


# ---------------------------------------------------------------- split
def headings(main: str):
    """(level, id, text) for every h2 and h3."""
    return [(int(m.group(1)), m.group(2), strip_tags(m.group(3)))
            for m in re.finditer(r'<h([23]) id="([^"]+)">(.*?)</h\1>', main, re.S)]


def cut_start(main: str, h2_id: str) -> int:
    """Start of the block that opens with h2_id, taking along the part banner and the === comment."""
    pos = main.index(f'<h2 id="{h2_id}"')
    while True:
        line_start = main.rfind("\n", 0, pos - 1) + 1
        line = main[line_start:pos].strip()
        if line_start < pos and (line == "" or line.startswith('<div class="part"')
                                 or re.fullmatch(r"<!-- =+ -->", line)):
            pos = line_start
        else:
            break
    while main.startswith("\n", pos):  # blank lines stay with the section above
        pos += 1
    return pos


def section_dates(text: str) -> str:
    ds = sorted(set(re.findall(r"20\d\d-\d\d-\d\d", text)))
    if not ds:
        return ""
    return ds[0] if len(ds) == 1 else f"{ds[0]} … {ds[-1]}"


def split(src: str) -> dict[str, str]:
    """Returns {relative path: content} for every output file."""
    css = re.search(r"<style>\n(.*?)</style>", src, re.S).group(1)
    ver = re.search(r'<div class="ver">(.*?)</div>', src, re.S).group(1)
    desc = re.search(r'<meta name="description" content="([^"]*)">', src).group(1)
    old_nav_ol = re.search(r'<nav class="toc"[^>]*>.*?<ol>\n(.*?)  </ol>', src, re.S).group(1)
    main = main_of(src)

    # --- moved tables -> pointers
    spans = moved_table_spans(main)
    heads = [(m.start(), m.group(1), m.group(2), m.group(3))
             for m in re.finditer(r'<h([234])(?: id="([^"]+)")?>(.*?)</h\1>', main, re.S)]
    tables = []  # dicts
    for n, (a, b) in enumerate(spans):
        thead, rows = parse_table(main[a:b])
        if "--" in thead:
            raise ValueError("thead holds '--', cannot go into a comment")
        h3 = [h for h in heads if h[0] < a and h[1] == "3"][-1]
        h4 = [h for h in heads if h[0] < a and h[1] == "4" and h[0] > h3[0]]
        intro_start = main.index("</h3>", h3[0])
        prev_tables = [s for s in spans if h3[0] < s[0] < a]
        intro = main[intro_start:a] if not prev_tables else ""
        tables.append(dict(n=n, span=(a, b), thead=thead, rows=rows, sec_id=h3[2],
                           sec_num=strip_tags(h3[3]).split(" ")[0],
                           verdict=re.sub(r"\s*\(\d+\)$", "", strip_tags(h4[-1][3])) if h4 else None,
                           dates=section_dates(strip_tags(intro))))
    # carry the section dates of the first table of a section to the later ones
    for t in tables:
        if not t["dates"]:
            same = [u for u in tables if u["sec_id"] == t["sec_id"] and u["dates"]]
            t["dates"] = same[0]["dates"] if same else ""

    def pointer(t):
        nums = [int(c[0][4:]) for c in t["rows"]]
        first = t["rows"][0][0]
        anchor = dec_anchor(int(first[4:]), t["sec_id"])
        return (f'<!--+ptr {t["n"]}|{t["thead"]}--><p class="moved">{len(nums)} rows '
                f'(DEC-{compact_ranges(nums)}) moved to the decision register: '
                f'<a href="../Decisions.html#{anchor}">Decisions.html</a>.</p>')

    out_main, last = [], 0
    for t in tables:
        a, b = t["span"]
        out_main.append(main[last:a])
        out_main.append(pointer(t))
        last = b
    out_main.append(main[last:])
    new_main = "".join(out_main)

    # notes under §18 and §20.2
    def add_after_line(s, mark, line):
        i = s.index(mark)
        j = s.index("\n", i) + 1
        return s[:j] + "<!--+-->" + line + "\n" + s[j:]

    new_main = add_after_line(new_main, '<h2 id="s18"',
        '<div class="box note"><p>Split v1.70: the DEC rows of §18 now stand in the decision register '
        '<a href="../Decisions.html">Docs/Decisions.html</a>, in numeric order and unchanged. Each '
        'subsection keeps its heading and intro here, so “§18.x” citations still land on the right picks.</p></div>')
    new_main = add_after_line(new_main, '<h3 id="s20-2"',
        '<div class="box note"><p>Split v1.70: the rows of §20.2 (the v2 verdict on each v1 decision) now '
        'stand in <a href="../Decisions.html">Docs/Decisions.html</a>; the verdict and its note are the '
        'Status there. The v1 text of DEC-1…124 joins them with the v1 spec cleanup.</p></div>')

    # --- cut into files
    cuts = [0] + [cut_start(new_main, p[2]) for p in PARTS[1:]] + [len(new_main)]
    chunks = [new_main[cuts[i]:cuts[i + 1]] for i in range(len(PARTS))]
    hs = headings(main)
    file_of = {}
    for (fname, _, _), chunk in zip(PARTS, chunks):
        for m in re.finditer(r'\bid="([^"]+)"', chunk):
            file_of.setdefault(m.group(1), fname)

    def rel_links(chunk):
        return re.sub(r'href="(?!https?:|#|\.\./)([^"]+)"', r'href="../\1"', chunk)

    def nav(cur):
        items = []
        for line in old_nav_ol.splitlines():
            m = re.search(r'<a href="#([^"]+)">(.*?)</a>', line)
            if not m:
                items.append(line)
                continue
            hid = m.group(1)
            f = file_of[hid]
            cls = ' class="cur"' if f == cur else ""
            sub = ""
            if f == cur and cur != "index.html":
                h2pos = [i for i, h in enumerate(hs) if h[1] == hid][0]
                subs = []
                for h in hs[h2pos + 1:]:
                    if h[0] == 2:
                        break
                    subs.append(f'<li><a href="#{h[1]}">{html.escape(h[2], quote=False)}</a></li>')
                if subs:
                    sub = "<ol>" + "".join(subs) + "</ol>"
            href = f"#{hid}" if f == cur else f"{f}#{hid}"
            items.append(f'    <li{cls}><a href="{href}">{m.group(2)}</a>{sub}</li>')
        items.append('    <li class="toc-part">Register</li>')
        items.append('    <li><a href="../Decisions.html">Decisions (DEC rows)</a></li>')
        return "\n".join(items) + "\n"

    today = datetime.date.today().isoformat()
    new_ver = (f"v1.70 · {today} · Split into files (pure move, no wording changed): index, five part "
               f"files and the DEC rows of §18 and §20.2 in Docs/Decisions.html; " + ver)

    files = {}
    for i, ((fname, title, first_id), chunk) in enumerate(zip(PARTS, chunks)):
        body = rel_links(chunk)
        if fname == "index.html":
            body = body + contents_line(hs, file_of) + "\n"
            page_title = "WorldGen v2 Spec"
        else:
            body = ("<!--+--><p class=\"filehead\"><a href=\"index.html\">WorldGen v2 Spec</a> · "
                    f"{html.escape(title, quote=False)}</p>\n" + body)
            page_title = f"WorldGen v2 Spec · {title}"
        files[f"Docs/WorldGenV2/{fname}"] = page(page_title, desc if fname == "index.html" else None,
                                                  "spec.css", nav(fname), new_ver if fname == "index.html" else None,
                                                  body)
    files["Docs/WorldGenV2/spec.css"] = css + SPLIT_CSS
    files["Docs/Decisions.html"] = register(tables, file_of, today)
    files[SRC_REL] = stub(file_of, today)
    return files


def dec_anchor(num: int, sec_id: str) -> str:
    if num == 370 and sec_id.startswith("s18"):
        return "dec-370-steep-faces"
    return f"dec-{num}"


SPLIT_CSS = """
/* ---- added by Docs/Tools/split_v2_spec.py (v1.70 split) ---- */
nav.toc .brand a{color:inherit;text-decoration:none}
nav.toc ol ol{margin:2px 0 8px 12px;font-size:13px}
nav.toc li.cur > a{color:var(--text);font-weight:600}
.filehead{color:var(--muted);font-size:13.5px;margin:0 0 8px}
p.moved{max-width:none;border-left:4px solid var(--accent);background:var(--accent-soft);padding:8px 14px;border-radius:6px;font-size:14.5px}
.contents ol{list-style:none;padding-left:0}
.contents ol ol{padding-left:22px;font-size:14.5px}
.contents li{margin:2px 0}
"""


def contents_line(hs, file_of) -> str:
    out, open_sub = [], False
    for lvl, hid, text in hs:
        link = f'<a href="{file_of[hid]}#{hid}">{html.escape(text, quote=False)}</a>'
        if lvl == 2:
            if open_sub:
                out.append("</ol></li>")
            out.append(f"<li>{link}<ol>")
            open_sub = True
        else:
            out.append(f"<li>{link}</li>")
    if open_sub:
        out.append("</ol></li>")
    files = " · ".join(f'<a href="{f}">{f}</a>' for f, _, _ in PARTS)
    return ('<!--+--><h2 id="contents">Contents</h2><p>The spec is split into files (v1.70): '
            f'{files}; the owner decisions are in <a href="../Decisions.html">Docs/Decisions.html</a>. '
            '§ numbers and anchors are unchanged.</p><nav class="contents"><ol>'
            + "".join(out).replace("<ol></ol>", "") + "</ol></nav>")


def page(title, desc, css_href, nav_items, ver, body) -> str:
    d = f'<meta name="description" content="{desc}">\n' if desc else ""
    v = f'  <div class="ver">{ver}</div>\n' if ver else ""
    return (f'<!doctype html>\n<html lang="en">\n<head>\n<meta charset="utf-8">\n'
            f'<meta name="viewport" content="width=device-width, initial-scale=1">\n'
            f'<title>{html.escape(title, quote=False)}</title>\n{d}'
            f'<link rel="stylesheet" href="{css_href}">\n</head>\n<body>\n<div class="layout">\n'
            f'<nav class="toc" aria-label="Contents">\n'
            f'  <div class="brand"><a href="index.html">WorldGen v2 Spec</a></div>\n{v}'
            f'  <ol>\n{nav_items}  </ol>\n</nav>\n\n<main>{body}</main>\n</div>\n</body>\n</html>\n')


# ---------------------------------------------------------------- register
def area_of(num: int, from_v1: bool) -> str:
    if from_v1:
        return "Engine" if num in V1_ENGINE else "Game" if num in V1_GAME else "WorldGen"
    if 650 <= num <= 659:
        return "Engine"
    return "WorldGen"


def register(tables, file_of, today) -> str:
    rows = []  # (num, order, html)
    for t in tables:
        from_v1 = t["sec_id"] == "s20-2"
        src_file = file_of[t["sec_id"]]
        for i, cells in enumerate(t["rows"]):
            num = int(cells[0][4:])
            rid = dec_anchor(num, t["sec_id"])
            c = [f"<!--c{k}-->{v}<!--/c{k}-->" for k, v in enumerate(cells)]
            dup = ' <span class="dup">(Steep faces)</span>' if rid == "dec-370-steep-faces" else ""
            src = (f'<a href="WorldGenV2/{src_file}#{t["sec_id"]}">§{t["sec_num"]}</a>'
                   + (f'<br><span class="small">{t["dates"]}</span>' if t["dates"] else ""))
            if from_v1 and num >= 125:
                # the console picks after v1 (DEC-420/421): their "In v2" cell is the full text
                status = f'<strong>{html.escape(t["verdict"], quote=False)}</strong> (v2 review)'
                mid = f'<td>{c[1]}</td><td colspan="2">{c[2]}</td><td></td>'
            elif from_v1:
                status = f'<strong>{html.escape(t["verdict"], quote=False)}</strong> (v2 review) · {c[2]}'
                mid = (f'<td>{c[1]}</td><td colspan="2" class="slot">v1 text: comes with the v1 spec '
                       f'cleanup (WorldGenSpec.html)</td><td></td>')
            else:
                found = [m.group(0) for m in STATUS_RE.finditer(strip_tags(" ".join(cells[1:])))]
                status = html.escape("; ".join(dict.fromkeys(found)), quote=False) if found else "stands"
                if len(cells) == 5:
                    mid = "".join(f"<td>{x}</td>" for x in c[1:])
                elif len(cells) == 3:
                    mid = f'<td>{c[1]}</td><td colspan="2"></td><td>{c[2]}</td>'
                else:
                    raise ValueError(f"DEC-{num}: {len(cells)} cells")
            rows.append((num, 0, f'<tr id="{rid}" data-t="{t["n"]}" data-i="{i}"><td class="dec">{c[0]}{dup}</td>'
                                 f'<td>{area_of(num, from_v1)}</td><td>{status}</td>{mid}<td class="src">{src}</td></tr>'))
    # the second DEC-370 (v1 video settings) gets a slot row
    rows.append((370, 1, '<tr id="dec-370-video" class="slotrow"><td class="dec">DEC-370 <span class="dup">(Video)</span></td>'
                         '<td>Game</td><td></td><td>Video settings (2026-11-29)</td><td colspan="2" class="slot">'
                         'Text comes from WorldGenSpec.html with the v1 spec cleanup.</td><td></td>'
                         '<td class="src">WorldGenSpec.html (v1)</td></tr>'))
    rows.sort(key=lambda r: (r[0], r[1]))
    defined = sorted({r[0] for r in rows})
    if NEXT_FREE <= max(defined):
        raise ValueError(f"NEXT_FREE {NEXT_FREE} is not above the highest DEC {max(defined)}")

    # gaps
    missing = [n for n in range(1, NEXT_FREE) if n not in set(defined)]
    def reason(n):
        for a, b, txt in GAP_REASONS:
            if a <= n <= b:
                return txt
        return "No row here and no note found; check before using."
    gaps, i = [], 0
    while i < len(missing):
        j = i
        while j + 1 < len(missing) and missing[j + 1] == missing[j] + 1 and reason(missing[j + 1]) == reason(missing[i]):
            j += 1
        a, b = missing[i], missing[j]
        gaps.append(f"<tr><td>DEC-{a}</td><td></td><td>{html.escape(reason(a), quote=False)}</td></tr>" if a == b else
                    f"<tr><td>DEC-{a}…{b}</td><td>{b - a + 1}</td><td>{html.escape(reason(a), quote=False)}</td></tr>")
        i = j + 1

    blocks = {}
    for num, _, h in rows:
        blocks.setdefault(num // 100, []).append(h)
    thead = ('<thead><tr><th>DEC</th><th>Area</th><th>Status</th><th>Question</th>'
             '<th>Options (recommendation first)</th><th>Owner\'s pick</th><th>Changes · where</th>'
             '<th>Source · dates</th></tr></thead>')
    sections, navs = [], []
    for k in sorted(blocks):
        lo, hi = max(1, k * 100), k * 100 + 99
        sid = f"r{k * 100}"
        navs.append(f'    <li><a href="#{sid}">DEC-{lo}…{hi}</a></li>')
        sections.append(f'<h2 id="{sid}">DEC-{lo}…{hi}</h2>\n<table class="reg">\n{thead}\n<tbody>\n'
                        + "\n".join(blocks[k]) + "\n</tbody>\n</table>\n")
    reserved = "".join(f"<li><strong>{a}</strong>: {html.escape(b, quote=False)}</li>" for a, b in RESERVED)
    n_moved = sum(len(t["rows"]) for t in tables)
    return f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Decision register</title>
<meta name="description" content="Every owner decision (DEC) of Infinitile in numeric order: number, question, options, pick and where it applies, with area, status and source.">
<link rel="stylesheet" href="WorldGenV2/spec.css">
<style>
main{{max-width:none}}
table.reg{{font-size:13.5px}}
table.reg td.dec{{white-space:nowrap;font-weight:600}}
table.reg td.src{{white-space:nowrap}}
.slot{{color:var(--muted);font-style:italic}}
.dup{{color:var(--warn);font-weight:600}}
tr.slotrow td{{background:var(--surface-2)}}
tr:target td{{background:var(--accent-soft)}}
</style>
</head>
<body>
<div class="layout">
<nav class="toc" aria-label="Contents">
  <div class="brand">Decision register</div>
  <div class="ver">Created {today} by the split of WorldGenV2Spec.html v1.70 (pure move)</div>
  <ol>
    <li><a href="#how">How to use</a></li>
    <li><a href="#next">Next free and reserved</a></li>
    <li><a href="#gaps">Numbers without a row</a></li>
    <li class="toc-part">Decisions</li>
{chr(10).join(navs)}
    <li class="toc-part">Specs</li>
    <li><a href="WorldGenV2/index.html">WorldGen v2 Spec</a></li>
    <li><a href="WorldGenSpec.html">WorldGen v1 Spec</a></li>
    <li><a href="GameSpec.html">Game Spec</a></li>
  </ol>
</nav>

<main>
<h1>Decision register</h1>
<p class="sub">One table for every owner decision (DEC) in numeric order. The specs cite decisions by number and link here.</p>

<h2 id="how">How to use</h2>
<ul>
  <li><strong>Origin.</strong> On {today} the DEC rows of WorldGen v2 §18 (DEC-125…659) and the v2 review rows of §20.2 (DEC-1…124, DEC-420, DEC-421) moved here unchanged ({n_moved} rows). The cells Question, Options, Owner's pick and Changes · where are the spec's cells, word for word; the §18 subsections keep their intros, with the dates and the context of each pick, in <a href="WorldGenV2/defaults-risks.html#s18">WorldGenV2 §18</a>.</li>
  <li><strong>Columns added by the split.</strong> <em>Area</em>: WorldGen, Engine or Game (for DEC-1…124 a first guess). <em>Status</em>: for v2 rows the “Changed / Superseded / Replaced / Reverted by DEC-x” or “Moot” notes that the row itself carries, else “stands” (the row records no later change); for v1 rows the verdict of the v2 review (§20.1) with its note. <em>Source · dates</em>: the spec section the row came from and the dates its intro names. §18.1 called the last column “Cost · where”.</li>
  <li><strong>DEC-1…124.</strong> The rows hold the v2 review's title and verdict; the full v1 text (question, options, pick) comes from WorldGenSpec.html with the v1 spec cleanup and fills the slot.</li>
  <li><strong>DEC-370 is used twice.</strong> “DEC-370 (Video)”, video settings of 2026-11-29 in WorldGenSpec.html (PR #100, used by GameSpec.html and the code), and “DEC-370 (Steep faces)”, the V6g play-mode review of 2026-11-30 in WorldGen v2 §18.17. The V6g block DEC-340…369 overran into a number already taken. Both stay; they are not renumbered. Cite them with the suffix.</li>
  <li><strong>Adding a decision.</strong> Take the next free number (or one of your reserved block), add the row in numeric order with the same columns, and cite it from the spec section it changes.</li>
</ul>

<h2 id="next">Next free and reserved</h2>
<div class="box note"><p><strong>Next free: DEC-{NEXT_FREE}.</strong></p><ul>{reserved}</ul></div>

<h2 id="gaps">Numbers without a row</h2>
<table>
<thead><tr><th>DEC</th><th>Count</th><th>Why</th></tr></thead>
<tbody>
{chr(10).join(gaps)}
</tbody>
</table>

{"".join(sections)}</main>
</div>
</body>
</html>
"""


def stub(file_of, today) -> str:
    groups = {}
    for hid, f in file_of.items():
        groups.setdefault(f, []).append(hid)
    js_map = ",".join(f'"{f}":"{" ".join(ids)}"' for f, ids in groups.items())
    items = "".join(f'<li><a href="WorldGenV2/{f}">{f}</a>: {html.escape(t, quote=False)}</li>' for f, t, _ in PARTS)
    return f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
{STUB_MARK}
<title>WorldGen v2 Spec (moved)</title>
<script>
// Old links such as WorldGenV2Spec.html#s10-15 go to the file that now holds the anchor.
(function(){{var m={{{js_map}}};var h=location.hash.slice(1);for(var f in m){{if(h&&(" "+m[f]+" ").indexOf(" "+h+" ")>=0){{location.replace("WorldGenV2/"+f+"#"+h);return;}}}}location.replace("WorldGenV2/index.html"+(h?"#"+h:""));}})();
</script>
</head>
<body>
<p>The WorldGen v2 spec moved on {today} (v1.70) to <a href="WorldGenV2/index.html">Docs/WorldGenV2/</a>; § numbers and anchors are unchanged. The owner decisions (DEC rows) are in <a href="Decisions.html">Docs/Decisions.html</a>.</p>
<ul>{items}</ul>
</body>
</html>
"""


# ---------------------------------------------------------------- verify
def verify(src: str, files: dict[str, str]) -> list[str]:
    errs = []
    old_main = main_of(src)
    spans = moved_table_spans(old_main)
    old_tables = [old_main[a:b] for a, b in spans]
    skel, last = [], 0
    for n, (a, b) in enumerate(spans):
        skel += [old_main[last:a], f"\x00T{n}\x00"]
        last = b
    skel.append(old_main[last:])
    old_skel = "".join(skel)

    # new skeleton from the files, in order
    theads = {}
    def unptr(m):
        theads[int(m.group(1))] = m.group(2)
        return f"\x00T{m.group(1)}\x00"
    new_parts = []
    for fname, _, _ in PARTS:
        m = main_of(files[f"Docs/WorldGenV2/{fname}"])
        m = re.sub(r"<!--\+ptr (\d+)\|(.*?)--><p class=\"moved\">.*?</p>", unptr, m)
        m = re.sub(r"(?m)^<!--\+-->.*\n", "", m)
        m = re.sub(r"\n<!--\+-->.*$", "", m)  # an added last line without a newline
        if "<!--+" in m:
            errs.append(f"{fname}: unremoved added marker")
        m = m.replace('href="../', 'href="')
        new_parts.append(m)
    new_skel = "".join(new_parts)
    if new_skel != old_skel:
        i = next((k for k in range(min(len(new_skel), len(old_skel))) if new_skel[k] != old_skel[k]),
                 min(len(new_skel), len(old_skel)))
        errs.append(f"skeleton differs at {i}: old {old_skel[i-80:i+80]!r} / new {new_skel[i-80:i+80]!r}")

    # tables rebuilt from the register
    reg = files["Docs/Decisions.html"]
    rows = {}
    for m in re.finditer(r'<tr id="([^"]+)" data-t="(\d+)" data-i="(\d+)">(.*?)</tr>', reg, re.S):
        cells = sorted(((int(k), v) for k, v in re.findall(r"<!--c(\d+)-->(.*?)<!--/c\1-->", m.group(4), re.S)))
        if [k for k, _ in cells] != list(range(len(cells))):
            errs.append(f"{m.group(1)}: cell markers out of order")
        key = (int(m.group(2)), int(m.group(3)))
        if key in rows:
            errs.append(f"register row {key} twice")
        rows[key] = [v for _, v in cells]
    rebuilt = []
    for n, t in enumerate(old_tables):
        rs = [rows[k] for k in sorted(k for k in rows if k[0] == n)]
        r = rebuild_table(theads.get(n, ""), rs)
        if r != t:
            errs.append(f"table {n} does not rebuild byte for byte")
        rebuilt.append(r)
    if len(rows) != sum(len(parse_table(t)[1]) for t in old_tables):
        errs.append(f"register has {len(rows)} moved rows, the old tables {sum(len(parse_table(t)[1]) for t in old_tables)}")

    # text check, tags stripped
    new_full = re.sub(r"\x00T(\d+)\x00", lambda m: rebuilt[int(m.group(1))], new_skel)
    if strip_tags(new_full) != strip_tags(old_main):
        errs.append("tag-stripped text differs")

    # DEC rows: each once (DEC-370 twice in the register: moved row + v1 slot)
    old_decs = [c[0] for t in old_tables for c in parse_table(t)[1]]
    reg_decs = re.findall(r'<td class="dec">(?:<!--c0-->)?(DEC-\d+)', reg)
    co, cr = Counter(int(d[4:]) for d in old_decs), Counter(int(d[4:]) for d in reg_decs)
    dup_old = [k for k, v in co.items() if v > 1]
    if dup_old:
        errs.append(f"old spec has DEC rows twice: {dup_old}")
    for k in set(co) | set(cr):
        want = co[k] + (1 if k == 370 else 0)
        if cr[k] != want:
            errs.append(f"DEC-{k}: {cr[k]} rows in the register, expected {want}")
    nums = [int(d[4:]) for d in reg_decs]
    if nums != sorted(nums):
        errs.append("register not in numeric order")

    # AD rows: each once in the new spec files
    old_ads = Counter(re.findall(r"<tr><td>(AD-\d+)</td>", src))
    new_ads = Counter(re.findall(r"<tr><td>(AD-\d+)</td>", "".join(files[f"Docs/WorldGenV2/{f}"] for f, _, _ in PARTS)))
    if old_ads != new_ads or any(v != 1 for v in new_ads.values()):
        errs.append(f"AD rows differ: old {sum(old_ads.values())}, new {sum(new_ads.values())}")

    # ids and links
    ids = {}
    for f, _, _ in PARTS:
        for i in re.findall(r'\bid="([^"]+)"', files[f"Docs/WorldGenV2/{f}"]):
            ids.setdefault(f"Docs/WorldGenV2/{f}", set()).add(i)
    old_ids = re.findall(r'\bid="([^"]+)"', main_of(src))
    all_new = [i for s in ids.values() for i in s]
    for i in old_ids:
        if all_new.count(i) != 1:
            errs.append(f"id {i} found {all_new.count(i)} times")
    ids["Docs/Decisions.html"] = set(re.findall(r'\bid="([^"]+)"', reg))
    for path, content in files.items():
        if not path.endswith(".html"):
            continue
        base = Path(path).parent
        for href in re.findall(r'href="([^"]+)"', content):
            if href.startswith("http"):
                continue
            target, _, frag = href.partition("#")
            tpath = path if not target else (base / target).as_posix()
            tpath = re.sub(r"[^/]+/\.\./", "", tpath)
            if tpath not in files and not (ROOT / tpath).exists():
                errs.append(f"{path}: link {href} -> missing file {tpath}")
            elif frag and tpath in ids and frag not in ids[tpath]:
                errs.append(f"{path}: link {href} -> missing id")
    # every h2/h3 is in the index contents
    idx = files["Docs/WorldGenV2/index.html"]
    for lvl, hid, _ in headings(main_of(src)):
        if f'#{hid}"' not in idx:
            errs.append(f"index contents lack {hid}")
    print(f"checked: {len(old_tables)} moved tables, {len(rows)} DEC rows, "
          f"{sum(new_ads.values())} AD rows, {len(old_ids)} ids, "
          f"{len(strip_tags(old_main))} characters of text")
    return errs


def read_text(path: Path) -> str:
    return path.read_bytes().decode("utf-8").replace("\r\n", "\n")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--from-git", metavar="REF", help="read the full spec from this git ref")
    ap.add_argument("--verify-only", action="store_true", help="verify the files on disk, write nothing")
    args = ap.parse_args()
    src = read_source(args.from_git)
    if args.verify_only:
        files = {}
        for f, _, _ in PARTS:
            files[f"Docs/WorldGenV2/{f}"] = read_text(OUT_DIR / f)
        files["Docs/WorldGenV2/spec.css"] = read_text(OUT_DIR / "spec.css")
        files["Docs/Decisions.html"] = read_text(REGISTER)
        files[SRC_REL] = read_text(ROOT / SRC_REL)
    else:
        files = split(src)
    errs = verify(src, files)
    if errs:
        print("VERIFY FAILED:")
        for e in errs[:50]:
            print("  " + e)
        sys.exit(1)
    if not args.verify_only:
        OUT_DIR.mkdir(exist_ok=True)
        for path, content in files.items():
            (ROOT / path).write_bytes(content.encode("utf-8"))
        for path, content in sorted(files.items()):
            print(f"  wrote {path}  {len(content.encode('utf-8')) / 1024:.0f} KB")
    print("VERIFY OK")


if __name__ == "__main__":
    main()
