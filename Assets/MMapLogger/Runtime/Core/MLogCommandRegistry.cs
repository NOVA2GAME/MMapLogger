using System;
using System.Collections.Generic;
using System.Text;

namespace Nova.MLog
{
    /// <summary>
    /// 轻量零反射控制台命令注册中心（兼容 Mono / IL2CPP / HybridCLR）：
    /// 通过显式委托注册命令，内置 help / clear / level / stacklevel / gc，
    /// 支持带引号的参数分词与前缀自动补全。
    /// </summary>
    internal sealed class MLogCommandRegistry
    {
        private readonly struct CommandEntry
        {
            public readonly string Name;
            public readonly string Description;
            public readonly Action<string[]> Handler;

            public CommandEntry(string name, string description, Action<string[]> handler)
            {
                Name = name;
                Description = description ?? string.Empty;
                Handler = handler;
            }
        }

        public static readonly MLogCommandRegistry Default = new MLogCommandRegistry(registerBuiltIns: true);

        private readonly object _sync = new object();
        private readonly Dictionary<string, CommandEntry> _commands = new Dictionary<string, CommandEntry>(StringComparer.OrdinalIgnoreCase);

        internal MLogCommandRegistry(bool registerBuiltIns = false)
        {
            if (registerBuiltIns)
            {
                RegisterBuiltInCommands();
            }
        }

