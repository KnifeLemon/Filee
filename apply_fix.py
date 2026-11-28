#!/usr/bin/env python3
"""Adds the two Smart App Control keys to every language file and the CHANGELOG entry (#1847).

Run it from the repository root AFTER merging main into the branch:   python apply_fix.py
It only inserts the missing lines, so it keeps whatever main changed. Safe to run twice.
"""
import glob, json, re, sys

EN = ("Windows blocked a file of this engine because it isn't digitally signed or Windows can't verify who published it "
      "(Smart App Control or another security policy). Turn off Smart App Control in Windows Security → App & browser "
      "control, or in Settings → Engines choose “Use my copy…” and pick a copy your security policy allows",
      "Blocked by Windows (Smart App Control or another security policy)")
ES = ("Windows bloqueó un archivo de este motor porque no está firmado digitalmente o Windows no puede verificar quién lo "
      "publicó (Smart App Control u otra directiva de seguridad). Desactiva Smart App Control en Seguridad de Windows → "
      "Control de aplicaciones y navegador, o en Ajustes → Motores elige «Usar mi copia…» y selecciona una copia que "
      "permita tu directiva de seguridad",
      "Bloqueado por Windows (Smart App Control u otra directiva de seguridad)")
j = lambda x: json.dumps(x, ensure_ascii=False)

files = sorted(glob.glob("src/Filee.App/Assets/i18n/*.json"))
if not files:
    sys.exit("Run this from the repository root (src/Filee.App/Assets/i18n not found).")
for f in files:
    s = open(f, encoding="utf-8").read()
    if "<<<<<<<" in s or ">>>>>>>" in s:
        sys.exit(f"{f} still has merge conflict markers: resolve them first.")
    t = ES if f.endswith(("/es.json", "\\es.json")) else EN
    changed = False
    if '"error.blocked_by_windows"' not in s:
        s, n = re.subn(r'( *)("error\.runtime_missing": .*\n)',
                       lambda m: m.group(1) + m.group(2) + f'{m.group(1)}"error.blocked_by_windows": {j(t[0])},\n', s, 1)
        assert n == 1, f"{f}: error.runtime_missing not found"
        changed = True
    if '"engine.reason.blocked_by_windows"' not in s:
        s, n = re.subn(r'( *)("engine\.reason\.error": .*\n)',
                       lambda m: m.group(1) + m.group(2) + f'{m.group(1)}"engine.reason.blocked_by_windows": {j(t[1])},\n', s, 1)
        assert n == 1, f"{f}: engine.reason.error not found"
        changed = True
    json.loads(s)  # must stay valid JSON
    if changed:
        open(f, "w", encoding="utf-8", newline="").write(s)
        print("updated", f)

# ---- CHANGELOG.md
p = "CHANGELOG.md"
s = open(p, encoding="utf-8").read()
if "A clear message when Windows blocks an engine" in s:
    print("CHANGELOG already has the entry")
else:
    u = s.index("## Unreleased")
    end = s.index("\n-->\n", u)
    pair = ('ko: Smart App Control이 FFmpeg 같은 엔진 파일을 막으면 "Bad Image" 대신 원인과 해결 방법을 알려 줘요\n'
            'en: When Windows blocks an engine\'s file (Smart App Control), Filee says why and what to do instead of "Bad Image"\n')
    s = s[:end + 1] + pair + s[end + 1:]
    k = s.index("-->\n\n", u) + 5
    entry = ('- **A clear message when Windows blocks an engine** (#1847). On a PC with Smart App Control, Windows refuses to load\n'
             '  the unsigned files of some downloaded engines, FFmpeg\'s DLLs among them, and Filee only showed "Bad Image" or a\n'
             '  raw error. The engine\'s card in Settings → Engines now says it is blocked by Windows, and a conversion that hits\n'
             '  the block says why and what can be done: turn Smart App Control off in Windows Security, or choose **Use my copy…**\n'
             '  and pick a copy your security policy allows. This doesn\'t make FFmpeg run with Smart App Control on: its files are\n'
             '  still unsigned, so Windows still blocks them.\n\n')
    s = s[:k] + entry + s[k:]
    open(p, "w", encoding="utf-8", newline="").write(s)
    print("updated CHANGELOG.md")
