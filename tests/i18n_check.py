#!/usr/bin/env python3
"""Prüft die Übersetzungen in Localization/*.json gegen den Code (läuft in build.sh vor dem Kompilieren).

Fehler (Exit 1):
  - ein im Code verwendeter Schlüssel fehlt in en.json (Basis- und Rückfallsprache)
  - en.json enthält Schlüssel, die nirgends verwendet werden
  - eine Sprache enthält Schlüssel, die es in en.json nicht gibt (veraltet oder vertippt)
  - Platzhalter {{name}} weichen von en.json ab (bei Mehrzahlformen: nur Platzhalter, die en.json kennt)
  - eine Sprache übersetzt einen Mehrzahl-Schlüssel nur teilweise (z. B. _other ohne _one), dann bliebe
    eine Form englisch
  - eine Datei ist kein flaches JSON-Objekt aus Texten
Leere Texte gelten als „noch nicht übersetzt“ und fallen auf Englisch zurück.
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent / 'Jellyfin.Plugin.JellyPoster'
LOC = ROOT / 'Localization'
PLURAL = ('zero', 'one', 'two', 'few', 'many', 'other')
# Sprachen ohne Einzahlform nach CLDR – dort genügt _other
NO_ONE = {'ja', 'zh', 'ko', 'vi', 'th', 'id', 'ms', 'lo', 'my', 'km'}
# Schlüssel, die der Code zusammensetzt ('kind.' + x.kind usw.): Präfix -> mögliche Endungen
DYNAMIC = {
    'kind.': ['Serie', 'Film', 'Sammlung'],
    'lib.kind.': ['all', 'Serie', 'Film', 'Sammlung'],
    'status.': ['alle', 'luecke', 'ohne', 'einheitlich', 'aus', 'lueckeTip', 'ohneTip', 'einheitlichTip', 'ausTip'],
}
PH = re.compile(r'\{\{(\w+)\}\}')


def load(path):
    try:
        data = json.loads(path.read_text(encoding='utf-8'))
    except ValueError as e:
        sys.exit(f'{path.name}: kein gültiges JSON – {e}')
    if not isinstance(data, dict) or not all(isinstance(v, str) for v in data.values()):
        sys.exit(f'{path.name}: muss ein flaches Objekt aus Texten sein')
    return data


def base(key):
    head, _, tail = key.rpartition('_')
    return head if head and tail in PLURAL else key


def main():
    langs = {p.stem: load(p) for p in sorted(LOC.glob('*.json'))}
    if 'en' not in langs:
        sys.exit('Localization/en.json fehlt')
    en = langs['en']
    errors = []
    spaces = {k.split('.')[0] for k in en}
    key_re = re.compile(r'''["']((?:%s)\.[A-Za-z0-9.]+)["']''' % '|'.join(map(re.escape, sorted(spaces))))

    # verwendete Schlüssel: Literale im Skript/Markup und im C#-Code, dazu data-i18n(-attr)
    used = set()
    html = (ROOT / 'Web' / 'jellyposter.html').read_text(encoding='utf-8')
    sources = [html] + [p.read_text(encoding='utf-8') for p in ROOT.rglob('*.cs') if 'obj' not in p.parts and 'tests' not in p.parts]
    for src in sources:
        used.update(k for k in key_re.findall(src) if not k.endswith('.'))
    used.update(re.findall(r'data-i18n="([^"]+)"', html))
    for spec in re.findall(r'data-i18n-attr="([^"]+)"', html):
        used.update(p.split(':', 1)[1] for p in spec.split(';'))
    for prefix, ends in DYNAMIC.items():
        used.update(prefix + e for e in ends)

    en_bases = {base(k) for k in en}
    for k in sorted(used - en_bases):
        errors.append(f'en.json: Schlüssel fehlt: {k}')
    for k in sorted(en_bases - used):
        errors.append(f'en.json: Schlüssel wird nicht verwendet: {k}')

    def placeholders(d, key):
        return set(PH.findall(d.get(key, '')))

    for lang, d in langs.items():
        for k, v in d.items():
            if k not in en:
                errors.append(f'{lang}.json: unbekannter Schlüssel {k}')
                continue
            if not v or lang == 'en':
                continue
            b = base(k)
            if b != k:
                known = set().union(*(placeholders(en, b + '_' + c) for c in PLURAL))
                extra = placeholders(d, k) - known
                if extra:
                    errors.append(f'{lang}.json: {k}: unbekannte Platzhalter {sorted(extra)}')
            elif placeholders(d, k) != placeholders(en, k):
                errors.append(f'{lang}.json: {k}: Platzhalter {sorted(placeholders(d, k))} statt {sorted(placeholders(en, k))}')
        if lang == 'en':
            continue
        # Mehrzahl: wer einen Teil übersetzt, muss _other und (außer in Sprachen ohne Einzahl) _one mitliefern
        for b in sorted({base(k) for k in d if base(k) != k and d[k]}):
            need = ['other'] + ([] if lang.split('-')[0] in NO_ONE else ['one'])
            for c in need:
                if not d.get(f'{b}_{c}') and f'{b}_{c}' in en:
                    errors.append(f'{lang}.json: {b}_{c} fehlt (sonst erscheint diese Form englisch)')

    for e in errors:
        print(e)
    done = {lang: sum(1 for k in en if d.get(k)) for lang, d in langs.items()}
    print('i18n: ' + ', '.join(f'{lang} {n}/{len(en)}' for lang, n in done.items()) + (' – OK' if not errors else f' – {len(errors)} Fehler'))
    return 1 if errors else 0


if __name__ == '__main__':
    sys.exit(main())
