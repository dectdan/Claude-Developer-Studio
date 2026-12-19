# Fixes for ClaudeDevStudio found while running Frontis / SmartScribe rounds (2026-12-19)

Written by Claude (the chat session that drives rounds through cds-workbench) at Dan's request. Dan: "the entire program needs to be
updated to correct that ... This has an install utility ... we'll have to update it so when it gets installed, it will work correctly.
What you've done is fine for this machine, but for anyone else out in the world, it won't work right."

**State right now:** items 1 and 2 are already changed in `mcp-server\workbench.js` (uncommitted in this repo) and that file was copied by
hand into Dan's installed copy, `%LOCALAPPDATA%\ClaudeDevStudio\mcp-server\workbench.js` (old one kept as `workbench.js.bak-20261219`).
It takes effect when the workbench restarts. **Nothing else was changed:** not the installer, not `Installer\build\`, not the tray app, not
`qwen_config.json`, not the version number. A fresh install anywhere else still gets the old behavior. The round that picks this up must
carry the change through the whole program and the installer, test it, and bump the version.

## 1. `qwen_generate` could not choose a model (CHANGED in workbench.js; needs the rest of the program)
- **Problem:** each provider in `qwen_config.json` has one `model`, and every call used it. The tool had no way to name a model, so the
  newest models on a provider (Qwen 4 Max on OpenRouter, for example) could not be used. A test call asking for `qwen/qwen4-max` silently
  ran `qwen3.5-397b-a17b`: an unknown argument was ignored with no warning.
- **Changed:** an optional `model` argument (exact model id at that provider) overrides the provider's default; the provider's error is
  returned plainly (a wrong model id used to come back as an empty answer); the usage log and the result header name the model actually
  used. OpenRouter is asked for its own cost figure (`usage: { include: true }`) and that figure is used; for other providers, when a
  non-default model is chosen, the cost is marked "est. at default price" because `cost_in` / `cost_out` in the config belong to the
  default model only.
- **Still to do:**
  - The tray app's **Configure AI Keys** window (and `qwen_config.json`'s schema and the default config the installer writes): let the
    user pick each provider's default model from the provider's live list, and optionally a default per mode (code / prose / json / fast /
    cheap / broad). Today a new user is stuck with whatever model ids shipped in the default config, which go stale as providers retire
    models.
  - Look up the price of the chosen model from the provider's model list (OpenRouter, Together and DeepInfra publish it) instead of the
    config's fixed `cost_in` / `cost_out`, so the daily budget check is right for every model.
  - The tool's name says Qwen but it reaches five providers and hundreds of models. Consider a clearer name (e.g. `ai_delegate`) and keep
    `qwen_generate` as an alias so existing prompts keep working.
  - The `code` mode's system prompt says "expert C# and C++ developer". Dan's current projects are Rust, TypeScript and C#. Make it
    language-neutral or let the caller pass the language.

## 2. `list_models` showed only 30 models per provider (CHANGED in workbench.js)
- **Problem:** the list was cut at 30 per provider (OpenRouter has about 450), with no way to search, so a model could not be found.
- **Changed:** optional `search` (case-insensitive part of the model id, e.g. "qwen4") and `limit` (default 30, max 1000); the footer says
  how many more there are.
- **Still to do:** prices are printed in mixed units under one label: Together's figures are dollars per million tokens, OpenRouter's are
  dollars per token, and both say "per tok". Normalize to dollars per million tokens for every provider.

## 3. `claudedev_phase_status` hides what a running round is doing (NOT changed)
- **Problem:** "Latest from Claude" shows only the round's last text messages. During FS-FIX42 and FS-FIX43 it showed the same two
  lines for 40+ minutes while the round was busy (a 30-minute build wait, a long `cargo test`, a 20-minute window test). The driving session
  had to open a 4 MB run log and parse JSON to see whether the round was stuck. That costs the user's plan usage on every check.
- **Wanted:** the status also shows the tool call now running (its command, first ~200 characters), how long it has run, when the run log
  was last written, and the newest tool calls (not only text). A short "looks idle for N minutes" line when nothing has been written for a
  while. This alone would cut the cost of every check a lot.

## 4. Install and update (the point of this note)
- `Installer\build-setup.ps1` builds the setup from the source folders (`Installer\build\mcp-server\workbench.js` is a build copy and
  is still the OLD file). After items 1-3: rebuild the setup, bump the version, and check that a fresh install on a clean machine (or a
  clean user profile) gets the new `workbench.js`, a valid default `qwen_config.json` with the new fields, and that an **upgrade over an
  existing install keeps the user's keys and settings** in `qwen_config.json` while adding any new fields.
- Then Dan's own machine should be on the installed version again, not on the hand-copied file.

## Test (lean)
- `list_models` with `search: "qwen4"` on OpenRouter finds the Qwen 4 models; `limit: 200` shows 200.
- `qwen_generate` with `provider: openrouter, model: <a Qwen 4 id from that list>` answers, and the header names that model and a cost;
  a made-up model id gives the provider's error message, not an empty answer.
- `claudedev_phase_status` on a running phase that is in a long command shows the command and its running time.
- Fresh install and upgrade install as above. No real API keys are printed in any log or output.
