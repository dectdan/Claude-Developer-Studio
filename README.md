# ClaudeDevStudio

ClaudeDevStudio (CDS) gives Claude a memory of your software projects that lasts between chats: what was done, what went wrong and the lesson learned, decisions, and where the last session stopped. It also adds developer tools: a bridge to Visual Studio, a panel that shows code Claude sends you, and optional delegation to other AI providers.

It is free and open source (MIT licence).

## What it needs

- Windows 10 or 11, 64-bit
- [Claude Desktop](https://claude.ai/download)
- Visual Studio 2022 or later: optional, only for the VS Bridge

The installer brings everything else it needs (Node.js, the .NET 8 Desktop Runtime, the Windows App Runtime) and installs them only if they are missing. It works without an internet connection.

## Install

1. Download `ClaudeDevStudio-Setup.exe` from [Releases](https://github.com/dectdan/Claude-Developer-Studio/releases).
2. Run it. Windows asks for administrator permission (to install Node.js and .NET if needed).
3. Quit Claude Desktop fully (right-click its tray icon, Quit; closing the window is not enough) and open it again.

The installer adds two servers to Claude Desktop's settings file (`%APPDATA%\Claude\claude_desktop_config.json`). Your other servers and settings are kept, and the file is backed up first (`claude_desktop_config.json.bak-cds-<date>`). If the file isn't valid JSON, the installer leaves it alone and tells you what to add by hand. If Claude Desktop keeps its own packaged copy of that file (`%LOCALAPPDATA%\Packages\Claude_…\LocalCache\Roaming\Claude\`), the installer updates that copy too, with the same rules.

**Claude Desktop not installed yet?** Install CDS anyway: it adds itself to Claude Desktop's settings ahead of time. Then install [Claude Desktop](https://claude.ai/download), sign in, and quit it fully and reopen it once.

## First use

In a Claude Desktop chat, say:

> Load CDS for C:\path\to\my\project

The first time, CDS creates the project's memory. After that, Claude sees the recent work and the mistakes to avoid at the start of each session, records what it does, and checks a plan against past mistakes before a risky step.

## What each part does

| Part | What it does |
|---|---|
| `claudedevstudio` server | The memory: load (with the project's ground truth), record activity, record and check mistakes, record decisions, handoffs between sessions, search across all projects' memory, lessons for every project, the ground-truth scaffold, stats, chat checkpoints. |
| `cds-workbench` server | Visual Studio state, errors, output, debugger and commands (needs the VS Bridge); showing code and images in the Review Panel; sending a task to another AI provider; fetching a web page; running a phase in Claude Code from the chat (below). |
| VS Bridge | A Visual Studio extension that shares build errors, the Output window's panes (Build, and from 1.5.0 the Debug pane, where a running program's `Debug.WriteLine` and trace output appear, or any other pane) and debugger state with Claude. It answers only programs on your own PC, not web pages. |
| Review Panel | A local page (`http://127.0.0.1:63000`) where code and images from Claude appear. |
| Tray app | Starts with Windows; opens the Dashboard; **Configure AI Keys**; **Claude Code** (install, update, sign in or set up: whatever the next step is, below); a notification when a phase finishes, asks a question, is stopped or fails (**Phase notifications** turns it off). |
| Dashboard | Browse the memory; the **Phases** page shows what each phase run from a chat did and said. |
| `claudedev` | The command-line tool that reads and writes the memory. |

## Claude Code

If you also use [Claude Code](https://code.claude.com), CDS works there by itself, without Claude having to remember to call it, and chats in Claude Desktop can run phases in it (below). **When the installer finds Claude Code (2.1 or later), the "Also set up Claude Code" box on its last page is ticked**; untick it to leave Claude Code alone. When Claude Code isn't installed, the last page says how to get it: in PowerShell, `irm https://claude.ai/install.ps1 | iex` ([Claude Code's setup page](https://code.claude.com/docs/en/setup)), then run `claude` once in a new terminal to sign in, then set it up from the tray app.

**What it does,** in each Claude Code session started in a project folder (one with `.git`, `docs\`, a solution or project file, or `package.json`/`pyproject.toml`/`Cargo.toml`/`go.mod`):
- when the session starts, Claude gets the same context as `claudedev_load` (the last handoff, the ground truth's status, recent mistakes);
- before the context is compacted and when the session ends, an automatic handoff is saved (the last request, the files edited, Claude's last reply). It never replaces a handoff Claude wrote itself;
- each file Claude edits gets one line in the project's activity (once per file per session);
- Claude Code gets the CDS tools (both servers).

It never blocks Claude Code: the hook always succeeds, does nothing outside project folders, and writes any error to `%LOCALAPPDATA%\ClaudeDevStudio\hooks.log`.

**Turn it on:** the installer's ticked box, the tray app's **Set up Claude Code…**, or `claudedev claude-code setup`. A silent install (`ClaudeDevStudio-Setup.exe /S`) sets it up when it finds Claude Code; `/CLAUDECODE=0` leaves it out, `/CLAUDECODE=1` sets it up regardless. Start a new Claude Code session afterwards. **Check it:** `claudedev claude-code status` says which of these holds, and the next step: not installed, too old, installed but not signed in, not set up, ready. The tray app's Claude Code item offers the same next step (open the install page, open a terminal running `claude update` or `claude` to sign in, or set it up). **Turn it off:** the tray app's **Remove from Claude Code…**, or `claudedev claude-code remove` (later installs then leave it off until you set it up again); uninstalling CDS does it too.

**What it changes** (each file is backed up first as `<file>.bak-cds-<date>`; everything else in it is kept; a file that isn't valid JSON is left alone):
- `%USERPROFILE%\.claude\settings.json`: four entries under `"hooks"` (`SessionStart`, `PreCompact`, `SessionEnd`, `PostToolUse`), each running `node.exe …\ClaudeDevStudio\mcp-server\cds-hook.js`. Remove takes out only entries that run `cds-hook.js`.
- Claude Code's user-scope MCP servers: `claudedevstudio` and `cds-workbench`, added with `claude mcp add --scope user` when `claude.exe` is on your PATH, otherwise written to the `"mcpServers"` of `%USERPROFILE%\.claude.json`.

(`CLAUDE_CONFIG_DIR`, if you set it, moves both files, as it does for Claude Code.)

## Where your data lives

Memory is stored in your Documents folder, in `Documents\ClaudeDevStudio\Projects\<project folder name>\` (plain text and JSON files). If your Documents folder is moved, for example by OneDrive, CDS uses the moved folder.

## Backups, and moving to another PC

- **Backed up daily, automatically.** Once a day (on the first time Claude loads a project, in the background, and from the tray app), and **before every upgrade** (the installer does it), CDS zips your whole memory store (every project, the lessons for every project) into `Documents\ClaudeDevStudio\Backups\store\`. It keeps the newest 14 daily backups and the newest 4 made before an upgrade; backups you make yourself are never deleted. `claudedev backup --all` makes one now; `claudedev backups` lists them; the Dashboard's **Backups** page shows them and the newest one's age.
- **Synced?** `claudedev backup --status` (also the last line of `claudedev status`, and the tray icon's **Memory backups** menu) says in one line whether your memory is in OneDrive and synced, whether OneDrive is running, and when the newest backup was made. A synced folder alone is not a backup (a damaged file syncs too); the daily zips are.
- **Moving to a new PC:** `claudedev export [file]` (or the tray menu's **Export memory…**) puts the whole store in one zip. On the new PC, after installing CDS: `claudedev import <file>` (or **Import memory…**). Import **merges**: it adds the projects and entries that are missing, never removes anything and never adds an entry twice (an entry that is already there is skipped; one whose ID is taken gets the next free ID); of two different `session_handoff.md` files the newer is kept and the other goes into `HANDOFFS.jsonl`. It backs up the current store first, and `--dry-run` shows what it would add without writing. If your Documents folder is in OneDrive, a new PC signed in to the same account gets the memory by itself; memory is found by the project folder's **name**, so the project can live at another path.
- **Restore** replaces instead of merging: `claudedev restore <backup .zip>` puts every file of the backup back as it was then (it asks first, or `--yes`; it backs up the current store first; files that aren't in the backup are left alone). Use import to combine two PCs' memory, restore to go back to a backup.
- **Two PCs at once:** if two PCs write the same memory file before OneDrive syncs, OneDrive keeps both and names one after the PC (`MISTAKES-DESKTOP-ABC123.jsonl`). CDS finds such copies, merges their entries into the main file (no duplicates), moves the copy to `Backups\conflicts\` and says so in one line when Claude loads the project.
- The old `claudedev git …`, `cloud …` and `sync` commands were removed in 1.7.0 (they could lose entries or did nothing); export and import replace them.

Nothing leaves your PC except calls you ask for: an AI provider when you ask Claude to delegate to one, a web page you ask Claude to fetch, and a key check when you save a key. The tray app also asks GitHub whether a newer release exists when it starts; it sends nothing about you or your projects.

## AI provider keys (optional)

The workbench can send tasks to Together, Groq, DeepInfra, Fireworks or OpenRouter, with your own key. Enter keys in the tray app (**Configure AI Keys**); each key is checked with its provider as you enter it, and the window then loads that provider's own model list so you can choose a default model per provider (and, on the second tab, per mode). Claude names any model of those providers with the `model` argument of `ai_delegate` (`list_models` searches the lists). Keys are stored only on your PC, in `%LOCALAPPDATA%\ClaudeDevStudio\mcp-server\qwen_config.json`. No keys ship with CDS, upgrades keep yours, and CDS never uploads them anywhere except to the provider they belong to.

## Uninstall

Settings › Apps › ClaudeDevStudio › Uninstall (or the Uninstall shortcut in the Start menu). It removes the program and its two entries in Claude Desktop's settings (your other servers stay), CDS's hooks and servers from Claude Code if you set that up (the rest of your Claude Code settings stay), and the VS Bridge from Visual Studio. **Your memory in `Documents\ClaudeDevStudio` is kept.** The AI keys file is removed with the program. Node.js and .NET stay installed.

## Working with ground truths

CDS works best when each project keeps its state in one file, `docs\GROUND_TRUTH.md`: what the project is, its status (one current paragraph, ending with a **Next:** line), decisions, open questions, known problems and the plan. It is the current state, not a log: old facts are replaced; the history is in CDS's memory, the `docs\Pn_OUTPUT.md` files and git.

**What load shows**, in this order and kept short (it aims at 8,000 characters and never passes 12,000): the last handoff and how old it is; the ground truth's title, "Last updated" line, the end of its Status section and its Next line; one line naming the project's rules (`docs\HOW_WE_WORK.md`, `docs\CONVENTIONS.md`) to read before changing anything, when they are there; the questions still open; the newest `docs\P*_OUTPUT.md` (its first section and a list of the rest); then the recorded mistakes, decisions, patterns and recent activity. Anything cut says which file holds the rest.

**Search and lessons for every project.** `claudedev_search` finds past mistakes, decisions, handoffs and activity by words, in one project or all of them ("curly quotes PowerShell"), one short line per hit with the file it came from; it only reads. A lesson that holds everywhere ("ask Windows for the Documents folder; it may be on OneDrive") can be recorded once with `claudedev_record_lesson`: load then shows it in every project (a short section after the project's own mistakes, the most relevant first), and `claudedev_check_mistake` checks plans against it. Lessons live in `Documents\ClaudeDevStudio\LESSONS.jsonl`; `claudedev lesson list`, `lesson edit <id> <json>` and `lesson remove <id>` manage them.

**No ground truth yet?** Load says so, and Claude offers `claudedev_scaffold`. With your OK it creates `docs\GROUND_TRUTH.md`, `docs\CONVENTIONS.md` (how code gets written: read before editing, back up, one task at a time and verify it, no secrets) and `docs\HOW_WE_WORK.md` (working in a chat with you, the loop below, the prompt and the output, what to do when a session stops early) from short templates. It never overwrites a file, and it never runs without your OK: it's your repository.

**Using CDS in a Claude Desktop project.** Add one line to the project's instructions: `Load CDS for <project folder>` (for example `Load CDS for D:\Projects\MyApp`). Each chat then starts with the project's memory, and load points it at the rules, which come from the project's `docs\HOW_WE_WORK.md` and `docs\CONVENTIONS.md` (`claudedev_scaffold` adds them). There's no need to paste the rules into the instructions; that one line replaces them. In Claude Code, with CDS's hooks set up, load runs by itself.

**The loop:**
1. A planning session writes the next prompt, `docs\Pn_prompt.md`.
2. Claude Code carries it out and writes `docs\Pn_OUTPUT.md` (your steps first, results with evidence, what wasn't done), then updates the ground truth.
3. The planner checks the output and writes the next prompt. Before stopping, Claude writes a handoff (`claudedev_handoff`), so the next session starts where this one stopped.

## Running phases from chat

The loop above can run from one Claude Desktop chat: Claude plans there, starts [Claude Code](https://code.claude.com) on the prompt, checks on it, answers it, and reads the output. Claude Code must be installed and signed in on the PC; the work uses **your own Claude Code sign-in and plan**. Windows only.

**Three ways to run a phase** (you choose; `mode` when starting it):
- **Collaborative** (the default): Claude Code runs headless. When it asks something, Claude in the chat answers by itself only if the answer follows from the ground truth or what's already decided, is easily undone, and is technical; anything that changes the scope, the cost or the product's direction, can't be undone, or is a matter of taste comes to you, with the options and Claude's recommendation. Either way, the chat tells you what was asked and what was answered.
- **Delegated:** headless; Claude in the chat answers every question itself and tells you afterwards.
- **Manual:** a Claude Code window opens in the project (Windows Terminal if you have it) with the prompt as its first message, in your own permission mode: you watch it and approve what it asks. (The first time in a folder, Claude Code asks whether you trust it.)

1. The chat writes (or you write) `docs\P8_prompt.md` in the project. A phase starts only from a prompt file, never from free text, so you can read it first.
2. **`claudedev_phase_start`** (`project_path`, `phase` such as `P8`; optional `mode`, `model`, `effort`, `allowed_tools`) starts `claude -p "Read docs\P8_prompt.md and carry it out…"` in the project, in the background, and returns at once (manual mode: opens the window). One phase per project at a time.
3. **`claudedev_phase_status`** shows whether it is running, finished or stopped, the mode and what to do with a question, for how long, how many tool calls, any permission denials, Claude's latest words, the result, a question (a `QUESTION:` block comes back word for word: the question, the options, its recommendation), whether `docs\P8_OUTPUT.md` exists, and how to open the whole conversation in Claude Code (`claude --resume <session>`). Every 15–20 minutes is plenty; phases often take an hour or two.
4. **`claudedev_phase_reply`** answers a finished run (a question, or "go on"): the same session continues with the same model, effort and tools.
5. **`claudedev_phase_stop`** ends it: first with Ctrl+C, so Claude Code ends its turn and runs its SessionEnd hooks (with CDS's Claude Code hooks, that writes the automatic handoff), and only if that doesn't end it within 15 seconds, by force. Status says which. A manual run is your window: Stop asks you to close it, unless told to end it (`force`).
6. The chat reads `docs\P8_OUTPUT.md`, checks the work, updates the ground truth and writes the next prompt.

**Questions.** A phase that truly needs a decision ends its turn with a `QUESTION:` block: the question, numbered options with their consequences, and `RECOMMENDATION:` (the scaffold's `docs\HOW_WE_WORK.md` describes it). Status passes it on word for word, so the chat can put it to you exactly as asked.

**Watching it.** The Dashboard's **Phases** page lists a project's phases and shows one as a readable conversation (Claude's messages, one line per tool call, results folded away, a question highlighted), refreshing while it runs, with **Stop**, **Open in Claude Code** and **Open folder**. It never answers a question itself: answers go through the chat (or your own Claude Code window). The tray app shows a Windows notification when a phase finishes, asks a question, is stopped or fails; clicking it opens the Phases page on that phase.

**What starting a phase does.** It starts an agent that reads and edits files and runs commands in that project **without asking you**, with the tools listed: by default Read, Edit, Write, Glob, Grep, Bash, PowerShell, Monitor (it watches a long command's output; its commands follow the same rules as Bash), WebFetch, WebSearch and CDS's memory tools. The permission mode is `acceptEdits`; CDS never uses `--dangerously-skip-permissions` or `bypassPermissions`, so anything outside the listed tools is still refused by Claude Code (Status lists the refusals). It refuses folders that aren't projects, the home folder, Windows, Program Files and drive roots. Your own Claude Code settings and hooks apply, as in any Claude Code session.

**Long steps.** A phase may wait a long time for its own work: CDS sets `CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS` and `BASH_MAX_TIMEOUT_MS` to 60 minutes for the run (unless you set them yourself), so Claude Code waits up to an hour of idle time for background work it started, and a build or test suite can run in the foreground for up to an hour (Claude Code's defaults are 10 minutes each). Phase prompts should still say to run long steps in the foreground.

**Claude Desktop asks you before each tool call** of a local MCP server ([modelcontextprotocol.io: How Approval Works](https://modelcontextprotocol.io/docs/develop/connect-local-servers)), so you see `claudedev_phase_start` and its prompt file before anything runs. If you chose "always allow" for these tools, it won't ask again; leave `claudedev_phase_start` on asking if you want to approve each phase.

**Stopping it:** `claudedev_phase_stop`, or end the `claude.exe` and `node.exe` processes in Task Manager. A phase keeps running if you close Claude Desktop (it is started outside Claude Desktop's processes), and Status and Stop work from a new chat.

**Where things are:** in the project's `docs\`: `P8_run.log` (Claude Code's stream-json output; a reply is appended), `P8_run.err`, `P8_run.json` (the run's record: the mode, pids, times, the command, how it ended), and `cds_phase.lock` while a phase runs (a manual run has no log: Status reads the session's own transcript). `Documents\ClaudeDevStudio\phases.json` lists the runs started from chats (the tray app and the Dashboard read it). A second run of the same phase moves the old files to `docs\phase_runs\`. Add `docs/*_run.*`, `docs/cds_phase.lock` and `docs/phase_runs/` to the project's `.gitignore` if you don't want them in git.

## Problems and questions

Open an issue: [github.com/dectdan/Claude-Developer-Studio/issues](https://github.com/dectdan/Claude-Developer-Studio/issues). Say what you did, what happened, and your Windows version. Or write to support@gainpublications.com.

## Building from source

`Installer\build-setup.ps1` builds everything and the installer (needs the .NET 8 SDK, Node.js, NSIS, and Visual Studio or Build Tools 2022+ with the extension SDK). See `docs\GROUND_TRUTH.md`, section 10.

## Licence

MIT. Copyright © 2026 Daniel E Gain. Developed with Claude (Anthropic).
