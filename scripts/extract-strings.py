"""Writes src/Lumina/lang/_template.json: every English text Lumina can translate, with empty values to fill in.
Run from the repo root: python scripts/extract-strings.py   (a test fails when the file is out of date)."""
import json, re, glob, os
LIT = r'"((?:[^"\\\n]|\\.)*)"'
keys = {}
def add(s):
    s = json.loads('"' + s + '"')
    if re.search(r'[A-Za-z]{3}', s) and not s.startswith('&#'): keys[s] = ""
def read(p): return open(p, encoding='utf-8').read()
for f in glob.glob('src/Lumina/**/*.cs', recursive=True):
    if '\\obj\\' in f or '/obj/' in f or '\\bin\\' in f: continue
    t = read(f)
    for m in re.finditer(r'Lang\.[TF]\(\s*' + LIT, t): add(m.group(1))
t = read('src/Lumina/Settings/Catalog.cs')
for m in re.finditer(r'\b(?:Toggle|Choice|Slider|Text|Secret|Button|Color|Multiline|Swatches|Segmented)\(\s*"[^"]*",\s*"[^"]*",\s*' + LIT + r',\s*' + LIT, t):
    add(m.group(1)); add(m.group(2))
for m in re.finditer(r'\bCh\(([^)]*)\)', t):
    for p in re.finditer(r'"[^"|]*\|([^"]*)"', m.group(1)): add(p.group(1))
for m in re.finditer(r'new Category\(\s*"[^"]*",\s*"[^"]*",\s*' + LIT + r',\s*' + LIT, t): add(m.group(1)); add(m.group(2))
for f in glob.glob('src/Lumina/**/*.xaml', recursive=True):
    if '\\obj\\' in f or '/obj/' in f: continue
    for m in re.finditer(r'\b(?:Content|Text|Header|ToolTip|Tag|AutomationProperties\.Name)="([^"{][^"]*)"', read(f)): add(m.group(1).replace('&amp;', '&').replace('&quot;', '\\"') if False else m.group(1).replace('&amp;', '&'))
lua = read('src/Lumina/scripts/lumina-osc.lua')
for m in re.finditer(r'(?<![\w.])text\([^,]+,[^,]+,\s*' + LIT, lua): add(m.group(1))
out = {"_name": "", "_dir": ""}
out.update(dict(sorted(keys.items(), key=lambda kv: kv[0].lower())))
open('src/Lumina/lang/_template.json', 'w', encoding='utf-8', newline='\n').write(json.dumps(out, ensure_ascii=False, indent=2) + "\n")
print(len(keys), "texts")
