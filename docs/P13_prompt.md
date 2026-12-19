# CDS P13: choose any model, see every model, see what a round is doing, and ship it in the installer

Model: Sonnet 5.5, effort high. No mouse.

Read `docs\GROUND_TRUTH.md`, `docs\P12_OUTPUT.md` and **`docs\FIXES_FROM_FRONTIS_SESSION_2026-12-19.md`** (the work list). Do its items 1-4
and its tests. `mcp-server\workbench.js` already has the first part of items 1 and 2 (uncommitted): review it, keep or improve it, and
build the rest on it.

## Very important: this program is in use right now
cds-workbench is running on Dan's machine and is driving another project's round (and this one). So:
- **Do not install, upgrade, repair or uninstall ClaudeDevStudio on Dan's machine, and do not stop, restart or replace any running
  ClaudeDevStudio, node or tray process.** Do not copy files into `%LOCALAPPDATA%\ClaudeDevStudio`. Dan installs the new setup himself
  afterwards.
- Test installs only somewhere that cannot touch his: Windows Sandbox if it is enabled, otherwise an install into a scratch folder under
  `F:\Agoral-scratch\cds\p13\` with its own config path, if the installer supports a target folder. If neither is possible, build the setup,
  check its contents (the new `workbench.js` is inside, the default `qwen_config.json` is valid and has the new fields, the upgrade step keeps
  existing keys) and say plainly that a real install test is left for Dan.
- Read Dan's real `qwen_config.json` only to learn its shape; **never print, log or copy his API keys** anywhere. Use test configs with
  fake keys for tests; real calls (the item 1 and 2 tests) use the running workbench's own tools if available, at most a few calls, cheap
  models, a few cents total.

## Rules
Version one up. American spelling. Commit only after the tests pass (local; push only if this repo already pushes); trailer exactly
`Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` and `Claude-Session: https://claude.ai/code/session_01UUn8D2jbStPNXB4znCoV7Q`
(message file without a BOM). Keep `.bak` habits as the repo does. Do not delete any folder outside this round's scratch folder. Every
scripted wait has a hard time limit and ends when the process it waits for ends; never wait for a line of text, or a count of lines, that
may not come. No changes to any other project.

## Output
`docs\P13_OUTPUT.md`: what changed, test results, the new setup file's path and version, and exactly what Dan does to install it on his
machine (and when: after no round is running).
