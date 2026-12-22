using System.Text.RegularExpressions;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// Finds the text of an exception outside the log in one source file. Every exception variable is followed: of a
/// <c>catch</c>, a parameter, a local, field or property, a pattern (<c>ArgumentException ex =></c>), and a copy
/// (<c>var root = ex.GetBaseException()</c>, <c>saveException = ex</c>).
/// </summary>
/// <remarks>
/// It lists what may be done with an exception, so an unknown use is an offence, not a gap: log it, test it, hand it to
/// <c>SdkRejection</c> or <c>ServerError</c>, wrap it (<c>new …Exception(…, ex)</c>), throw it, or pass it to a method of the
/// bridge with an exception parameter, which is checked the same way. Not seen: an exception behind <c>object</c> or
/// <c>dynamic</c>, one read from a collection, and one a method returns.
/// </remarks>
internal sealed class ExceptionLeaks
{
    /// <summary>Exceptions of the bridge whose text it writes for the client (<c>ServerErrorTests</c> checks that text).</summary>
    private static readonly string[] WrittenForTheClient = { "SaveOutcomeUnknownException" };

    /// <summary>Only the name of the type goes out.</summary>
    private static readonly Regex TypeName = new(@"^\s*\.\s*GetType\s*\(\s*\)", RegexOptions.CultureInvariant);

    /// <summary>Codes, not text.</summary>
    private static readonly Regex ErrorCode = new(@"^\s*!?\s*\??\s*\.\s*(?:HResult|Number|ErrorCode|StatusCode)\b", RegexOptions.CultureInvariant);

    /// <summary>A search in the text gives a bool.</summary>
    private static readonly Regex Search = new(@"^\s*\.\s*(?:Message|ToString\s*\(\s*\))\s*\.\s*Contains\s*\(", RegexOptions.CultureInvariant);

    /// <summary>Another exception of the same chain: followed when copied, else judged as the exception itself.</summary>
    private static readonly Regex Cause = new(@"\G\s*!?\s*\??\s*\.\s*(?:InnerException\b|GetBaseException\s*\(\s*\))", RegexOptions.CultureInvariant);

    private static readonly Regex Member = new(@"^\s*!?\s*\??\s*\.\s*(?<name>\w+)", RegexOptions.CultureInvariant);
    private static readonly Regex TestOrWrite = new(@"^\s*(?:[=!]=\s*null\b|is\b|switch\b|=(?![=>]))", RegexOptions.CultureInvariant);

    /// <summary>
    /// The log: a logger, the error stream before the host's logger exists, and the audit file of
    /// <c>DocumentRemovalWriter</c>, which stays on the host.
    /// </summary>
    private static readonly Regex Log = new(@"(?:\b\w*[lL]ogger|^)[?!]?\.Log\w+$|^Console\.Error\.Write(?:Line)?$|^AuditAfter$", RegexOptions.CultureInvariant);

