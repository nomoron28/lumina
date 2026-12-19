# Translating Lumina

Lumina reads each language from one JSON file. No code or build is needed.

## Where the files go

- `lang\<tag>.json` beside `Lumina.exe` (shipped languages), or
- `lang\<tag>.json` in Lumina's data folder (`%APPDATA%\Lumina`, or `data` beside a portable build). A file here wins over a shipped one with the same tag, so you can try or fix a translation without touching the install.

The tag is the file name: `fr`, `pt-BR`, `zh-TW`. Letters, digits and dashes only. English (`en`) is built in and needs no file.

## Start from the template

[`src/Lumina/lang/_template.json`](../src/Lumina/lang/_template.json) (also installed in the `lang` folder) lists every text Lumina can translate, with an empty value for each. Copy it to `<tag>.json`, fill in `_name` and the values you want, and delete the lines you leave out or leave them empty (empty means "not translated"). A new release may add lines; compare with the new template to find them.

To contribute a language, open a pull request that adds `src/Lumina/lang/<tag>.json`, or attach the file to an issue.

## The file

A flat JSON object with the English text as the key:

```json
{
  "_name": "Français",
  "Settings": "Réglages",
  "Add to collection": "Ajouter à une collection",
  "Added {0} to {1}.": "{0} ajouté à {1}."
}
```

- `_name` is the language's own name, shown in Settings, Interface, Interface language.
- `_dir` (optional): `"rtl"` for a right-to-left language.
- Keep `{0}`, `{1}` placeholders exactly as in the English text. A placeholder that does not match falls back to the English text.
- Leave out anything you have not translated. It stays in English, so a half-finished file is fine.
- Trailing commas and `/* comments */` are accepted.

Then choose the language in Settings, Interface, Interface language and restart Lumina. **Follow Windows** picks your Windows display language when a file for it exists.

## Keeping the template current

Maintainers: `python scripts/extract-strings.py` rewrites the template; a test fails when a new `Lang.T("...")` text is missing from it.

## What is translated today

The Settings page; the fixed labels and buttons of the main window and its dialogs; right-click menus; dialog titles and buttons; and status messages that are one fixed sentence. The player's own controls and menus use the same file. Messages that contain a film's name or a number are still English and follow in a later release.

Lumina matches the English text exactly, so a name of your own (a collection called "Favourites") is only translated if it equals a key in your file.
