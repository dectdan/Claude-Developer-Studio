using System;
using System.Windows.Forms;
using System.Drawing;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Win32;
using ClaudeDevStudio.Memory;

namespace ClaudeDevStudio.TrayApp
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Create and run the tray application
            using (var trayApp = new TrayApplication())
            {
                Application.Run();
            }
        }
    }

    public class TrayApplication : IDisposable
    {
        private NotifyIcon? _trayIcon;
        private ContextMenuStrip? _contextMenu;
        private ToolStripMenuItem _claudeCodeItem = null!;
        private Process? _mcpServerProcess;
        private UpdateInfo? _availableUpdate;
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        // What clicking the current balloon does (an update's download page, or a phase on the Dashboard).
        private Action? _balloonAction;
        private PhaseWatcher? _phaseWatcher;
        private ToolStripMenuItem _phaseNotifyItem = null!;
        // Claude Code's state from `claudedev claude-code status` (P9): not-installed, too-old,
        // not-signed-in, not-set-up, ready; null until the first check has run.
        private string? _ccState;
        private string _ccNext = "";
        private string _ccVersion = "";
        private DateTime _ccChecked = DateTime.MinValue;
        private int _ccChecking;
        private readonly System.Threading.SynchronizationContext? _ui;
        private ToolStripMenuItem _memoryItem = null!;
        private ToolStripMenuItem _memoryStatusItem = null!;
        private System.Windows.Forms.Timer? _backupTimer;
        private int _cliBusy;

        public TrayApplication()
        {
            InitializeTrayIcon();
            _ui = System.Threading.SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            StartMCPServer();
            CheckFirstRun();
            StartPhaseWatcher();
            RefreshClaudeCodeState();
            StartBackupTimer();

            // Check for updates asynchronously (don't block startup)
            Task.Run(async () => await CheckForUpdatesAsync());
        }

        private void InitializeTrayIcon()
        {
            _contextMenu = new ContextMenuStrip();
            _contextMenu.Items.Add("Open Dashboard", null, OnOpenDashboard);
            _contextMenu.Items.Add("Phases...", null, (s, e) => OpenDashboardPhases(null, null));
            _contextMenu.Items.Add("View Activity", null, OnViewActivity);
            // Backups, export and import of the whole memory store (P10), all done by the CLI.
            _memoryItem = new ToolStripMenuItem("Memory backups");
            _memoryStatusItem = new ToolStripMenuItem("…") { Enabled = false };
            _memoryItem.DropDownItems.Add(_memoryStatusItem);
            _memoryItem.DropDownItems.Add(new ToolStripSeparator());
            _memoryItem.DropDownItems.Add("Back up now", null, OnBackupNow);
            _memoryItem.DropDownItems.Add("Export memory...", null, OnExportMemory);
            _memoryItem.DropDownItems.Add("Import memory...", null, OnImportMemory);
            _memoryItem.DropDownItems.Add("Open backups folder", null, (s, e) => OpenFolder(StoreBackups.Folder));
            _contextMenu.Items.Add(_memoryItem);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add("Link Claude Desktop...", null, OnLinkClaudeDesktop);
            _claudeCodeItem = new ToolStripMenuItem("Claude Code...", null, OnClaudeCode);
            _contextMenu.Items.Add(_claudeCodeItem);
            _contextMenu.Opening += (s, e) =>
            {
                UpdateMemoryItem();
                UpdateClaudeCodeItem();
                if ((DateTime.Now - _ccChecked).TotalSeconds > 60) RefreshClaudeCodeState();
            };
            _phaseNotifyItem = new ToolStripMenuItem("Phase notifications") { CheckOnClick = true, Checked = PhaseNotificationsOn() };
            _phaseNotifyItem.CheckedChanged += (s, e) => SetPhaseNotifications(_phaseNotifyItem.Checked);
            _contextMenu.Items.Add(_phaseNotifyItem);
            _contextMenu.Items.Add("Configure AI Keys...", null, OnConfigureAiKeys);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add("Pending Approvals (0)", null, OnPendingApprovals);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add("Check for Updates...", null, OnCheckUpdates);
            _contextMenu.Items.Add("Settings", null, OnSettings);
            _contextMenu.Items.Add("About", null, OnAbout);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add("Exit", null, OnExit);

            // Load embedded icon
            Icon? appIcon = null;
            try
            {
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                var resourceName = "ClaudeDevStudio.TrayApp.icon.ico";
                using (var stream = assembly.GetManifestResourceStream(resourceName))
                {
                    if (stream != null)
                    {
                        appIcon = new Icon(stream);
                    }
                }
            }
            catch
            {
                // Fallback to system icon if loading fails
                appIcon = SystemIcons.Application;
            }

            _trayIcon = new NotifyIcon
            {
                Text = "ClaudeDevStudio",
                Icon = appIcon ?? SystemIcons.Application,
                ContextMenuStrip = _contextMenu,
                Visible = true
            };

            _trayIcon.DoubleClick += OnOpenDashboard;
            _trayIcon.BalloonTipClicked += (s, e) => _balloonAction?.Invoke();
        }

        // ---------------------------------------------------------------------------------------
        // Phase notifications (P9): a phase in any project finishes, asks a question, is stopped or
        // fails -> a Windows notification; clicking it opens the Dashboard's Phases page on it.
        // ---------------------------------------------------------------------------------------

        private static bool PhaseNotificationsOn()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\ClaudeDevStudio", false);
                return key?.GetValue("PhaseNotifications") is not int v || v != 0;
            }
            catch { return true; }
        }

        private static void SetPhaseNotifications(bool on)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\ClaudeDevStudio");
                key.SetValue("PhaseNotifications", on ? 1 : 0, RegistryValueKind.DWord);
            }
            catch { /* the menu still shows the choice for this session */ }
        }

        private void StartPhaseWatcher()
        {
            _phaseWatcher = new PhaseWatcher();
            _phaseWatcher.Changed += ev =>
            {
                // CDS_TRAY_EVENT_LOG (tests only): each event as a line, whether or not Windows shows it
                // (Do Not Disturb keeps notifications off the screen).
                var testLog = Environment.GetEnvironmentVariable("CDS_TRAY_EVENT_LOG");
                if (!string.IsNullOrEmpty(testLog))
                {
                    try { File.AppendAllText(testLog, $"{DateTime.Now:O}\t{(_phaseNotifyItem.Checked ? "shown" : "off")}\t{ev.Title}\t{ev.Text}\t{ev.Project}\t{ev.Phase}{Environment.NewLine}"); } catch { }
                }
                if (_trayIcon == null || !_phaseNotifyItem.Checked) return;
                _balloonAction = () => OpenDashboardPhases(ev.Project, ev.Phase);
                _trayIcon.ShowBalloonTip(15000, ev.Title, ev.Text, ToolTipIcon.Info);
            };
            _phaseWatcher.Start();
        }

        // The Dashboard on its Phases page (on a project and phase when given).
        private void OpenDashboardPhases(string? project, string? phase)
        {
            var exePath = Path.Combine(DashboardDir(), "ClaudeDevStudio.Dashboard.exe");
            if (!File.Exists(exePath))
            {
                MessageBox.Show("Dashboard not found. Please reinstall ClaudeDevStudio.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            var psi = new ProcessStartInfo(exePath) { UseShellExecute = false };
            psi.ArgumentList.Add("--phases");
            if (!string.IsNullOrEmpty(project)) psi.ArgumentList.Add(project);
            if (!string.IsNullOrEmpty(phase)) psi.ArgumentList.Add(phase);
            try { Process.Start(psi); }
            catch (Exception ex) { MessageBox.Show($"Failed to launch Dashboard: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        // ---------------------------------------------------------------------------------------
        // Memory backups (P10): the daily store backup (claudedev backup --auto, checked every hour,
        // the first time two minutes after start: it makes one only if today's is missing), the sync
        // line, Back up now, Export and Import. The CLI does every write.
        // ---------------------------------------------------------------------------------------

        private void StartBackupTimer()
        {
            _backupTimer = new System.Windows.Forms.Timer { Interval = 2 * 60 * 1000 };
            _backupTimer.Tick += (s, e) =>
            {
                _backupTimer.Interval = 60 * 60 * 1000;
                Task.Run(() => RunCli(new[] { "backup", "--auto" }, 10 * 60 * 1000));
            };
            _backupTimer.Start();
        }

        private void UpdateMemoryItem()
        {
            try
            {
                var newest = StoreBackups.Newest();
                var r = SyncStatus.Detect();
                var sync = !r.InOneDrive ? "Not in a synced folder" : r.OneDriveRunning ? "In OneDrive (synced)" : "OneDrive isn't running";
                var backed = newest == null ? "no backup yet" : $"newest backup {StoreBackups.Age(newest.Created)}";
                _memoryStatusItem.Text = $"{sync}; {backed}";
                _memoryStatusItem.ToolTipText = SyncStatus.Line(r, newest);
                _memoryItem.ToolTipText = _memoryStatusItem.ToolTipText;
            }
            catch { _memoryStatusItem.Text = "(status unknown)"; }
        }

        // Runs claudedev.exe hidden; (exit code, everything it printed).
        private static (int code, string output) RunCli(string[] args, int timeoutMs)
        {
            try
            {
                var psi = CliStartInfo();
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p == null) return (-1, "claudedev.exe did not start");
                var err = p.StandardError.ReadToEndAsync();
                var output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, output + "\n(timed out)"); }
                return (p.ExitCode, (output + err.Result).Trim());
            }
            catch (Exception ex) { return (-1, $"claudedev.exe could not run: {ex.Message}"); }
        }

        // A long CLI job off the UI thread; the result in a message box.
        private void RunCliThen(string[] args, Action<int, string> done)
        {
            if (System.Threading.Interlocked.Exchange(ref _cliBusy, 1) == 1)
            {
                MessageBox.Show("A backup, export or import is still running.", "ClaudeDevStudio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Task.Run(() =>
            {
                var (code, output) = RunCli(args, 30 * 60 * 1000);
                _ui?.Post(_ => { System.Threading.Interlocked.Exchange(ref _cliBusy, 0); done(code, output); }, null);
            });
        }

        private void OnBackupNow(object? sender, EventArgs e)
        {
            RunCliThen(new[] { "backup", "--all" }, (code, output) =>
                MessageBox.Show(output, code == 0 ? "Memory backed up" : "Backup failed", MessageBoxButtons.OK,
                    code == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error));
        }

        private void OnExportMemory(object? sender, EventArgs e)
        {
            using var dlg = new SaveFileDialog
            {
                Title = "Export ClaudeDevStudio memory",
                Filter = "Zip file (*.zip)|*.zip",
                FileName = $"ClaudeDevStudio-export-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                OverwritePrompt = false
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;
            if (File.Exists(dlg.FileName))
            {
                MessageBox.Show($"{dlg.FileName} already exists. Choose another name.", "Export memory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            RunCliThen(new[] { "export", dlg.FileName }, (code, output) =>
                MessageBox.Show(output, code == 0 ? "Memory exported" : "Export failed", MessageBoxButtons.OK,
                    code == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error));
        }

        // Open, then the dry run's summary, then confirm (the import backs the store up first).
        private void OnImportMemory(object? sender, EventArgs e)
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Import ClaudeDevStudio memory (an export or a backup)",
                Filter = "Zip file (*.zip)|*.zip",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            if (dlg.ShowDialog() != DialogResult.OK) return;
            var file = dlg.FileName;
            RunCliThen(new[] { "import", file, "--dry-run" }, (code, preview) =>
            {
                if (code != 0)
                {
                    MessageBox.Show(preview, "Can't import this file", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                var answer = MessageBox.Show(preview + "\n\nImport it? It adds what's missing, never removes or duplicates an entry, and backs up your current memory first.",
                    "Import memory", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
                RunCliThen(new[] { "import", file }, (c2, result) =>
                    MessageBox.Show(result, c2 == 0 ? "Memory imported" : "Import failed", MessageBoxButtons.OK,
                        c2 == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error));
            });
        }

        private static void OpenFolder(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "ClaudeDevStudio", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        // ---------------------------------------------------------------------------------------
        // Claude Code's state (P9), checked in the background: `claudedev claude-code status`.
        // ---------------------------------------------------------------------------------------

        // The installed CLI. CDS_CLI_PATH replaces it for tests only (P11: the export message read
        // through this very code against a newly built CLI); normal use never sets it.
        private static string ClaudeDevExe() =>
            Environment.GetEnvironmentVariable("CDS_CLI_PATH") is { Length: > 0 } test ? test : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeDevStudio", "CLI", "claudedev.exe");

        // claudedev.exe hidden, its output read back. The CLI writes UTF-8 to a pipe; the reader must say
        // so, because .NET's default here (no console) is the ANSI code page, which turned "✓" and "→"
        // into "âœ"" and "â†'" in v1.7.0's Export message (P11).
        private static ProcessStartInfo CliStartInfo() => new ProcessStartInfo(ClaudeDevExe())
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };

        private void RefreshClaudeCodeState()
        {
            if (System.Threading.Interlocked.Exchange(ref _ccChecking, 1) == 1) return;
            Task.Run(() =>
            {
                string? state = null, next = "", version = "";
                try
                {
                    var psi = CliStartInfo();
                    psi.ArgumentList.Add("claude-code");
                    psi.ArgumentList.Add("status");
                    using var p = Process.Start(psi);
                    if (p != null)
                    {
                        var errTask = p.StandardError.ReadToEndAsync();
                        var output = p.StandardOutput.ReadToEnd();
                        p.WaitForExit(60000);
                        foreach (var raw in output.Split('\n'))
                        {
                            var line = raw.Trim();
                            if (line.StartsWith("State:")) state = line.Substring(6).Trim();
                            else if (line.StartsWith("Next:")) next = line.Substring(5).Trim();
                            else if (line.StartsWith("Claude Code:")) version = line.Substring(12).Trim();
                        }
                    }
                }
                catch { /* the CLI isn't there: fall back to the settings file below */ }
                _ui?.Post(_ =>
                {
                    _ccState = state;
                    _ccNext = next;
                    _ccVersion = version;
                    _ccChecked = DateTime.Now;
                    System.Threading.Interlocked.Exchange(ref _ccChecking, 0);
                    UpdateClaudeCodeItem();
                }, null);
            });
        }

        // The menu item offers the next step for the state.
        private void UpdateClaudeCodeItem()
        {
            _claudeCodeItem.Text = _ccState switch
            {
                "not-installed" => "Install Claude Code...",
                "too-old" => "Update Claude Code...",
                "not-signed-in" => "Sign in to Claude Code...",
                "not-set-up" => "Set up Claude Code...",
                "ready" => "Remove from Claude Code...",
                _ => ClaudeCodeIsSetUp() ? "Remove from Claude Code..." : "Set up Claude Code...",
            };
            _claudeCodeItem.ToolTipText = string.IsNullOrEmpty(_ccNext) ? null : _ccNext;
        }

        // A terminal the user can see, running a command (Windows Terminal if there is one).
        private static void OpenTerminal(string command)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
            ProcessStartInfo psi;
            if (File.Exists(wt))
            {
                psi = new ProcessStartInfo(wt) { UseShellExecute = false, WorkingDirectory = home };
                foreach (var a in new[] { "-d", home, "cmd.exe", "/k", command }) psi.ArgumentList.Add(a);
            }
            else
            {
                psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = true, WorkingDirectory = home, Arguments = "/k " + command };
            }
            Process.Start(psi);
        }

        private async Task CheckForUpdatesAsync()
        {
            try
            {
                var updateInfo = await UpdateChecker.CheckForUpdatesAsync();
                
                if (updateInfo.UpdateAvailable)
                {
                    _availableUpdate = updateInfo;
                    
                    // Show balloon notification
                    if (_trayIcon != null)
                    {
                        _balloonAction = () => OnUpdateBalloonClicked(null, EventArgs.Empty);
                        _trayIcon.BalloonTipTitle = "Update Available";
                        _trayIcon.BalloonTipText = $"ClaudeDevStudio {updateInfo.LatestVersion} is available! Click to download.";
                        _trayIcon.BalloonTipIcon = ToolTipIcon.Info;
                        _trayIcon.ShowBalloonTip(10000); // Show for 10 seconds
                    }
                }
            }
            catch
            {
                // Silently fail - don't interrupt user experience
            }
        }

        private void OnCheckUpdates(object? sender, EventArgs e)
        {
            // Manual update check
            Task.Run(async () =>
            {
                try
                {
                    var updateInfo = await UpdateChecker.CheckForUpdatesAsync();
                    
                    if (updateInfo.UpdateAvailable)
                    {
                        _availableUpdate = updateInfo;
                        
                        var result = MessageBox.Show(
                            $"Update Available!\n\n" +
                            $"Current Version: {updateInfo.CurrentVersion}\n" +
                            $"Latest Version: {updateInfo.LatestVersion}\n\n" +
                            $"Would you like to download the update?",
                            "Update Available",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Information);
                        
                        if (result == DialogResult.Yes && updateInfo.DownloadUrl != null)
                        {
                            UpdateChecker.OpenDownloadPage(updateInfo.DownloadUrl);
                        }
                    }
                    else
                    {
                        MessageBox.Show(
                            $"You're running the latest version ({updateInfo.CurrentVersion})!",
                            "No Updates Available",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        $"Failed to check for updates:\n{ex.Message}",
                        "Update Check Failed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            });
        }

        private void OnUpdateBalloonClicked(object? sender, EventArgs e)
        {
            if (_availableUpdate?.DownloadUrl != null)
            {
                UpdateChecker.OpenDownloadPage(_availableUpdate.DownloadUrl);
            }
        }

        private void StartMCPServer()
        {
            // MCP server is now started by Claude Desktop via config
            // No need to start it here
        }

        private void CheckFirstRun()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\ClaudeDevStudio", false);
                if (key == null || key.GetValue("FirstRunComplete") == null)
                {
                    // Show welcome balloon
                    _trayIcon?.ShowBalloonTip(
                        5000,
                        "ClaudeDevStudio Installed!",
                        "Restart Claude Desktop to enable integration.",
                        ToolTipIcon.Info);

                    // Mark as complete
                    using var writeKey = Registry.CurrentUser.CreateSubKey(@"Software\ClaudeDevStudio");
                    writeKey.SetValue("FirstRunComplete", 1);
                }
            }
            catch
            {
                // Ignore registry errors
            }
        }

        // The AI models window (P13): keys, and each provider's default model picked from the provider's own
        // live list (so it never goes stale), plus an optional model per mode (code, prose, ...).
        private static readonly HttpClient _listClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        private static readonly System.Collections.Generic.Dictionary<string, string> _chatUrls = new()
        {
            ["together"]   = "https://api.together.xyz/v1/chat/completions",
            ["groq"]       = "https://api.groq.com/openai/v1/chat/completions",
            ["deepinfra"]  = "https://api.deepinfra.com/v1/openai/chat/completions",
            ["fireworks"]  = "https://api.fireworks.ai/inference/v1/chat/completions",
            ["openrouter"] = "https://openrouter.ai/api/v1/chat/completions",
        };

        private void OnConfigureAiKeys(object? sender, EventArgs e)
        {
            var cfgPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClaudeDevStudio", "mcp-server", "qwen_config.json");

            var providerIds = ModelCatalog.Providers;
            var modes = ModelCatalog.Modes;
            var keys = providerIds.ToDictionary(p => p, _ => "");
            var defaultModels = providerIds.ToDictionary(p => p, _ => "");
            var routing = new System.Collections.Generic.Dictionary<string, string>
            {
                ["code"] = "together", ["prose"] = "deepinfra", ["json"] = "groq",
                ["fast"] = "groq", ["cheap"] = "deepinfra", ["broad"] = "fireworks",
            };
            var modeModels = modes.ToDictionary(m => m, _ => "");
            if (File.Exists(cfgPath))
            {
                try
                {
                    var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(cfgPath));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("providers", out var providers))
                    {
                        foreach (var key in providerIds)
                        {
                            if (!providers.TryGetProperty(key, out var prov)) continue;
                            if (prov.TryGetProperty("api_key", out var apiKey)) keys[key] = apiKey.GetString() ?? "";
                            if (prov.TryGetProperty("model", out var mdl)) defaultModels[key] = mdl.GetString() ?? "";
                        }
                    }
                    if (root.TryGetProperty("routing_defaults", out var rd))
                        foreach (var m in modes)
                            if (rd.TryGetProperty(m, out var rv) && rv.GetString() is string rs && providerIds.Contains(rs)) routing[m] = rs;
                    if (root.TryGetProperty("mode_models", out var mm))
                        foreach (var m in modes)
                            if (mm.TryGetProperty(m, out var mv)) modeModels[m] = mv.GetString() ?? "";
                }
                catch { }
            }

            var lists = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<ModelInfo>>();

            var form = new Form
            {
                Text = "Configure AI Models and Keys",
                Width = 660, Height = 700,
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false
            };
            var tabs = new TabControl { Left = 10, Top = 10, Width = 626, Height = 600 };
            var tabKeys = new TabPage("Keys and default models") { Padding = new Padding(10) };
            var tabModes = new TabPage("Model per mode") { Padding = new Padding(10) };
            tabs.TabPages.Add(tabKeys);
            tabs.TabPages.Add(tabModes);
            form.Controls.Add(tabs);

            var providerList = new[]
            {
                ("together",   "Together AI  (Qwen3-Coder-480B — best for code)",  "together.ai"),
                ("groq",       "Groq  (fastest responses, good for iteration)",      "console.groq.com"),
                ("deepinfra",  "DeepInfra  (cheapest, bulk text)",                  "deepinfra.com"),
                ("fireworks",  "Fireworks  (broad model catalog, image gen)",       "fireworks.ai"),
                ("openrouter", "OpenRouter  (aggregator, 300+ models, fallback)",   "openrouter.ai"),
            };

            var fields = new System.Collections.Generic.Dictionary<string, TextBox>();
            var statusLabels = new System.Collections.Generic.Dictionary<string, Label>();
            var modelCombos = new System.Collections.Generic.Dictionary<string, ComboBox>();
            var modelInfo = new System.Collections.Generic.Dictionary<string, Label>();
            var modeProviderCombos = new System.Collections.Generic.Dictionary<string, ComboBox>();
            var modeModelCombos = new System.Collections.Generic.Dictionary<string, ComboBox>();
            var modeInfo = new System.Collections.Generic.Dictionary<string, Label>();

            static string[] ChatIds(System.Collections.Generic.List<ModelInfo> l)
            {
                var chat = l.Where(m => m.Chat).Select(m => m.Id).OrderBy(i => i, StringComparer.OrdinalIgnoreCase).ToArray();
                return chat.Length > 0 ? chat : l.Select(m => m.Id).OrderBy(i => i, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            void ShowInfo(Label lbl, string provider, string text)
            {
                var m = lists.TryGetValue(provider, out var l) ? l.FirstOrDefault(x => x.Id == text.Trim()) : null;
                lbl.Text = text.Trim().Length == 0 ? "" : (m?.Describe() ?? (lists.ContainsKey(provider) ? "not in the provider's list" : ""));
            }
            void FillModeCombo(string mode)
            {
                var cb = modeModelCombos[mode];
                var keep = cb.Text;
                cb.Items.Clear();
                if (lists.TryGetValue(modeProviderCombos[mode].Text, out var l)) cb.Items.AddRange(ChatIds(l));
                cb.Text = keep;
                ShowInfo(modeInfo[mode], modeProviderCombos[mode].Text, cb.Text);
            }

            // One provider's key is checked and its model list loaded (the same GET, at no cost).
            async Task Refresh(string id)
            {
                var key = fields[id].Text.Trim();
                if (string.IsNullOrEmpty(key))
                {
                    statusLabels[id].Text = ""; statusLabels[id].ForeColor = Color.Gray;
                    lists.Remove(id); modelCombos[id].Items.Clear(); ShowInfo(modelInfo[id], id, modelCombos[id].Text);
                    foreach (var m in modes) FillModeCombo(m);
                    return;
                }
                statusLabels[id].Text = "verifying..."; statusLabels[id].ForeColor = Color.Orange;
                var (ok, list) = await ModelCatalog.LoadAsync(_listClient, id, key);
                if (form.IsDisposed) return;
                statusLabels[id].Text = ok ? (list.Count > 0 ? $"✓ Valid, {list.Count} models" : "✓ Valid") : "✗ Invalid";
                statusLabels[id].ForeColor = ok ? Color.Green : Color.Red;
                if (!ok || list.Count == 0) return;
                lists[id] = list;
                var keep = modelCombos[id].Text;
                modelCombos[id].Items.Clear();
                modelCombos[id].Items.AddRange(ChatIds(list));
                modelCombos[id].Text = keep;
                ShowInfo(modelInfo[id], id, keep);
                foreach (var m in modes) if (modeProviderCombos[m].Text == id) FillModeCombo(m);
            }

            int y = 6;
            foreach (var (id, label, url) in providerList)
            {
                var lbl = new Label { Text = label, Left = 0, Top = y, Width = 560, Font = new Font("Segoe UI", 8.5f) };
                var txt = new TextBox { Left = 0, Top = y + 18, Width = 410, Text = keys[id],
                    Font = new Font("Consolas", 8.5f), UseSystemPasswordChar = false };
                var status = new Label
                {
                    Text = string.IsNullOrWhiteSpace(keys[id]) ? "" : "●",
                    Left = 420, Top = y + 18, Width = 170, Height = 22,
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    ForeColor = Color.Gray,
                    TextAlign = ContentAlignment.MiddleLeft
                };
                var mlbl = new Label { Text = "Model", Left = 0, Top = y + 48, Width = 48, Font = new Font("Segoe UI", 8.5f) };
                var combo = new ComboBox
                {
                    Left = 50, Top = y + 45, Width = 360, DropDownStyle = ComboBoxStyle.DropDown,
                    AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
                    Font = new Font("Consolas", 8.5f), Text = defaultModels[id]
                };
                var info = new Label { Left = 420, Top = y + 47, Width = 170, Height = 30, ForeColor = Color.Gray, Font = new Font("Segoe UI", 8f) };
                tabKeys.Controls.Add(lbl); tabKeys.Controls.Add(txt); tabKeys.Controls.Add(status);
                tabKeys.Controls.Add(mlbl); tabKeys.Controls.Add(combo); tabKeys.Controls.Add(info);
                fields[id] = txt; statusLabels[id] = status; modelCombos[id] = combo; modelInfo[id] = info;

                var capturedId = id;
                txt.Leave += async (s, ev) => await Refresh(capturedId);
                combo.TextChanged += (s, ev) => ShowInfo(modelInfo[capturedId], capturedId, modelCombos[capturedId].Text);
                y += 84;
            }
            tabKeys.Controls.Add(new Label
            {
                Text = "Keys are verified automatically, and each provider's models are loaded from its own list. The model is what the\r\n" +
                       "workbench uses for that provider unless a call names another. Leave a key blank to skip a provider.",
                Left = 0, Top = y, Width = 590, Height = 34, ForeColor = Color.Gray, Font = new Font("Segoe UI", 8f)
            });

            // Tab 2: a model per mode (optional)
            tabModes.Controls.Add(new Label
            {
                Text = "Optional: a model for each mode. It is used when a call names this mode and no model, on the provider shown here.\r\n" +
                       "Leave the model empty to use that provider's default model (first tab).",
                Left = 0, Top = 4, Width = 590, Height = 34, ForeColor = Color.Gray, Font = new Font("Segoe UI", 8f)
            });
            int ym = 48;
            foreach (var mode in modes)
            {
                tabModes.Controls.Add(new Label { Text = mode, Left = 0, Top = ym + 3, Width = 50, Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
                var pc = new ComboBox { Left = 52, Top = ym, Width = 100, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 8.5f) };
                pc.Items.AddRange(providerIds);
                pc.Text = routing[mode];
                var mc = new ComboBox
                {
                    Left = 160, Top = ym, Width = 430, DropDownStyle = ComboBoxStyle.DropDown,
                    AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
                    Font = new Font("Consolas", 8.5f), Text = modeModels[mode]
                };
                var mi = new Label { Left = 160, Top = ym + 25, Width = 430, Height = 16, ForeColor = Color.Gray, Font = new Font("Segoe UI", 8f) };
                tabModes.Controls.Add(pc); tabModes.Controls.Add(mc); tabModes.Controls.Add(mi);
                modeProviderCombos[mode] = pc; modeModelCombos[mode] = mc; modeInfo[mode] = mi;
                var capturedMode = mode;
                pc.SelectedIndexChanged += (s, ev) => { modeModelCombos[capturedMode].Text = ""; FillModeCombo(capturedMode); };
                mc.TextChanged += (s, ev) => ShowInfo(modeInfo[capturedMode], modeProviderCombos[capturedMode].Text, modeModelCombos[capturedMode].Text);
                ym += 56;
            }

            var saveBtn = new Button { Text = "Save", Left = 466, Top = 622, Width = 80, DialogResult = DialogResult.OK };
            var cancelBtn = new Button { Text = "Cancel", Left = 556, Top = 622, Width = 80, DialogResult = DialogResult.Cancel };
            form.Controls.Add(saveBtn);
            form.Controls.Add(cancelBtn);
            form.AcceptButton = saveBtn;
            form.CancelButton = cancelBtn;

            // Verify existing keys and load their model lists when the window opens
            form.Shown += async (s, ev) =>
            {
                foreach (var id in providerIds)
                    if (!string.IsNullOrWhiteSpace(keys[id])) _ = Refresh(id);
                await Task.CompletedTask;
            };

            if (form.ShowDialog() != DialogResult.OK) return;

            // Write updated config preserving everything except what this window sets
            try
            {
                var raw = File.Exists(cfgPath) ? File.ReadAllText(cfgPath) : "{}";
                var node = System.Text.Json.Nodes.JsonNode.Parse(raw)!.AsObject();
                if (!node.ContainsKey("providers"))
                    node["providers"] = System.Text.Json.Nodes.JsonNode.Parse("{}");
                var provNode = node["providers"]!.AsObject();
                foreach (var (id, _, _) in providerList)
                {
                    if (!provNode.ContainsKey(id))
                        provNode[id] = System.Text.Json.Nodes.JsonNode.Parse("{}");
                    var p = provNode[id]!.AsObject();
                    p["api_key"] = fields[id].Text.Trim();
                    if (!p.ContainsKey("base_url")) p["base_url"] = _chatUrls[id];
                    var model = modelCombos[id].Text.Trim();
                    if (model.Length > 0)
                    {
                        var changed = (p["model"]?.GetValue<string>() ?? "") != model;
                        p["model"] = model;
                        // The config's price belongs to the default model: follow the choice when the provider's list has a price.
                        var listed = lists.TryGetValue(id, out var l) ? l.FirstOrDefault(m => m.Id == model) : null;
                        if (changed && listed?.InPerM is double pin && listed.OutPerM is double pout)
                        { p["cost_in"] = Math.Round(pin, 4); p["cost_out"] = Math.Round(pout, 4); }
                    }
                }
                if (!node.ContainsKey("routing_defaults"))
                    node["routing_defaults"] = System.Text.Json.Nodes.JsonNode.Parse("{}");
                var rdNode = node["routing_defaults"]!.AsObject();
                if (!node.ContainsKey("mode_models"))
                    node["mode_models"] = System.Text.Json.Nodes.JsonNode.Parse("{}");
                var mmNode = node["mode_models"]!.AsObject();
                foreach (var mode in modes)
                {
                    rdNode[mode] = modeProviderCombos[mode].Text;
                    mmNode[mode] = modeModelCombos[mode].Text.Trim();
                }
                if ((node["config_version"]?.GetValue<int>() ?? 0) < 2) node["config_version"] = 2;
                var json = node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(cfgPath, json, new System.Text.UTF8Encoding(false));
                MessageBox.Show("API keys and models saved. The workbench reads them on its next call.", "Saved",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save:\n{ex.Message}", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnLinkClaudeDesktop(object? sender, EventArgs e)
        {
            try
            {
                var psi = CliStartInfo();
                psi.ArgumentList.Add("configure-claude");
                var result = System.Diagnostics.Process.Start(psi);

                var errTask = result?.StandardError.ReadToEndAsync();
                var output = result?.StandardOutput.ReadToEnd() ?? "";
                result?.WaitForExit(10000);
                var error  = errTask?.Result ?? "";
                var msg    = (output + error).Trim();
                var success = result?.ExitCode == 0;

                MessageBox.Show(
                    msg + (success ? "\n\nRestart Claude Desktop to activate." : ""),
                    success ? "Linked Successfully" : "Link Failed",
                    MessageBoxButtons.OK,
                    success ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Failed to link Claude Desktop:\n{ex.Message}",
                    "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Claude Code's user settings (CLAUDE_CONFIG_DIR moves it, as it does for Claude Code).
        private static string ClaudeCodeSettingsPath()
        {
            var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(dir))
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(dir, "settings.json");
        }

        // Set up = a CDS hook (a command that runs cds-hook.js) is in Claude Code's user settings.
        private static bool ClaudeCodeIsSetUp()
        {
            try
            {
                var f = ClaudeCodeSettingsPath();
                return File.Exists(f) && File.ReadAllText(f).Contains("cds-hook.js", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // "Set up Claude Code..." / "Remove from Claude Code...": explains, asks, then runs
        // claudedev claude-code setup | remove and shows what it did. Opt-in: never done silently.
        private void OnClaudeCode(object? sender, EventArgs e)
        {
            // The steps before setup (P9): install, update, sign in. Each says what it will do first.
            switch (_ccState)
            {
                case "not-installed":
                    if (MessageBox.Show(
                            "Claude Code isn't installed.\n\n" +
                            "To install it, open PowerShell and run:\n    irm https://claude.ai/install.ps1 | iex\n\n" +
                            "Then open a new terminal, run \"claude\" once and sign in, and come back to this menu to set it up. " +
                            "If Claude Desktop is open, quit it fully and reopen it afterwards, so its tools see Claude Code.\n\n" +
                            "Open Claude Code's install page now?",
                            "Install Claude Code", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        Process.Start(new ProcessStartInfo("https://code.claude.com/docs/en/setup") { UseShellExecute = true });
                    RefreshClaudeCodeState();
                    return;
                case "too-old":
                    if (MessageBox.Show(
                            $"{_ccNext}\n\nOpen a terminal running \"claude update\" now?",
                            "Update Claude Code", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        OpenTerminal("claude update");
                    RefreshClaudeCodeState();
                    return;
                case "not-signed-in":
                    if (MessageBox.Show(
                            "Claude Code is installed but not signed in.\n\n" +
                            "Open a terminal running \"claude\" now? Sign in in the browser when it asks, then type /exit. " +
                            "After that, this menu sets up ClaudeDevStudio in Claude Code.",
                            "Sign in to Claude Code", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        OpenTerminal("claude");
                    RefreshClaudeCodeState();
                    return;
            }
            var setUp = _ccState == "ready" || (_ccState == null && ClaudeCodeIsSetUp());
            var question = setUp
                ? "Remove ClaudeDevStudio from Claude Code?\n\n" +
                  "This takes out only what \"Set up Claude Code\" added: the claudedevstudio and cds-workbench servers " +
                  "(user scope) and the four hooks that run cds-hook.js. Everything else in your Claude Code settings stays. " +
                  "Your memory in Documents\\ClaudeDevStudio is kept."
                : "Set up Claude Code to use ClaudeDevStudio?\n\n" +
                  "Claude Code sessions will then:\n" +
                  "  - get the CDS tools (the claudedevstudio and cds-workbench servers, user scope);\n" +
                  "  - load the project's memory and ground truth when a session starts;\n" +
                  "  - save an automatic handoff before compaction and when a session ends;\n" +
                  "  - note each file edited (once per file per session).\n\n" +
                  "It adds four hooks to " + ClaudeCodeSettingsPath() + " and two servers to Claude Code's ~/.claude.json, " +
                  "backs both files up first, and keeps everything else in them. Only folders that look like projects are used.\n\n" +
                  "You can undo it from this menu (Remove from Claude Code) or with: claudedev claude-code remove";
            if (MessageBox.Show(question, setUp ? "Remove from Claude Code" : "Set up Claude Code",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                return;

            try
            {
                var psi = CliStartInfo();
                psi.ArgumentList.Add("claude-code");
                psi.ArgumentList.Add(setUp ? "remove" : "setup");
                using var p = Process.Start(psi);
                if (p == null) throw new InvalidOperationException("claudedev.exe did not start");
                var errTask = p.StandardError.ReadToEndAsync();
                var output = p.StandardOutput.ReadToEnd();
                var finished = p.WaitForExit(120000);
                var msg = (output + errTask.Result).Trim();
                var ok = finished && p.ExitCode == 0;
                MessageBox.Show(
                    msg + (ok && !setUp ? "\n\nStart a new Claude Code session to use it." : ""),
                    ok ? (setUp ? "Removed from Claude Code" : "Claude Code set up") : "Not done",
                    MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not run claudedev claude-code:\n{ex.Message}", "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            RefreshClaudeCodeState();
        }

        // The Dashboard folder: InstallDir (written by the installer) + Dashboard. (Before v1.4.0
        // this read a DashboardPath value that nothing writes.)
        private static string DashboardDir()
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\ClaudeDevStudio", false);
            var dir = key?.GetValue("InstallDir") as string;
            if (string.IsNullOrEmpty(dir))
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeDevStudio");
            return Path.Combine(dir, "Dashboard");
        }

        private void OnOpenDashboard(object? sender, EventArgs e)
        {
            try
            {
                var dashboardPath = DashboardDir();

                if (!string.IsNullOrEmpty(dashboardPath))
                {
                    var exePath = Path.Combine(dashboardPath, "ClaudeDevStudio.Dashboard.exe");
                    if (File.Exists(exePath))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = exePath,
                            UseShellExecute = true
                        });
                        return;
                    }
                }

                MessageBox.Show(
                    "Dashboard not found. Please reinstall ClaudeDevStudio.",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Failed to launch Dashboard: {ex.Message}",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void OnViewActivity(object? sender, EventArgs e)
        {
            var activityPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "ClaudeDevStudio",
                "Projects");

            if (Directory.Exists(activityPath))
            {
                Process.Start("explorer.exe", activityPath);
            }
        }

        private void OnPendingApprovals(object? sender, EventArgs e)
        {
            MessageBox.Show(
                "No pending approvals",
                "Approvals",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void OnSettings(object? sender, EventArgs e)
        {
            // Launch Dashboard and navigate to Settings
            try
            {
                var dashboardPath = DashboardDir();

                if (!string.IsNullOrEmpty(dashboardPath))
                {
                    var exePath = Path.Combine(dashboardPath, "ClaudeDevStudio.Dashboard.exe");
                    if (File.Exists(exePath))
                    {
                        // Launch Dashboard - it will open to Settings page
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = exePath,
                            Arguments = "/settings",  // Future: could add command line arg to open specific page
                            UseShellExecute = true
                        });
                        return;
                    }
                }

                MessageBox.Show(
                    "Dashboard not found. Please reinstall ClaudeDevStudio.",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Failed to launch Settings: {ex.Message}\n\nPlease open Dashboard and navigate to Settings manually.",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void OnAbout(object? sender, EventArgs e)
        {
            // The product version (Directory.Build.props); About no longer asks GitHub for it.
            var version = typeof(TrayApplication).Assembly.GetName().Version?.ToString(3) ?? "unknown";

            MessageBox.Show(
                $"ClaudeDevStudio v{version}\n\n" +
                "Memory & Development System for Claude AI\n\n" +
                "Copyright © 2026 Daniel E Gain\n" +
                "Contact: support@gainpublications.com\n" +
                "Licensed under MIT License\n\n" +
                "Developed with assistance from Claude (Anthropic)\n\n" +
                "Features:\n" +
                "• Project memory & context preservation\n" +
                "• Visual Studio bridge (build errors, output, debugger)\n" +
                "• Auto-backup to Documents folder\n" +
                "• Claude Desktop integration via MCP\n\n" +
                "GitHub: github.com/dectdan/Claude-Developer-Studio",
                "About ClaudeDevStudio",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void OnExit(object? sender, EventArgs e)
        {
            Application.Exit();
        }

        public void Dispose()
        {
            _phaseWatcher?.Dispose();
            _backupTimer?.Dispose();
            if (_mcpServerProcess != null && !_mcpServerProcess.HasExited)
            {
                _mcpServerProcess.Kill();
                _mcpServerProcess.Dispose();
            }

            _trayIcon?.Dispose();
            _contextMenu?.Dispose();
        }
    }
}
