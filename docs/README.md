# Documentation pages

Pages for the BitMagic documentation site (`BitMagic/BitMagic.Documentation`), written to its `STYLE.md`. They live here until they're added there:

- copy `Prog8/` to `BitMagic.Documentation/Prog8/`;
- copy `../icon.png` to `BitMagic.Documentation/Images/Prog8Icon.png` (the landing page's `image`);
- add the section to `BitMagic.Documentation/_data/nav.yml`, after C with Oscar64:

```yaml
- title: Prog8
  url: /prog8/
  children:
    - title: Debugging
      url: /prog8/debugging
    - title: Settings
      url: /prog8/settings
```

The extension's own README (`vscode/README.md`) is what the Marketplace shows.
