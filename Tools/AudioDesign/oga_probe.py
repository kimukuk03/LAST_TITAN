"""Fetch OpenGameArt content pages and print title / author / license / file links (read-only probe)."""
import re, sys, html, urllib.request
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

def get(url):
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 (asset-license-check)"})
    with urllib.request.urlopen(req, timeout=30) as r:
        return r.read().decode("utf-8", "replace")

def field(page, name):
    m = re.search(r'field-name-%s.*?</div>\s*</div>\s*</div>' % re.escape(name), page, re.S)
    return m.group(0) if m else ""

for url in sys.argv[1:]:
    try:
        p = get(url)
    except Exception as e:
        print("ERR", url, e); continue
    title = re.search(r"<title>(.*?)</title>", p, re.S)
    lic_block = field(p, "field-art-license")
    lics = re.findall(r'<a href="(https?://creativecommons[^"]+|[^"]*licen[^"]*)"[^>]*>(.*?)</a>', lic_block, re.S)
    lic_names = re.findall(r'class="license-name">(.*?)<', lic_block) or [re.sub("<[^>]+>", " ", lic_block)[:200]]
    author = re.search(r'field-name-author-submitter.*?<a href="/users/[^"]+">(.*?)</a>', p, re.S)
    files = re.findall(r'href="(https://opengameart\.org/sites/default/files/[^"]+)"', p)
    files = list(dict.fromkeys(files))
    tags = re.findall(r'href="/art-search-advanced\?field_art_tags_tid=[^"]*">(.*?)</a>', p)
    attrib = re.search(r'field-name-field-art-attribution.*?field-item[^>]*>(.*?)</div>', p, re.S)
    print("=" * 80)
    print("URL   ", url)
    print("TITLE ", html.unescape(title.group(1).strip()) if title else "?")
    print("AUTHOR", html.unescape(author.group(1)) if author else "?")
    print("LIC   ", " | ".join(html.unescape(x.strip()) for x in lic_names if x.strip())[:200])
    print("ATTR  ", re.sub(r"\s+", " ", re.sub("<[^>]+>", "", html.unescape(attrib.group(1)))).strip()[:200] if attrib else "-")
    print("TAGS  ", ", ".join(html.unescape(t) for t in tags[:14]))
    body = re.search(r'field-name-body.*?field-item[^>]*>(.*?)</div>', p, re.S)
    print("DESC  ", re.sub(r"\s+", " ", re.sub("<[^>]+>", " ", html.unescape(body.group(1)))).strip()[:300] if body else "-")
    tg = re.findall(r'field-name-field-art-tags.*?</div>\s*</div>\s*</div>', p, re.S)
    if tg: print("TAGS2 ", ", ".join(re.findall(r'>([^<>]+)</a>', tg[0]))[:250])
    for f in files: print("FILE  ", f)
