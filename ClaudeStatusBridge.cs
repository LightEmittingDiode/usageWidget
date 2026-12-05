// Claude Code status-line bridge for CodexUsageWidget.
//
// Claude Code runs this program as its statusLine command and passes the session
// JSON on stdin (https://code.claude.com/docs/en/statusline). The bridge keeps only
// rate_limits.five_hour / rate_limits.seven_day (used_percentage, resets_at) plus the
// time they were received, writes them to a small local JSON file for the widget,
// and then either runs the user's previous status-line command (chain) or prints a
// short default line. It never calls a model and never touches login tokens.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CodexUsageWidget
{
    internal static class ClaudeStatusBridge
    {
        private const int ChainTimeoutMilliseconds = 10000;
        private const long SessionRetentionSeconds = 8L * 24 * 3600;
        private const int MaxSessions = 64;

        private static int Main(string[] args)
        {
            if (args.Length > 0 && (args[0] == "--install" || args[0] == "--uninstall" || args[0] == "--status"))
                return BridgeSetup.Run(args);

            byte[] stdinBytes = ReadAllStdin();
            string stdinText = DecodeUtf8(stdinBytes);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            IDictionary input = null;
            try { input = new JavaScriptSerializer().DeserializeObject(stdinText) as IDictionary; }
            catch { }

            // 1) Record the values first, so a cancelled run (Claude Code cancels an
            //    in-flight status line when a new update arrives) still keeps them.
            try { if (input != null) Record(input, now); }
            catch (Exception ex) { LogError(ex); }

            // 2) Keep the user's existing status line, if one was chained.
            ChainConfig chain = ChainConfig.Load();
            if (chain != null && !string.IsNullOrEmpty(chain.Command))
            {
                try
                {
                    int code;
                    if (RunChain(chain, stdinBytes, out code)) return code;
                }
                catch (Exception ex) { LogError(ex); }
            }

            // 3) No chain (or it could not start): print a short default line.
            try { WriteStdout(DefaultLine(input)); }
            catch { }
            return 0;
        }

        // ---------------------------------------------------------------- record

        internal static void Record(IDictionary input, long now)
        {
            IDictionary rate = Get(input, "rate_limits") as IDictionary;
            WindowSample five = ParseWindow(rate, "five_hour", now);
            WindowSample week = ParseWindow(rate, "seven_day", now);
            string sessionKey = HashSession(Get(input, "session_id") as string);

            string path = ClaudeUsagePaths.DataFile();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream lockStream = AcquireLock(path + ".lock"))
            {
                Dictionary<string, object> store = LoadStore(path);
                Dictionary<string, object> sessions = store.ContainsKey("sessions")
                    ? ToDict(store["sessions"]) : new Dictionary<string, object>();
                Dictionary<string, object> session = sessions.ContainsKey(sessionKey)
                    ? ToDict(sessions[sessionKey]) : new Dictionary<string, object>();

                // A status line can re-run with the same, older numbers (refreshInterval,
                // a reset timer in an idle session). Only a value that changed for this
                // session counts as newly delivered, so an idle session cannot overwrite
                // newer numbers that another session already delivered.
                ApplyWindow(store, session, "five_hour", five, now);
                ApplyWindow(store, session, "seven_day", week, now);

                session["seen_at"] = now;
                sessions[sessionKey] = session;
                PruneSessions(sessions, now);

                store["schema"] = 1;
                store["source"] = "claude-code-statusline";
                store["statusline_seen_at"] = now;
                store["sessions"] = sessions;
                WriteAtomic(path, new JavaScriptSerializer().Serialize(store));
            }
        }

        private static void ApplyWindow(Dictionary<string, object> store, Dictionary<string, object> session,
            string name, WindowSample sample, long now)
        {
            if (sample == null) return; // absent in this run: keep the last stored value untouched
            string fingerprint = sample.Fingerprint();
            object previous;
            if (session.TryGetValue(name, out previous) && (previous as string) == fingerprint) return;
            session[name] = fingerprint;

            Dictionary<string, object> window = new Dictionary<string, object>();
            window["used_percentage"] = sample.UsedPercentage;
            window["resets_at"] = sample.ResetsAt;
            window["received_at"] = now;
            store[name] = window;
        }

        private static void PruneSessions(Dictionary<string, object> sessions, long now)
        {
            List<KeyValuePair<long, string>> order = new List<KeyValuePair<long, string>>();
            foreach (KeyValuePair<string, object> pair in sessions)
            {
                long seen = ToLong(Get(ToDict(pair.Value), "seen_at"));
                order.Add(new KeyValuePair<long, string>(seen, pair.Key));
            }
            order.Sort(delegate(KeyValuePair<long, string> a, KeyValuePair<long, string> b) { return b.Key.CompareTo(a.Key); });
            for (int i = 0; i < order.Count; i++)
                if (i >= MaxSessions || now - order[i].Key > SessionRetentionSeconds)
                    sessions.Remove(order[i].Value);
        }

        internal sealed class WindowSample
        {
            internal double UsedPercentage;
            internal long ResetsAt;
            internal string Fingerprint()
            {
                return UsedPercentage.ToString("R", CultureInfo.InvariantCulture) + "@" + ResetsAt.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static WindowSample ParseWindow(IDictionary rate, string name, long now)
        {
            IDictionary window = Get(rate, name) as IDictionary;
            if (window == null) return null;
            double used;
            if (!TryDouble(Get(window, "used_percentage"), out used)) return null;
            long resetsAt = ToLong(Get(window, "resets_at"));
            if (resetsAt <= 0) return null;
            if (resetsAt <= now) return null; // already past: not a usable current value
            WindowSample sample = new WindowSample();
            sample.UsedPercentage = used;
            sample.ResetsAt = resetsAt;
            return sample;
        }

        // ------------------------------------------------------------- chaining

        private static bool RunChain(ChainConfig chain, byte[] stdinBytes, out int exitCode)
        {
            exitCode = 0;
            ProcessStartInfo info = BuildShell(chain);
            if (info == null) return false;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = false;

            using (Process process = Process.Start(info))
            {
                MemoryStream output = new MemoryStream();
                Thread reader = new Thread(delegate()
                {
                    try { process.StandardOutput.BaseStream.CopyTo(output); } catch { }
                });
                reader.IsBackground = true;
                reader.Start();
                try
                {
                    process.StandardInput.BaseStream.Write(stdinBytes, 0, stdinBytes.Length);
                    process.StandardInput.BaseStream.Flush();
                    process.StandardInput.Close();
                }
                catch (IOException) { }

                if (!process.WaitForExit(ChainTimeoutMilliseconds))
                {
                    try { process.Kill(); } catch { }
                }
                reader.Join(2000);
                byte[] bytes = output.ToArray();
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    stdout.Write(bytes, 0, bytes.Length);
                    stdout.Flush();
                }
                try { exitCode = process.ExitCode; } catch { exitCode = 0; }
                return true;
            }
        }

        private static ProcessStartInfo BuildShell(ChainConfig chain)
        {
            string shell = (chain.Shell ?? "auto").Trim().ToLowerInvariant();
            if (shell == "auto")
            {
                // Mirror the shell that Claude Code used to start us: Git Bash exports
                // MSYSTEM to its children; otherwise Claude Code used PowerShell.
                bool fromGitBash = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MSYSTEM"));
                shell = fromGitBash || Environment.OSVersion.Platform == PlatformID.Unix ? "bash" : "powershell";
            }
            if (shell == "bash")
            {
                string bash = FindBash();
                if (bash == null) return null;
                ProcessStartInfo info = new ProcessStartInfo(bash);
                info.Arguments = "-c " + QuoteWindowsArgument(chain.Command);
                return info;
            }
            if (shell == "powershell" || shell == "pwsh")
            {
                ProcessStartInfo info = new ProcessStartInfo(shell == "pwsh" ? "pwsh" : "powershell");
                info.Arguments = "-NoProfile -NonInteractive -Command " + QuoteWindowsArgument(chain.Command);
                return info;
            }
            return null;
        }

        private static string FindBash()
        {
            List<string> candidates = new List<string>();
            string configured = Environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH");
            if (!string.IsNullOrEmpty(configured)) candidates.Add(configured);
            if (Environment.OSVersion.Platform == PlatformID.Unix) candidates.Add("/bin/bash");
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                if (dir.Length == 0) continue;
                try
                {
                    if (File.Exists(Path.Combine(dir, "git.exe")))
                    {
                        DirectoryInfo root = Directory.GetParent(dir.TrimEnd('\\', '/'));
                        if (root != null) candidates.Add(Path.Combine(root.FullName, @"bin\bash.exe"));
                    }
                }
                catch { }
            }
            string programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
            if (!string.IsNullOrEmpty(programFiles)) candidates.Add(Path.Combine(programFiles, @"Git\bin\bash.exe"));
            string localPrograms = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(localPrograms)) candidates.Add(Path.Combine(localPrograms, @"Programs\Git\bin\bash.exe"));
            foreach (string candidate in candidates)
                if (File.Exists(candidate)) return candidate;
            return null;
        }

        // Quote one argument for the Windows CommandLineToArgvW / MSVCRT rules.
        private static string QuoteWindowsArgument(string value)
        {
            StringBuilder sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', backslashes); sb.Append(c); }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static string DefaultLine(IDictionary input)
        {
            IDictionary model = Get(input, "model") as IDictionary;
            string name = Get(model, "display_name") as string;
            IDictionary rate = Get(input, "rate_limits") as IDictionary;
            List<string> parts = new List<string>();
            AppendRemaining(parts, "5h", Get(rate, "five_hour") as IDictionary);
            AppendRemaining(parts, "7d", Get(rate, "seven_day") as IDictionary);
            string limits = parts.Count > 0 ? string.Join(" \u00B7 ", parts.ToArray()) : "limits: waiting for first response";
            return (string.IsNullOrEmpty(name) ? "" : "[" + name + "] ") + limits;
        }

        private static void AppendRemaining(List<string> parts, string label, IDictionary window)
        {
            double used;
            if (window == null || !TryDouble(Get(window, "used_percentage"), out used)) return;
            double left = Math.Max(0, Math.Min(100, 100 - used));
            parts.Add(label + " " + left.ToString("0.#", CultureInfo.InvariantCulture) + "% left");
        }

        // --------------------------------------------------------------- helpers

        private static byte[] ReadAllStdin()
        {
            try
            {
                using (Stream stdin = Console.OpenStandardInput())
                using (MemoryStream buffer = new MemoryStream())
                {
                    stdin.CopyTo(buffer);
                    return buffer.ToArray();
                }
            }
            catch { return new byte[0]; }
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            string text = new UTF8Encoding(false).GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }

        private static void WriteStdout(string line)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(line + "\n");
            using (Stream stdout = Console.OpenStandardOutput())
            {
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            }
        }

        private static string HashSession(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return "unknown";
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sessionId));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 6; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static FileStream AcquireLock(string lockPath)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            while (true)
            {
                try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException)
                {
                    if (DateTime.UtcNow > deadline) throw;
                    Thread.Sleep(25);
                }
            }
        }

        private static Dictionary<string, object> LoadStore(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    Dictionary<string, object> existing = ToDict(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8)));
                    if (existing != null) return existing;
                }
            }
            catch { }
            return new Dictionary<string, object>();
        }

        private static void WriteAtomic(string path, string json)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try { File.Replace(temp, path, null); return; }
                catch (PlatformNotSupportedException) { }
                catch (IOException) { }
                File.Copy(temp, path, true);
                File.Delete(temp);
            }
            else File.Move(temp, path);
        }

        private static void LogError(Exception ex)
        {
            try
            {
                string path = ClaudeUsagePaths.DataFile() + ".error.log";
                File.WriteAllText(path, DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine);
            }
            catch { }
        }

        internal static object Get(IDictionary dict, string key)
        {
            return dict != null && dict.Contains(key) ? dict[key] : null;
        }

        private static Dictionary<string, object> ToDict(object value)
        {
            Dictionary<string, object> typed = value as Dictionary<string, object>;
            if (typed != null) return typed;
            IDictionary raw = value as IDictionary;
            Dictionary<string, object> copy = new Dictionary<string, object>();
            if (raw != null) foreach (DictionaryEntry e in raw) copy[Convert.ToString(e.Key, CultureInfo.InvariantCulture)] = e.Value;
            return copy;
        }

        internal static bool TryDouble(object value, out double result)
        {
            result = 0;
            if (value == null || value is string || value is bool) return false;
            try { result = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch { return false; }
            return !double.IsNaN(result) && !double.IsInfinity(result);
        }

        internal static long ToLong(object value)
        {
            double d;
            return TryDouble(value, out d) ? (long)Math.Floor(d) : 0;
        }
    }

    // Installs the bridge as Claude Code's statusLine command while keeping any
    // existing status line: the old command is saved to statusline-chain.json and
    // the bridge runs it after recording the values. --uninstall restores it.
    internal static class BridgeSetup
    {
        internal static int Run(string[] args)
        {
            string shell = "auto";
            string settingsPath = null;
            string installDir = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--shell" && i + 1 < args.Length) shell = args[++i].ToLowerInvariant();
                else if (args[i] == "--settings" && i + 1 < args.Length) settingsPath = args[++i];
                else if (args[i] == "--install-dir" && i + 1 < args.Length) installDir = args[++i];
            }
            if (shell != "auto" && shell != "bash" && shell != "powershell" && shell != "pwsh")
            {
                Console.Error.WriteLine("--shell must be auto, bash, powershell or pwsh.");
                return 2;
            }
            string configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(configDir))
                configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            if (settingsPath == null) settingsPath = Path.Combine(configDir, "settings.json");
            if (installDir == null) installDir = Path.Combine(configDir, "codex-usage-widget");
            string installedExe = Path.Combine(installDir, "ClaudeStatusBridge.exe");
            string chainPath = Path.Combine(installDir, "statusline-chain.json");
            string command = installedExe.Replace('\\', '/');

            try
            {
                if (args[0] == "--status") return Status(settingsPath, command, chainPath);
                if (args[0] == "--uninstall") return Uninstall(settingsPath, command, chainPath);
                return Install(settingsPath, installDir, installedExe, command, chainPath, shell);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed: " + ex.Message);
                return 1;
            }
        }

        private static int Install(string settingsPath, string installDir, string installedExe, string command, string chainPath, string shell)
        {
            if (command.IndexOf(' ') >= 0)
                throw new InvalidOperationException("The install path contains a space, which a statusLine command cannot hold portably: " + command + ". Use --install-dir with a path without spaces.");

            Directory.CreateDirectory(installDir);
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(installedExe), StringComparison.OrdinalIgnoreCase))
                File.Copy(self, installedExe, true);

            Dictionary<string, object> settings = ReadSettings(settingsPath);
            Dictionary<string, object> statusLine = settings.ContainsKey("statusLine") ? AsDict(settings["statusLine"]) : null;
            string current = statusLine != null ? statusLine.ContainsKey("command") ? statusLine["command"] as string : null : null;

            if (current == command)
            {
                // Already installed: keep the saved chain, only update the shell choice.
                Dictionary<string, object> chain = File.Exists(chainPath) ? AsDict(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(chainPath, Encoding.UTF8))) : new Dictionary<string, object>();
                chain["shell"] = shell;
                WriteText(chainPath, JsonPretty.Write(chain));
                Console.WriteLine("Already installed. Bridge updated: " + installedExe);
                PrintChain(chain);
                return 0;
            }

            Dictionary<string, object> newChain = new Dictionary<string, object>();
            newChain["command"] = string.IsNullOrEmpty(current) ? null : current;
            newChain["shell"] = shell;
            newChain["previous_statusline"] = statusLine;
            newChain["installed_at"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
            WriteText(chainPath, JsonPretty.Write(newChain));

            if (File.Exists(settingsPath))
            {
                string backup = settingsPath + ".before-codex-usage-widget-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bak";
                File.Copy(settingsPath, backup, false);
                Console.WriteLine("Backup: " + backup);
            }

            Dictionary<string, object> nextStatusLine = statusLine != null ? new Dictionary<string, object>(statusLine) : new Dictionary<string, object>();
            nextStatusLine["type"] = "command";
            nextStatusLine["command"] = command;
            settings["statusLine"] = nextStatusLine; // padding / refreshInterval etc. are kept
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            WriteText(settingsPath, JsonPretty.Write(settings));

            Console.WriteLine("Installed. statusLine.command = " + command);
            Console.WriteLine("Settings: " + settingsPath);
            PrintChain(newChain);
            Console.WriteLine("Data file: " + ClaudeUsagePaths.DataFile());
            Console.WriteLine("Send a message in Claude Code; values appear after the first response.");
            return 0;
        }

        private static int Uninstall(string settingsPath, string command, string chainPath)
        {
            Dictionary<string, object> settings = ReadSettings(settingsPath);
            Dictionary<string, object> statusLine = settings.ContainsKey("statusLine") ? AsDict(settings["statusLine"]) : null;
            string current = statusLine != null && statusLine.ContainsKey("command") ? statusLine["command"] as string : null;
            if (current != command)
            {
                Console.WriteLine("statusLine is not the bridge (" + (current ?? "none") + "); settings left unchanged.");
                return 0;
            }
            Dictionary<string, object> chain = File.Exists(chainPath) ? AsDict(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(chainPath, Encoding.UTF8))) : new Dictionary<string, object>();
            object previous = chain.ContainsKey("previous_statusline") ? chain["previous_statusline"] : null;
            string backup = settingsPath + ".before-uninstall-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bak";
            File.Copy(settingsPath, backup, false);
            if (previous != null)
            {
                // Restore the original statusLine, keeping later padding/refreshInterval edits.
                Dictionary<string, object> restored = new Dictionary<string, object>(statusLine);
                foreach (KeyValuePair<string, object> pair in AsDict(previous))
                    if (pair.Key == "command" || pair.Key == "type") restored[pair.Key] = pair.Value;
                settings["statusLine"] = restored;
                Console.WriteLine("Restored previous statusLine: " + restored["command"]);
            }
            else
            {
                settings.Remove("statusLine");
                Console.WriteLine("Removed statusLine (there was none before install).");
            }
            WriteText(settingsPath, JsonPretty.Write(settings));
            if (File.Exists(chainPath)) File.Move(chainPath, chainPath + ".uninstalled-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            Console.WriteLine("Backup: " + backup);
            return 0;
        }

        private static int Status(string settingsPath, string command, string chainPath)
        {
            Dictionary<string, object> settings = ReadSettings(settingsPath);
            Dictionary<string, object> statusLine = settings.ContainsKey("statusLine") ? AsDict(settings["statusLine"]) : null;
            string current = statusLine != null && statusLine.ContainsKey("command") ? statusLine["command"] as string : null;
            Console.WriteLine("Settings: " + settingsPath);
            Console.WriteLine("statusLine.command: " + (current ?? "(none)"));
            Console.WriteLine("Bridge installed: " + (current == command ? "yes" : "no"));
            if (File.Exists(chainPath)) PrintChain(AsDict(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(chainPath, Encoding.UTF8))));
            string data = ClaudeUsagePaths.DataFile();
            Console.WriteLine("Data file: " + data + (File.Exists(data) ? "" : " (not written yet)"));
            if (File.Exists(data)) Console.WriteLine(File.ReadAllText(data, Encoding.UTF8));
            return 0;
        }

        private static void PrintChain(Dictionary<string, object> chain)
        {
            object cmd;
            chain.TryGetValue("command", out cmd);
            Console.WriteLine(cmd == null
                ? "Previous status line: none (bridge prints a short Claude limits line)"
                : "Previous status line kept (chained): " + cmd);
        }

        private static Dictionary<string, object> ReadSettings(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, object>();
            string text = File.ReadAllText(path, Encoding.UTF8);
            if (text.Trim().Length == 0) return new Dictionary<string, object>();
            object parsed = new JavaScriptSerializer().DeserializeObject(text);
            if (!(parsed is IDictionary)) throw new InvalidDataException(path + " is not a JSON object.");
            return AsDict(parsed);
        }

        private static Dictionary<string, object> AsDict(object value)
        {
            Dictionary<string, object> typed = value as Dictionary<string, object>;
            if (typed != null) return typed;
            Dictionary<string, object> copy = new Dictionary<string, object>();
            IDictionary raw = value as IDictionary;
            if (raw != null) foreach (DictionaryEntry e in raw) copy[Convert.ToString(e.Key, CultureInfo.InvariantCulture)] = e.Value;
            return copy;
        }

        private static void WriteText(string path, string text)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }

    // Minimal JSON writer with 2-space indentation; keeps key order and writes
    // non-ASCII text as-is (only quotes, backslashes and control chars escaped).
    internal static class JsonPretty
    {
        internal static string Write(object value)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, value, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, int indent)
        {
            if (value == null) { sb.Append("null"); return; }
            if (value is string) { WriteString(sb, (string)value); return; }
            if (value is bool) { sb.Append((bool)value ? "true" : "false"); return; }
            IDictionary dict = value as IDictionary;
            if (dict != null)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int i = 0;
                foreach (DictionaryEntry e in dict)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(": ");
                    WriteValue(sb, e.Value, indent + 1);
                    if (++i < dict.Count) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append('}');
                return;
            }
            IEnumerable list = value as IEnumerable;
            if (list != null)
            {
                List<object> items = new List<object>();
                foreach (object item in list) items.Add(item);
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteValue(sb, items[i], indent + 1);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append(']');
                return;
            }
            IFormattable number = value as IFormattable;
            if (number != null) { sb.Append(number.ToString(null, CultureInfo.InvariantCulture)); return; }
            WriteString(sb, value.ToString());
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    internal sealed class ChainConfig
    {
        internal string Command;
        internal string Shell;

        internal static ChainConfig Load()
        {
            try
            {
                string path = ClaudeUsagePaths.ChainFile();
                if (!File.Exists(path)) return null;
                IDictionary data = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as IDictionary;
                if (data == null) return null;
                ChainConfig config = new ChainConfig();
                config.Command = ClaudeStatusBridge.Get(data, "command") as string;
                config.Shell = ClaudeStatusBridge.Get(data, "shell") as string;
                return config;
            }
            catch { return null; }
        }
    }

    internal static class ClaudeUsagePaths
    {
        internal static string DataFile()
        {
            string overridePath = Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_CLAUDE_FILE");
            if (!string.IsNullOrEmpty(overridePath)) return overridePath;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexUsageWidget", "claude-usage.json");
        }

        // The chain file lives next to the bridge executable.
        internal static string ChainFile()
        {
            string overridePath = Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_CLAUDE_CHAIN");
            if (!string.IsNullOrEmpty(overridePath)) return overridePath;
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            return Path.Combine(Path.GetDirectoryName(exe), "statusline-chain.json");
        }
    }
}
