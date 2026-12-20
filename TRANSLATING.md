# Translating JellyPoster

JellyPoster shows its interface in the language set in Jellyfin. If no translation exists for that
language, the plugin falls back to English. A translation is a single JSON file. You don't need any
programming knowledge or build tools to create one.

## Where the texts are

```
Jellyfin.Plugin.JellyPoster/Localization/
  en.json   English: source text and fallback
  de.json   German
```

Each file is a flat list of `"key": "text"` pairs:

```json
"sets.complete": "Complete sets",
"common.covers": "covers {{covered}} of {{needed}}",
"seasons.episodes_one": "{{count}} episode",
"seasons.episodes_other": "{{count}} episodes"
```

The format is **i18next JSON v4**. Weblate ("i18next JSON file v4", monolingual, with `en.json` as the
template) and Crowdin can import it directly.

## Adding a language

1. Copy `en.json` to a file named after the language code, all in lowercase:
   - `fr.json`, `it.json`, `nl.json` for a language;
   - `pt-br.json` or `zh-tw.json` for a regional variant.

   Use the codes Jellyfin uses for its own display languages.
2. Translate the text on the right of each colon. Never change the keys on the left.
3. Leave a text empty (`""`) if you are not sure about it. Empty texts show the English text.

**Regional variants** only need the texts that differ from the base language. The plugin looks up each
text in this order:

1. the regional file (`de-at`)
2. the base language (`de`)
3. English

## Placeholders

Text in double curly braces is filled in by the plugin. Copy it exactly as it is and don't translate it.
You may move it within the sentence:

```json
"badge.nowBy": "currently by {{name}}",
"reihe.title": "Collection “{{name}}” by {{uploader}}"
```

The check described below reports any placeholder that is missing or misspelled.

## Plural forms

Keys that end in `_one`, `_few`, `_many` or `_other` are plural forms of one text. The plugin picks the
right form from the number `{{count}}`, using the plural rules of each language.

- **English and German** use only two forms, `_one` and `_other`.
- **Languages with more forms** (for example Polish, Russian, Czech, Arabic) need extra keys for the forms
  they use. The [CLDR plural rules](https://www.unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html)
  list the forms of every language.

  Polish example:

  ```json
  "common.posters_one": "{{count}} plakat",
  "common.posters_few": "{{count}} plakaty",
  "common.posters_many": "{{count}} plakatów",
  "common.posters_other": "{{count}} plakatu"
  ```
- **Languages without a singular** (for example Japanese, Chinese, Korean) only need `_other`.

If a form is missing, the plugin uses `_other` instead.

## Style

- Use the typographic quotation marks of your language inside texts, such as „…“ in German or «…» in
  French. JSON only reserves the straight `"` quote, which encloses each text.
- Keep the names **ThePosterDB** and **Jellyfin** as they are.
- Badges, buttons and tooltips are small, so keep those texts short.
- Follow Jellyfin's own wording in your language for common terms, such as *collection*, *season* or
  *display language*. The plugin then reads like the rest of Jellyfin.

## Checking your file

Run this from the root of the repository (it needs only Python 3):

```
python3 tests/i18n_check.py
```

It reports:
- unknown keys, for example misspelled or outdated ones;
- placeholders that differ from English;
- incomplete plural forms.

The build runs the same check and stops if it finds an error. On success the check prints how complete
each language is, for example `fr 290/334`.

## Testing in Jellyfin

1. Build the plugin from source and install it (see [docs/building.md](docs/building.md)).
2. Set the language you want under **User → Display → Display language**.
3. Reload the JellyPoster page.

Error messages from the server follow the same language. The name of the scheduled task follows the
server language under **Dashboard → General**.

The plugin writes its log messages in English on purpose, so that they can be shared in forums and
issue trackers. Log messages are not part of the translation.
