using System.Text.RegularExpressions;

/// <summary>
///     The states an analyzer package ships for its rules in <see cref="PathInPackage" />, in the two states of the
///     shared rule set (docs/specs/shared-rule-set.md): on, <c>warning</c> or <c>error</c> with a <c># Fix:</c> line,
///     or off, <c>none</c> with an <c># Off:</c> line. ANcpLua.Analyzers ships the file from 3.2.0 on (its commit
///     d7b58e2, 2026-12-11). tests/ANcpLua.Sdk.Tests compiles this file too, for PackageRuleStatesTests.
/// </summary>
internal sealed partial class PackageRuleStates
{
    public const string PathInPackage = "buildTransitive/editorconfig/Default.editorconfig";

    private readonly string _package;
    private readonly Dictionary<string, RuleState> _states;

    private PackageRuleStates(string package, Dictionary<string, RuleState> states)
    {
        _package = package;
        _states = states;
    }

    /// <summary>
    ///     Reads the file. A key in a third state, such as <c>suggestion</c>, or without its line decides nothing,
    ///     and a file that decides no rule is not in the two states: null, so its package keeps the SDK file's lines.
    /// </summary>
    /// <param name="package">The package and version, as the reason of a rule the file does not decide names them.</param>
    /// <param name="lines">The lines of the package's <see cref="PathInPackage" />.</param>
    public static PackageRuleStates? Parse(string package, IEnumerable<string> lines)
    {
        var states = new Dictionary<string, RuleState>(StringComparer.OrdinalIgnoreCase);
        var comments = new List<string>();
        foreach (var line in lines)
        {
            if (line.StartsWith('#'))
            {
                comments.Add(line);
                continue;
            }

            var match = SeverityLine().Match(line);
            if (match.Success)
            {
                var severity = match.Groups["severity"].Value;
                var marker = severity switch
                {
                    "warning" or "error" => "# Fix: ",
                    "none" => "# Off: ",
                    _ => null
                };
                var comment = marker is null
                    ? null
                    : comments.LastOrDefault(c => c.StartsWith(marker, StringComparison.Ordinal) && c.Length > marker.Length);
                if (comment is not null)
                    states[match.Groups["id"].Value] = new RuleState(severity, comment);
            }

            comments.Clear();
        }

        return states.Count is 0 ? null : new PackageRuleStates(package, states);
    }

    /// <summary>
    ///     The state of a rule that the package's analyzers report. A rule the file does not decide is off, with a
    ///     reason that names the package, so no rule turns on without a fix line.
    /// </summary>
    public RuleState StateOf(string ruleId) =>
        _states.TryGetValue(ruleId, out var state)
            ? state
            : new RuleState("none", $"# Off: {_package} gives it no state in {PathInPackage}.");

    /// <summary>The rules the package's analyzers report and the file does not decide.</summary>
    public IEnumerable<string> Undecided(IEnumerable<string> reportedRuleIds) =>
        reportedRuleIds.Where(id => !_states.ContainsKey(id)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);

    /// <summary>The rules the file decides and no analyzer of the package reports, such as a deleted rule.</summary>
    public IEnumerable<string> NotReported(IEnumerable<string> reportedRuleIds)
    {
        var reported = reportedRuleIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _states.Keys.Where(id => !reported.Contains(id)).Order(StringComparer.Ordinal);
    }

    [GeneratedRegex(@"^dotnet_diagnostic\.(?<id>\w+)\.severity\s*=\s*(?<severity>\w+)\s*$")]
    private static partial Regex SeverityLine();
}

/// <summary>A rule's severity, and the <c># Fix:</c> or <c># Off:</c> line above it.</summary>
internal sealed record RuleState(string Severity, string Comment);
