using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FSO.SimAntics.Engine.Diagnostics;

namespace RuntimeLab.Frontend;

/// <summary>
/// DF-VM-DIAG-01: keeps the SimAntics failure reports of a session (VMThread.SimulationFailure, FreeSO
/// patch 0020) next to frontend.json:
/// - vm-failures.jsonl gets every distinct failure once, as JSON, when it first happens;
/// - vm-failures.txt holds the readable report of each distinct failure and how many times it happened.
/// Failures are distinct by <see cref="VMFailureReport.Key"/>: kind, object and code site.
/// </summary>
public sealed class SimulationFailureLog(string outputDirectory)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly object gate = new();
    private readonly List<Entry> entries = [];
    private readonly Dictionary<string, Entry> byKey = [];

    public string JsonFile { get; } = Path.Combine(outputDirectory, "vm-failures.jsonl");
    public string TextFile { get; } = Path.Combine(outputDirectory, "vm-failures.txt");
    public int Errors { get; private set; }
    public int Warnings { get; private set; }

    /// <summary>Counts the report and returns true the first time its key is seen; only then is it written.</summary>
    public bool Add(VMFailureReport failure)
    {
        lock (gate)
        {
            if (failure.Severity == VMFailureSeverity.Error) Errors++;
            else Warnings++;
            var key = failure.Key ?? failure.Summary();
            if (byKey.TryGetValue(key, out var seen))
            {
                seen.Count++;
                return false;
            }
            var entry = new Entry(failure);
            entries.Add(entry);
            byKey[key] = entry;
            File.AppendAllText(JsonFile, JsonSerializer.Serialize(failure, JsonOptions) + Environment.NewLine);
            WriteText();
            return true;
        }
    }

    /// <summary>Rewrites vm-failures.txt with the final counts.</summary>
    public void Close()
    {
        lock (gate)
        {
            if (entries.Count > 0) WriteText();
        }
    }

    private void WriteText()
    {
        var text = new StringBuilder();
        text.AppendLine("Dayframe - falhas de simulacao SimAntics desta sessao (docs/VM_DIAGNOSTICS.md).");
        text.AppendLine($"{Errors} erro(s) e {Warnings} aviso(s); {entries.Count} falha(s) distinta(s). Cada bloco mostra a primeira ocorrencia.");
        foreach (var entry in entries.OrderBy(e => e.Report.Severity).ThenByDescending(e => e.Count))
        {
            text.AppendLine();
            text.AppendLine($"=== {entry.Count}x");
            text.Append(entry.Report.ToText());
        }
        File.WriteAllText(TextFile, text.ToString());
    }

    private sealed class Entry(VMFailureReport report)
    {
        public VMFailureReport Report { get; } = report;
        public int Count { get; set; } = 1;
    }
}
