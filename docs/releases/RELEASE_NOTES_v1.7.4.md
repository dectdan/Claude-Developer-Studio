# ClaudeDevStudio v1.7.4

Delegating to another AI model now works with any model at your five providers, and a running phase shows what it is doing. Your memory, your keys and how CDS stores them don't change.

## Changed

- **Any model, not only the one in the config.** The workbench's delegation tool is now `ai_delegate` (`qwen_generate` still works as its old name, with the same arguments). It takes an optional `model` (an exact model id from `list_models`) and, in `code` mode, an optional `language`. A wrong model id returns the provider's own error message, not an empty answer. The result header names the model that ran and its cost.
- **Pick the models in Configure AI Keys.** The tray app's window loads each provider's own model list once the key checks out; choose the default model per provider from it (or type an id), and optionally a model per mode (code, prose, json, fast, cheap, broad) on a second tab. Prices shown are dollars per million tokens, whatever unit the provider uses.
- **Right prices for every model.** The cost of a call comes from OpenRouter's own figure, or from the provider's published price for the model that ran (OpenRouter, Together, DeepInfra); only when neither exists is the config's price used, and the header says "est. at default price". The daily budget check follows.
- **`list_models` can search.** `search` (part of a model id, e.g. `qwen4`) and `limit` (default 30, up to 1000); the end says how many more there are. All providers' prices are in one unit, and models that are not chat models (images, speech) are left out.
- **The `code` mode is language-neutral** (it used to say "C# and C++").
- **Phase status shows what a running phase is doing.** The tool call that is running now (its command or file, the first 200 characters) and for how long, when the run's log was last written, the newest tool calls, and a "looks idle" line when nothing has been written for five minutes and no tool is running. Checking on a long build or test no longer means reading the run log.

## Upgrading

Run the installer over v1.7.3. It backs up your memory store first, as before. Your `qwen_config.json` is kept as it is (keys, models, routes, limits); the installer only adds the new settings it lacks (`config_version`, `mode_models`), backing the file up first when it adds anything. Install when no phase is running: the installer replaces the workbench's files.