        public void Register(string name, string description, Action<string[]> handler)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Command name cannot be null or whitespace.", nameof(name));
            }

            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            string normalized = name.Trim();
            lock (_sync)
            {
                _commands[normalized] = new CommandEntry(normalized, description, handler);
            }
        }

        public bool Unregister(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            lock (_sync)
            {
                return _commands.Remove(name.Trim());
            }
        }

        /// <summary>
        /// 解析并执行命令行（支持双引号/单引号包裹含空格参数）。
        /// </summary>
        public bool Execute(string commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine))
            {
                return false;
            }

            List<string> tokens = Tokenize(commandLine);
            if (tokens.Count == 0)
            {
                return false;
            }

            string cmdName = tokens[0];
            CommandEntry entry;
            bool found;
            lock (_sync)
            {
                found = _commands.TryGetValue(cmdName, out entry);
            }

            if (!found)
            {
                LogHub.CommandExecutionDepth++;
                try
                {
                    Log.Warning("Unknown command '{0}'. Type 'help' to list available commands.", cmdName);
                }
                finally
                {
                    LogHub.CommandExecutionDepth--;
                }
                return false;
            }

            string[] args = tokens.Count > 1 ? new string[tokens.Count - 1] : Array.Empty<string>();
            for (int i = 1; i < tokens.Count; i++)
            {
                args[i - 1] = tokens[i];
            }

            LogHub.CommandExecutionDepth++;
            try
            {
                entry.Handler(args);
                return true;
            }
            catch (Exception ex)
            {
                Log.Exception(ex, "Command '" + entry.Name + "' threw an exception");
                return false;
            }
            finally
            {
                LogHub.CommandExecutionDepth--;
            }
        }

        /// <summary>
        /// 按前缀查找最佳匹配的命令名（供控制台输入框 Tab 自动补全）。
        /// </summary>
        public string AutoComplete(string prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix))
            {
                return string.Empty;
            }

            string trimmed = prefix.Trim();
            if (trimmed.IndexOf(' ') >= 0)
            {
                return string.Empty;
            }

            List<string> matches = new List<string>(8);
            lock (_sync)
            {
                foreach (string key in _commands.Keys)
                {
                    if (key.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(key);
                    }
                }
            }

            if (matches.Count == 0)
            {
                return string.Empty;
            }

            matches.Sort(StringComparer.OrdinalIgnoreCase);
            return matches[0];
        }

        internal string FormatHelpText()
        {
            List<CommandEntry> list;
            lock (_sync)
            {
                list = new List<CommandEntry>(_commands.Values);
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            StringBuilder sb = new StringBuilder(512);
            sb.Append("Available commands (").Append(list.Count).AppendLine("):");
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append("  ").Append(list[i].Name);
                if (!string.IsNullOrEmpty(list[i].Description))
                {
                    sb.Append("  -  ").Append(list[i].Description);
                }

                if (i < list.Count - 1)
                {
                    sb.Append('\n');
                }
            }

            return sb.ToString();
        }

        private void RegisterBuiltInCommands()
        {
            Register("help", "列出所有已注册命令", _ => Log.Info(FormatHelpText()));

            Register("clear", "清空控制台内存日志", _ =>
            {
                RingBufferSink ring = Log.RingBuffer;
                ring?.Clear();
            });

            Register("level", "查看或修改最小日志级别: level [trace|debug|info|warning|error|fatal|off]", args =>
            {
                if (args == null || args.Length == 0)
                {
                    Log.Info("[Cmd] Current MinLevel = {0}", Log.MinLevel.ToString());
                    return;
                }

                if (TryParseLogLevel(args[0], out LogLevel parsed))
                {
                    Log.MinLevel = parsed;
                    Log.Info("[Cmd] MinLevel set to {0}", parsed.ToString());
                }
                else
                {
                    Log.Warning("[Cmd] Invalid level '{0}'. Expected: trace|debug|info|warning|error|fatal|off", args[0]);
                }
            });

            Register("stacklevel", "查看或修改自动堆栈级别: stacklevel [trace|debug|info|warning|error|fatal|off]", args =>
            {
                if (args == null || args.Length == 0)
                {
                    Log.Info("[Cmd] Current StackTraceMinLevel = {0}", Log.StackTraceMinLevel.ToString());
                    return;
                }

                if (TryParseLogLevel(args[0], out LogLevel parsed))
                {
                    Log.StackTraceMinLevel = parsed;
                    Log.Info("[Cmd] StackTraceMinLevel set to {0}", parsed.ToString());
                }
                else
                {
                    Log.Warning("[Cmd] Invalid stack level '{0}'. Expected: trace|debug|info|warning|error|fatal|off", args[0]);
                }
            });

            Register("gc", "触发托管垃圾回收并输出回收前后堆大小", _ =>
            {
                long before = GC.GetTotalMemory(false);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long after = GC.GetTotalMemory(true);
                Log.Info("GC done: {0} -> {1}",
                    SystemEnvironmentSnapshot.FormatBytes(before),
                    SystemEnvironmentSnapshot.FormatBytes(after));
            });
        }

        internal static bool TryParseLogLevel(string raw, out LogLevel level)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                level = LogLevel.Info;
                return false;
            }

            switch (raw.Trim().ToLowerInvariant())
            {
                case "trace":
                case "trac":
                    level = LogLevel.Trace; return true;
                case "debug":
                case "dbug":
                    level = LogLevel.Debug; return true;
                case "info":
                    level = LogLevel.Info; return true;
                case "warning":
                case "warn":
                    level = LogLevel.Warning; return true;
                case "error":
                case "erro":
                case "err":
                    level = LogLevel.Error; return true;
                case "fatal":
                case "fatl":
                    level = LogLevel.Fatal; return true;
                case "off":
                    level = LogLevel.Off; return true;
                default:
                    level = LogLevel.Info; return false;
            }
        }

        internal static List<string> Tokenize(string input)
        {
            List<string> result = new List<string>(4);
            if (string.IsNullOrEmpty(input))
            {
                return result;
            }

            StringBuilder current = new StringBuilder(32);
            bool inQuotes = false;
            char quoteChar = '\0';

            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (inQuotes)
                {
                    if (c == quoteChar)
                    {
                        inQuotes = false;
                    }
                    else if (c == '\\' && i + 1 < input.Length && input[i + 1] == quoteChar)
                    {
                        current.Append(quoteChar);
                        i++;
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else
                {
                    if (c == '"' || c == '\'')
                    {
                        inQuotes = true;
                        quoteChar = c;
                    }
                    else if (char.IsWhiteSpace(c))
                    {
                        if (current.Length > 0)
                        {
                            result.Add(current.ToString());
                            current.Length = 0;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
            }

            if (current.Length > 0)
            {
                result.Add(current.ToString());
            }

            return result;
        }
    }
}
