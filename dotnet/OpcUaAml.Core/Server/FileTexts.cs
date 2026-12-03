// The texts of the files the plugin writes for people (CSV, reports): in English
// here, for the command line; the plugin passes its own lookup, so a file saved
// from a German user interface is German too. Each text is an English format,
// looked up by the plugin as every text it shows.

using System.Globalization;

namespace OpcUaAml.Server;

public static class FileTexts
{
    public const string HistoryStopped = "The server stopped after {0} value(s): {1}.";
    public const string HistoryUntimed = "{0} value(s) without a time left out.";

    // Columns and words of the CSV files.
    public const string Server = "Server", Element = "Element", Variable = "Variable", NodeId = "NodeId", Value = "Value", Status = "Status",
        Time = "Time", Unit = "Unit", Node = "Node", Attribute = "Attribute", Limit = "Limit", State = "State", Since = "Since", Times = "Times",
        Checked = "Checked", CheckedAt = "Checked at", SavedAt = "Saved at", LastChange = "Last change", Changes = "Changes", BackAt = "Back at",
        Change = "Change", Before = "Before ({0})", After = "After ({0})", StatusBefore = "Status before", StatusAfter = "Status after",
        Yes = "yes", No = "no", Out = "out", Back = "back",
        Changed = "changed", Added = "added", Missing = "missing", NotRead = "not read", Same = "same",
        Quality = "Quality", SourceTimestamp = "Source timestamp (UTC)", QualityGood = "good", QualityUncertain = "uncertain", QualityBad = "bad", QualityStale = "stale";

    // The security report (Markdown); the marks (#, -, |) are added around them.
    public const string SecurityTitle = "Security check of {0}",
        SecurityChecked = "Checked: {0} UTC, from the endpoints the server lists (GetEndpoints); nothing was logged in.",
        SecurityApplication = "Application: {0}",
        SecurityDiscovery = "This is a discovery server: the endpoints are its own, not those of the servers it knows.",
        SecurityResult = "Result: {0} error(s), {1} warning(s).",
        SecurityEndpoints = "Endpoints",
        SecurityMode = "Mode", SecurityPolicyColumn = "Policy", SecurityUsers = "Users admitted", SecurityUrl = "URL",
        SecurityCertificate = "Certificate",
        SecuritySubject = "Subject: {0}", SecurityIssuer = "Issuer: {0}",
        SecuritySelfSigned = "(self-signed: every client has to trust it on its own)",
        SecurityValid = "Valid: {0} to {1}", SecuritySignature = "Signature: {0}, key {1} {2} bit",
        SecurityNames = "Names: {0}", SecurityThumbprint = "Thumbprint: {0}",
        SecurityFindings = "Findings", SecurityNone = "None.",
        SecurityRule = "Rule", SecuritySeverity = "Severity", SecurityWhere = "Where", SecurityFinding = "Finding",
        SecurityRules = "Rules: {0}",
        Error = "Error", Warning = "Warning",
        SecurityWhat = "What this is",
        SecurityWhatText = "The check reads what the server says about itself, following the OPC UA security model (OPC 10000-2) and the security policies of OPC 10000-7, which mark Basic128Rsa15 and Basic256 as deprecated. "
            + "It does not test the server's trust lists, its user management, the network around it or the software it runs. "
            + "The findings can feed into a risk assessment as the Cyber Resilience Act (Regulation (EU) 2024/2847) and the NIS2 Directive ask for one; the report is not a conformity assessment.";

    /// <summary>Every text, for the plugin's check that each has a translation.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        HistoryStopped, HistoryUntimed,
        Server, Element, Variable, NodeId, Value, Status, Time, Unit, Node, Attribute, Limit, State, Since, Times, Checked, CheckedAt, SavedAt,
        LastChange, Changes, BackAt, Change, Before, After, StatusBefore, StatusAfter, Yes, No, Out, Back, Changed, Added, Missing, NotRead, Same,
        Quality, SourceTimestamp, QualityGood, QualityUncertain, QualityBad, QualityStale,
        SecurityTitle, SecurityChecked, SecurityApplication, SecurityDiscovery, SecurityResult, SecurityEndpoints, SecurityMode, SecurityPolicyColumn,
        SecurityUsers, SecurityUrl, SecurityCertificate, SecuritySubject, SecurityIssuer, SecuritySelfSigned, SecurityValid, SecuritySignature,
        SecurityNames, SecurityThumbprint, SecurityFindings, SecurityNone, SecurityRule, SecuritySeverity, SecurityWhere, SecurityFinding,
        SecurityRules, Error, Warning, SecurityWhat, SecurityWhatText,
    ];

    /// <summary><paramref name="format"/> through <paramref name="t"/>, in English without one.</summary>
    public static string T(Func<string, object?[], string>? t, string format, params object?[] args) =>
        t != null ? t(format, args) : args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);

    /// <summary>A cell of a CSV header or a word: <paramref name="text"/> through <paramref name="t"/>.</summary>
    internal static (string, bool) Cell(Func<string, object?[], string>? t, string text, params object?[] args) => (T(t, text, args), false);

    /// <summary>A quality as the CSV files write it.</summary>
    public static string QualityWord(UaQuality quality) => quality switch
    {
        UaQuality.Good => QualityGood,
        UaQuality.Uncertain => QualityUncertain,
        _ => QualityBad,
    };

    /// <summary>A source timestamp as the CSV files write it: ISO 8601, UTC; empty where there is none.</summary>
    public static string Utc(DateTime? time) =>
        time is { } t ? t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : "";
}
