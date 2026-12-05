# BitMagic.X16Prog8

Source-level debugging in VS Code for [Prog8](https://github.com/irmen/prog8) programs on the Commander X16, as a debug mode for [BitMagic](https://bitmagic.org)'s debugger (X16D) and a VS Code extension.

- `src/BitMagic.X16Prog8`: reads what the Prog8 compiler leaves behind (the `.asm` and its source comments, a 64tass listing with line numbers, the label file and the `-dumpvars` output) into lines, subroutines, variables and structs; walks the call stack; decodes values; evaluates Prog8 expressions. Also runs a build that keeps all of that. No BitMagic dependency.
- `src/BitMagic.X16Prog8.Debugger`: the debug mode X16D loads.
- `vscode/`: the extension (see its README).
- `tools/BitMagic.X16Prog8.SchemaGenerator`: writes `vscode/prog8Project.schema.json`, the schema for `prog8.bitmagic.json`, from BitMagic's project schema (in `../BitMagic`) and `Prog8Settings`. Run it with `dotnet run --project tools/BitMagic.X16Prog8.SchemaGenerator` after changing either; a unit test fails while it's out of date.
- `tests/`: unit tests, DAP tests against a headless X16D (`./daptests.sh`), and the tool that compiles the test programs and takes memory snapshots on the emulator before they run.
- `docs/`: pages for the BitMagic documentation site.

Building the tests needs Java 17+, 64tass and Prog8 12.3.5 (downloaded the first time if `PROG8C` isn't set), and for the snapshots an X16 ROM (`X16_ROM_DIR`, or `../x16-rom/build/x16`).

See `plan.md` for how it works and what's left.
