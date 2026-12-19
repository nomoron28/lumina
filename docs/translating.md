# Translating Lumina

Lumina reads each language from one JSON file. No code or build is needed.

## Where the files go

- `lang\<tag>.json` beside `Lumina.exe` (shipped languages), or
- `lang\<tag>.json` in Lumina's data folder (`%APPDATA%\Lumina`, or `data` beside a portable build). A file here wins over a shipped one with the same tag, so you can try or fix a translation without touching the install.

The tag is the file name: `fr`, `pt-BR`, `zh-TW`. Letters, digits and dashes only. English (`en`) is built in and needs no file.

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

## What is translated today

The Settings page. Menus, dialogs, the library and the player follow in later releases; each release lists what was added to the catalog.
