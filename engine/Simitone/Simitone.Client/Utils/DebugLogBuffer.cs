using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Simitone.Client.Utils
{
    public enum DebugLogLevel
    {
        Info,
        Warning,
        Error
    }

    public struct DebugLogEntry
    {
        public DateTime Timestamp;
        public DebugLogLevel Level;
        public string Message;
    }

    /// <summary>
    /// Thread-safe ring buffer capturing Console.Out / Console.Error and explicit runtime log lines
    /// for display in UIDebugOverlay without altering standard output behavior.
    /// </summary>
    public static class DebugLogBuffer
    {
        private const int MaxEntries = 250;
        private static readonly object Sync = new object();
        private static readonly List<DebugLogEntry> Entries = new List<DebugLogEntry>(MaxEntries);
        private static bool Installed;
        private static long VersionCounter;

        public static long Version
        {
            get { lock (Sync) { return VersionCounter; } }
        }

        public static void EnsureInstalled()
        {
            lock (Sync)
            {
                if (Installed) return;
                Installed = true;
                try
                {
                    Console.SetOut(new TeeTextWriter(Console.Out, DebugLogLevel.Info));
                    Console.SetError(new TeeTextWriter(Console.Error, DebugLogLevel.Error));
                }
                catch
                {
                    // Ignore restricted console hosts.
                }
                AddInternal(DebugLogLevel.Info, "Debug log capture initialized.");
            }
        }

        public static void Log(DebugLogLevel level, string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            lock (Sync)
            {
                AddInternal(level, message.TrimEnd('\r', '\n'));
            }
        }

        public static void Clear()
        {
            lock (Sync)
            {
                Entries.Clear();
                VersionCounter++;
            }
        }

        public static List<DebugLogEntry> Snapshot(DebugLogLevel? filter = null)
        {
            lock (Sync)
            {
                var list = new List<DebugLogEntry>(Entries.Count);
                for (int i = 0; i < Entries.Count; i++)
                {
                    var e = Entries[i];
                    if (filter == null || e.Level == filter.Value)
                    {
                        list.Add(e);
                    }
                }
                return list;
            }
        }

        private static void AddInternal(DebugLogLevel level, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var inferred = level;
            if (level == DebugLogLevel.Info)
            {
                if (text.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("exception", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    inferred = DebugLogLevel.Error;
                }
                else if (text.IndexOf("warn", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    inferred = DebugLogLevel.Warning;
                }
            }

            if (Entries.Count >= MaxEntries)
            {
                Entries.RemoveAt(0);
            }
            Entries.Add(new DebugLogEntry
            {
                Timestamp = DateTime.Now,
                Level = inferred,
                Message = text
            });
            VersionCounter++;
        }

        private sealed class TeeTextWriter : TextWriter
        {
            private readonly TextWriter Inner;
            private readonly DebugLogLevel Level;
            private readonly StringBuilder LineBuf = new StringBuilder();

            public TeeTextWriter(TextWriter inner, DebugLogLevel level)
            {
                Inner = inner;
                Level = level;
            }

            public override Encoding Encoding => Inner?.Encoding ?? Encoding.UTF8;

            public override void Write(char value)
            {
                Inner?.Write(value);
                lock (LineBuf)
                {
                    if (value == '\n')
                    {
                        FlushLine();
                    }
                    else if (value != '\r')
                    {
                        LineBuf.Append(value);
                    }
                }
            }

            public override void Write(string value)
            {
                Inner?.Write(value);
                if (string.IsNullOrEmpty(value)) return;
                lock (LineBuf)
                {
                    for (int i = 0; i < value.Length; i++)
                    {
                        char c = value[i];
                        if (c == '\n') FlushLine();
                        else if (c != '\r') LineBuf.Append(c);
                    }
                }
            }

            public override void WriteLine(string value)
            {
                Inner?.WriteLine(value);
                lock (LineBuf)
                {
                    if (!string.IsNullOrEmpty(value)) LineBuf.Append(value);
                    FlushLine();
                }
            }

            private void FlushLine()
            {
                if (LineBuf.Length == 0) return;
                var line = LineBuf.ToString();
                LineBuf.Clear();
                Log(Level, line);
            }
        }
    }
}