    /// <summary>The exception goes on as an exception, to a <c>catch</c> that is checked too.</summary>
    private static readonly Regex Wrap = new(
        @"^new\s+[\w.]*Exception$|\.(?:Try)?SetException$|\bTask\.FromException(?:<.*>)?$|\bExceptionDispatchInfo\.(?:Capture|Throw)$|^(?:ReferenceEquals|nameof)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Safe = new(@"^(?:SdkRejection\.Text|ServerError\.(?:Logged|Mcp))$", RegexOptions.CultureInvariant);

    private static readonly Regex Declaration = new(@"(?<![\w.])(?<type>(?:\w+\.)*\w*Exception)\??\s+(?<name>(?!(?:when|or|and|is|in)\b)[a-zA-Z_]\w*)\s*(?=(?<next>=>|[=;,(){]|when\b|&&|\?|\|\|))", RegexOptions.CultureInvariant);

    /// <summary>An exception by another way than a declaration: <c>is SqlException { Number: 547 } sql</c>, <c>var fault = task.Exception</c>.</summary>
    private static readonly Regex Indirect = new(
        @"\bis\s+(?<type>(?:\w+\.)*\w*Exception)\s*\{[^{}]*\}\s*(?<name>[a-zA-Z_]\w*)|\bvar\s+(?<name>\w+)\s*=\s*[^;={}]*\.\s*\w*(?<type>Exception)\s*;",
        RegexOptions.CultureInvariant);

    /// <summary>An exception read from another object: <c>error.Exception?.Message</c>.</summary>
    private static readonly Regex Property = new(@"\.\s*\w*Exception\s*!?\s*\??\s*\.\s*(?:Message|ToString|StackTrace|InnerException)\b", RegexOptions.CultureInvariant);

    private readonly SourceCode _source;
    private readonly IReadOnlySet<string> _takers;
    private readonly IReadOnlySet<string> _jsonInput;
    private readonly HashSet<int> _declared;
    private readonly List<Variable> _variables;

    /// <param name="source">The file.</param>
    /// <param name="takers">The bridge's methods with an exception parameter (<see cref="Takers"/> of every file).</param>
    /// <param name="jsonInput">The methods that describe bad JSON to the sender with the text of its <c>JsonException</c>.</param>
    public ExceptionLeaks(SourceCode source, IReadOnlySet<string> takers, IReadOnlySet<string> jsonInput)
    {
        _source = source;
        _takers = takers;
        _jsonInput = jsonInput;
        _declared = Declaration.Matches(source.Code).Concat(Indirect.Matches(source.Code)).Select(match => match.Groups["name"].Index).ToHashSet();
        _variables = Variables();
    }

    /// <summary>An exception variable and the part of the file where its name means it.</summary>
    internal sealed record Variable(string Type, string Name, bool Caught, string Filter, int Start, int End);

    /// <summary>A call of <c>SdkRejection.Text</c>: where, for which exception, and whether it logs a technical error.</summary>
    internal sealed record Rejection(string Method, int Line, Variable Exception, bool Logs);

    /// <summary>The names of the methods in this file that take an exception.</summary>
    public static IEnumerable<string> Takers(SourceCode source) =>
        from declaration in Declaration.Matches(source.Code)
        where declaration.Groups["next"].Value is "," or ")" or "="
        let call = source.CallsAround(declaration.Index).FirstOrDefault()
        where !string.IsNullOrEmpty(call) && call is not ("catch" or "when" or "if")
        select LastName(call);

    public IEnumerable<string> Offenders()
    {
        var offenders = new SortedDictionary<int, string>();
        foreach (var variable in _variables)
        {
            foreach (var use in Uses(variable))
            {
                if (Reason(variable, use) is { } reason)
                {
                    offenders[_source.LineOf(use)] = $"{reason}: {_source.LineText(use)}";
                }
            }
        }

        foreach (Match property in Property.Matches(_source.Code))
        {
            if (!_source.CallsAround(property.Index).Any(call => Log.IsMatch(call)))
            {
                offenders[_source.LineOf(property.Index)] = $"text of an exception: {_source.LineText(property.Index)}";
            }
        }

        foreach (var silent in SilentErrorIds())
        {
            offenders[_source.LineOf(silent)] = $"an error id without a log entry of the exception: {_source.LineText(silent)}";
        }

        return offenders.Select(offender => $"{offender.Key}: {offender.Value}");
    }

    public IEnumerable<Rejection> Rejections()
    {
        foreach (Match call in Regex.Matches(_source.Code, @"\bSdkRejection\.Text\s*\("))
        {
            var open = call.Index + call.Length - 1;
            var arguments = _source.Code[(open + 1).._source.Matching(open)];
            var name = Regex.Match(arguments, @"^\s*(\w+)").Groups[1].Value;
            var variable = _variables.Where(candidate => candidate.Name == name && candidate.Start < open && open < candidate.End)
                .MaxBy(candidate => candidate.Start);
            Xunit.Assert.True(variable != null, $"{_source.Name}:{_source.LineOf(open)}: SdkRejection.Text of something that is not a followed exception");
            yield return new Rejection(_source.MethodAt(open), _source.LineOf(open), variable!, Regex.IsMatch(arguments, @"^\s*\w+\s*,"));
        }
    }

    private List<Variable> Variables()
    {
        var variables = new List<Variable>();
        foreach (Match declaration in Declaration.Matches(_source.Code))
        {
            var name = declaration.Groups["name"];
            var call = _source.CallsAround(declaration.Index).FirstOrDefault();
            var next = declaration.Groups["next"].Value;
            var (scope, filter) = (_source.BlockAt(declaration.Index), string.Empty);
            if (call == "catch")
            {
                var close = _source.Code.IndexOf(')', name.Index);
                scope = (close, _source.BodyAfter(close + 1)!.Value.End);
                filter = _source.Code[(close + 1).._source.Code.IndexOf('{', close)].Trim();
            }
            else if (call != null && next is "," or ")" or "=" && !Regex.IsMatch(call ?? string.Empty, "^(?:if|when|while)$"))
            {
                var close = name.Index;
                for (var depth = 0; depth >= 0; close++)
                {
                    if (_source.Code[close] == '(') depth++;
                    if (_source.Code[close] == ')') depth--;
                }

                if (_source.BodyAfter(close) is not { } body) continue;
                scope = body;
            }

            variables.Add(new Variable(declaration.Groups["type"].Value, name.Value, call == "catch", filter, scope.Start, scope.End));
        }

        foreach (Match indirect in Indirect.Matches(_source.Code))
        {
            var (start, end) = _source.BlockAt(indirect.Index);
            variables.Add(new Variable(indirect.Groups["type"].Value, indirect.Groups["name"].Value, false, string.Empty, start, end));
        }

        for (var index = 0; index < variables.Count; index++)
        {
            foreach (var copy in Copies(variables[index]).Where(copy => !variables.Any(known => known.Name == copy.Name && known.Start <= copy.Start && copy.End <= known.End)).ToList())
            {
                variables.Add(copy);
            }
        }

        return variables;
    }

    private IEnumerable<Variable> Copies(Variable variable)
    {
        foreach (var use in Uses(variable))
        {
            var before = Regex.Match(_source.Code[Math.Max(0, use - 120)..use], @"(?<declared>(?:\bvar|[\w>?\]])\s+)?(?<![\w.])(?<target>\w+)\s*=\s*$");
            if (!before.Success || !Regex.IsMatch(_source.Code[AfterCause(variable, use)..], @"^\s*(?:;|\?\?)")) continue;

            var (start, end) = before.Groups["declared"].Success ? _source.BlockAt(use) : _source.MethodBodyAt(use);
            yield return variable with { Name = before.Groups["target"].Value, Caught = false, Start = start, End = end };
        }
    }

    /// <summary>The places the name stands for the variable: not a member of another object, not the name of an argument.</summary>
    private IEnumerable<int> Uses(Variable variable) =>
        Regex.Matches(_source.Code[variable.Start..variable.End], $@"(?<![\w.])(?<!\.\s){variable.Name}\b(?!(?<=[(,]\s*\w+)\s*:(?!:))")
            .Select(match => match.Index + variable.Start)
            .Where(index => !_declared.Contains(index));

    private int AfterCause(Variable variable, int use)
    {
        var end = use + variable.Name.Length;
        while (Cause.Match(_source.Code, end) is { Success: true } cause) end = cause.Index + cause.Length;
        return end;
    }

    /// <summary>Why this use can hand the exception's text to a client, or null when it cannot.</summary>
    private string? Reason(Variable variable, int use)
    {
        var end = AfterCause(variable, use);
        var rest = _source.Code[end..Math.Min(end + 200, _source.Code.Length)];
        if (TypeName.IsMatch(rest) || ErrorCode.IsMatch(rest) || Search.IsMatch(rest)) return null;

        var calls = _source.CallsAround(use).ToList();
        if (calls.Any(call => Log.IsMatch(call) || call == "when")) return null;
        if (Member.Match(rest) is { Success: true } member)
        {
            if (WrittenForTheClient.Contains(variable.Type)) return null;
            if (variable.Type == "JsonException" && member.Groups["name"].Value == "Message" && _jsonInput.Contains(_source.MethodAt(use))) return null;
            return "text of an exception";
        }

        if (TestOrWrite.IsMatch(rest)) return null;

        var before = _source.Code[..use].TrimEnd();
        if (Regex.IsMatch(before[Math.Max(0, before.Length - 10)..], @"\bthrow$")) return null;
        if (Regex.IsMatch(before[Math.Max(0, before.Length - 60)..], @"(?<![\w.])\w+\s*(?<![=!<>])=$") && Regex.IsMatch(rest, @"^\s*(?:;|\?\?)")) return null;
        if (before[^1] == SourceCode.HoleOpen) return "an exception in a string";

        return calls.FirstOrDefault() is { } callee && (Safe.IsMatch(callee) || Wrap.IsMatch(callee) || _takers.Contains(LastName(callee)) || callee is "base" or "this")
            ? null
            : "an exception outside the log";
    }

    /// <summary>
    /// <c>ServerError.Details</c> in a <c>catch</c> that does not log its exception: the client gets an id that finds
    /// nothing in the log.
    /// </summary>
    private IEnumerable<int> SilentErrorIds()
    {
        var catches = _variables.Where(variable => variable.Caught).ToList();
        foreach (Match details in Regex.Matches(_source.Code, @"\bServerError\.Details\s*\("))
        {
            var caught = catches.Where(variable => variable.Start < details.Index && details.Index < variable.End).MaxBy(variable => variable.Start);
            var logged = caught != null && Uses(caught).Any(use =>
                !Member.IsMatch(_source.Code[(use + caught.Name.Length)..Math.Min(use + caught.Name.Length + 20, _source.Code.Length)])
                && _source.CallsAround(use).FirstOrDefault() is { } call && Log.IsMatch(call));
            if (!logged) yield return details.Index;
        }
    }

    /// <summary><c>Describe</c> of <c>this.Describe</c>, <c>Rules.Describe</c> and <c>Describe&lt;int&gt;</c>.</summary>
    private static string LastName(string call) => Regex.Match(call, @"(\w+)\s*(?:<.*>)?$").Groups[1].Value;
}
