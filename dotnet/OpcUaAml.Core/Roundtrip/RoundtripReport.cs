// The result of running a model through two mappings and back: per
// criterion, how many items the original has and how many survive, with
// examples of what was lost.

using System.Text;

namespace OpcUaAml.Roundtrip;

public sealed record Criterion(string Name, int Total, int Kept, IReadOnlyList<string> LostExamples, string? Note = null)
{
    public double Share => Total == 0 ? 1 : (double)Kept / Total;
}

/// <summary>
/// A measurement check beside the criteria (docs/roundtrip.md, "Measurement
/// checks"): the extended criteria, the fixed point, the load check. Reported
/// apart, so that the criteria and their report stay as they are.
/// </summary>
public sealed record RoundtripCheck(string Name, IReadOnlyList<Criterion> Criteria, IReadOnlyList<string> Notes);

public sealed record RoundtripReport(
    string Subject,
    string Chain,
    IReadOnlyList<Criterion> Criteria,
    string? FailedStep,
    string? Error,
    TimeSpan Duration,
    IReadOnlyList<string> Notes,
    IReadOnlyList<RoundtripCheck>? Checks = null)
{
    public bool Completed => FailedStep == null;

    /// <summary>The checks as Markdown, a section per check; empty without checks.</summary>
    public string ChecksToMarkdown(int examples = 5)
    {
        if (Checks is not { Count: > 0 }) return "";
        var sb = new StringBuilder();
        sb.AppendLine($"### {Subject}: checks");
        sb.AppendLine();
        foreach (var check in Checks)
        {
            sb.AppendLine($"#### {check.Name}");
            sb.AppendLine();
            if (check.Criteria.Count > 0)
            {
                sb.AppendLine("| Criterion | Original | Kept | Share | Lost, for example |");
                sb.AppendLine("|---|---:|---:|---:|---|");
                foreach (var c in check.Criteria)
                {
                    var lost = string.Join(", ", c.LostExamples.Take(examples).Select(e => $"`{e}`"));
                    if (c.LostExamples.Count > examples) lost += $" (+{c.LostExamples.Count - examples})";
                    var share = c.Total == 0 ? "n/a" : $"{c.Share:P0}";
                    sb.AppendLine($"| {c.Name}{(c.Note != null ? $" ({c.Note})" : "")} | {c.Total} | {c.Kept} | {share} | {lost} |");
                }
                sb.AppendLine();
            }
            foreach (var n in check.Notes) sb.AppendLine($"- {n}");
            if (check.Notes.Count > 0) sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>The checks as CSV rows: subject, check, criterion, original, kept, lost on the way into AML.</summary>
    public IEnumerable<string> ChecksToCsv()
    {
        foreach (var check in Checks ?? Array.Empty<RoundtripCheck>())
            foreach (var c in check.Criteria)
            {
                var m = System.Text.RegularExpressions.Regex.Match(c.Note ?? "", @"(\d+) of the lost were lost on the way into AML");
                yield return string.Join(",", Csv(Subject), Csv(check.Name), Csv(c.Name), c.Total, c.Kept, m.Success ? m.Groups[1].Value : "0");
            }
    }

    public const string ChecksCsvHeader = "subject,check,criterion,original,kept,lost_into_aml";

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

    public string ToMarkdown(int examples = 5)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### {Subject}: {Chain}");
        sb.AppendLine();
        if (!Completed)
        {
            sb.AppendLine($"Stopped at **{FailedStep}**: {Error}");
            sb.AppendLine();
        }
        if (Criteria.Count > 0)
        {
            sb.AppendLine("| Criterion | Original | Kept | Share | Lost, for example |");
            sb.AppendLine("|---|---:|---:|---:|---|");
            foreach (var c in Criteria)
            {
                var lost = string.Join(", ", c.LostExamples.Take(examples).Select(e => $"`{e}`"));
                if (c.LostExamples.Count > examples) lost += $" (+{c.LostExamples.Count - examples})";
                var share = c.Total == 0 ? "n/a" : $"{c.Share:P0}";
                sb.AppendLine($"| {c.Name}{(c.Note != null ? $" ({c.Note})" : "")} | {c.Total} | {c.Kept} | {share} | {lost} |");
            }
            sb.AppendLine();
        }
        foreach (var n in Notes) sb.AppendLine($"- {n}");
        if (Notes.Count > 0) sb.AppendLine();
        sb.AppendLine($"Duration: {Duration.TotalSeconds:0.0} s");
        return sb.ToString();
    }
}
