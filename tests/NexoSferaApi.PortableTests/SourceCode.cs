using System.Text.RegularExpressions;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// A C# file as text to search: comments, preprocessor lines and the text of literals are blanked (same length, line breaks
/// kept), the code in interpolation holes stays. The braces of a hole become <see cref="HoleOpen"/> and
/// <see cref="HoleClose"/>, so <c>{</c> and <c>}</c> are only blocks and initializers.
/// </summary>
internal sealed class SourceCode
{
    public const char HoleOpen = '\u0001';
    public const char HoleClose = '\u0002';

    private static readonly Regex TypeHeader = new(
        @"^\s*(?:(?:public|private|protected|internal|static|abstract|sealed|partial|readonly|ref|file)\s+)*(?:class|struct|record|interface|enum|namespace)\s+\w",
        RegexOptions.CultureInvariant);

    private readonly string _text;
    private readonly char[] _code;
    private readonly List<Block> _blocks = new();

    /// <param name="name">The file, for failure messages.</param>
    /// <param name="text">Its text.</param>
    public SourceCode(string name, string text)
    {
        Name = name;
        _text = text;
        _code = text.ToCharArray();
        ReadCode(0, inHole: false);
        Code = new string(_code);
        ReadBlocks();
    }

    public string Name { get; }

    public string Code { get; }

    public int LineOf(int position) => _text.AsSpan(0, position).Count('\n') + 1;

    public string LineText(int position)
    {
        var start = _text.LastIndexOf('\n', Math.Max(position - 1, 0)) + 1;
        var end = _text.IndexOf('\n', position);
        return _text[start..(end < 0 ? _text.Length : end)].Trim();
    }

    /// <summary>The innermost block holding <paramref name="position"/>, the whole file when there is none.</summary>
    public (int Start, int End) BlockAt(int position) => Holding(position) is { } block ? (block.Open, block.Close) : (0, Code.Length);

    /// <summary>The body that follows <paramref name="position"/>: the block, or the expression after <c>=></c> up to its <c>;</c>.</summary>
    public (int Start, int End)? BodyAfter(int position)
    {
        for (var index = position; index < Code.Length; index++)
        {
            switch (Code[index])
            {
                case '{':
                    return (index, Matching(index));
                case '(':
                    index = Matching(index);
                    break;
                case '=' when Code[index + 1] == '>':
                    if (NextToken(index + 2) == '{') return BodyAfter(index + 2);
                    return (index, ExpressionEnd(index));
                case ';' or ')' or ',':
                    return null;
            }
        }

        return null;
    }

    /// <summary>The method (constructor, accessor) whose body holds <paramref name="position"/>, or "(none)".</summary>
    public string MethodAt(int position)
    {
        Block? member = null;
        for (var block = Holding(position); block != null && !block.IsType; block = block.Parent)
        {
            member = block;
        }

        return member == null ? "(none)" : MemberName(Header(member));
    }

    public (int Start, int End) MethodBodyAt(int position)
    {
        var body = BlockAt(position);
        for (var block = Holding(position); block != null && !block.IsType; block = block.Parent)
        {
            body = (block.Open, block.Close);
        }

        return body;
    }

    /// <summary>The calls <paramref name="position"/> is an argument of, innermost first, within its statement or initializer.</summary>
    public IEnumerable<string> CallsAround(int position)
    {
        var depth = 0;
        for (var index = position - 1; index >= 0; index--)
        {
            switch (Code[index])
            {
                case ')' or ']' or '}':
                    depth++;
                    break;
                case '(' or '[' or '{' when depth > 0:
                    depth--;
                    break;
                case '(':
                    var from = Math.Max(0, index - 200);
                    yield return Regex.Match(Code[from..index], @"(?:\bnew\s+)?[\w.?!]*(?:<[^()]*>)?\s*$").Value.Trim();
                    break;
                case '{':
                case ';' when depth == 0:
                    yield break;
            }
        }
    }

    public int Matching(int open)
    {
        var (opening, closing) = Code[open] == '{' ? ('{', '}') : ('(', ')');
        var depth = 0;
        for (var index = open; index < Code.Length; index++)
        {
            if (Code[index] == opening)
            {
                depth++;
            }
            else if (Code[index] == closing && --depth == 0)
            {
                return index;
            }
        }

        throw new InvalidOperationException($"{Name}:{LineOf(open)}: no '{closing}' for this '{opening}'");
    }

    private char NextToken(int position)
    {
        while (position < Code.Length && char.IsWhiteSpace(Code[position])) position++;
        return position < Code.Length ? Code[position] : '\0';
    }

    private int ExpressionEnd(int position)
    {
        var depth = 0;
        for (var index = position; index < Code.Length; index++)
        {
            if (Code[index] is '(' or '{' or '[') depth++;
            if (Code[index] is ')' or '}' or ']' && --depth < 0) return index;
            if (Code[index] is ';' or ',' && depth == 0) return index;
        }

        return Code.Length;
    }

    private Block? Holding(int position) =>
        _blocks.Where(block => block.Open < position && position < block.Close).MaxBy(block => block.Open);

    private string Header(Block block)
    {
        var start = block.Open - 1;
        for (var depth = 0; start >= 0; start--)
        {
            if (Code[start] is ')' or ']') depth++;
            if (Code[start] is '(' or '[' && --depth < 0) break;
            if (depth == 0 && Code[start] is ';' or '{' or '}') break;
        }

        return Code[(start + 1)..block.Open];
    }

    /// <summary>The identifier before the last parameter list of a header, a tuple return type and attributes left out.</summary>
    private static string MemberName(string header)
    {
        var flat = Regex.Replace(WithoutAttributes(header), @"\)\s*:\s*(?:base|this)\b.*$", ")", RegexOptions.Singleline);
        for (var previous = string.Empty; previous != flat;)
        {
            previous = flat;
            flat = Regex.Replace(flat, @"\([^()]*\)", "\u0003");
        }

        var name = Regex.Match(flat, @"(\w+)\s*(?:<[^<>]*>)?\s*\u0003[^\u0003]*$");
        return name.Success ? name.Groups[1].Value : Regex.Match(flat, @"(\w+)\s*$").Groups[1].Value;
    }

    private static string WithoutAttributes(string header)
    {
        for (var previous = string.Empty; previous != header;)
        {
            previous = header;
            header = Regex.Replace(header, @"\[[^\[\]]*\]", " ");
        }

        return header;
    }

    private void ReadBlocks()
    {
        var open = new Stack<Block>();
        for (var index = 0; index < Code.Length; index++)
        {
            if (Code[index] == '{')
            {
                var block = new Block { Open = index, Parent = open.Count > 0 ? open.Peek() : null };
                _blocks.Add(block);
                block.IsType = TypeHeader.IsMatch(WithoutAttributes(Header(block)));
                open.Push(block);
            }
            else if (Code[index] == '}')
            {
                if (open.Count == 0)
                {
                    throw new InvalidOperationException(
                        $"{Name}:{LineOf(index)}: a '}}' without its '{{'. The guard reads both branches of an #if: keep the braces of a block in one of them.");
                }

                open.Pop().Close = index;
            }
        }
    }

    private int ReadCode(int index, bool inHole)
    {
        var depth = 0;
        while (index < _text.Length)
        {
            var current = _text[index];
            if (current == '/' && Next(index) == '/' || current == '#' && IsLineStart(index))
            {
                index = Blank(index, _text.IndexOf('\n', index) is var end and >= 0 ? end : _text.Length);
            }
            else if (current == '/' && Next(index) == '*')
            {
                index = Blank(index, _text.IndexOf("*/", index + 2, StringComparison.Ordinal) + 2);
            }
            else if (current == '\'')
            {
                var end = index + (Next(index) == '\\' ? 3 : 2);
                while (_text[end] != '\'') end++;
                index = Blank(index, end + 1);
            }
            else if (current is '"' or '$' or '@' && Regex.Match(_text.Substring(index, Math.Min(12, _text.Length - index)), "^[$@]*\"+") is { Success: true } start)
            {
                index = ReadString(index, start.Value);
            }
            else if (inHole && current == '}' && depth == 0)
            {
                return index;
            }
            else
            {
                if (current == '{') depth++;
                if (current == '}') depth--;
                index++;
            }
        }

        return index;
    }

    /// <summary>Blanks the text of a literal, keeps its quotes and the code of its holes; returns the index after it.</summary>
    private int ReadString(int index, string start)
    {
        var dollars = start.Count(c => c == '$');
        var verbatim = start.Contains('@');
        var quotes = start.Count(c => c == '"');
        var raw = quotes >= 3 && !verbatim;
        if (quotes == 2 && !verbatim) return index + start.Length;

        var closing = new string('"', raw ? quotes : 1);
        index += raw ? start.Length : start.IndexOf('"') + 1;
        while (index < _text.Length)
        {
            if (!raw && !verbatim && _text[index] == '\\')
            {
                index = Blank(index, index + 2);
            }
            else if (!raw && verbatim && _text[index] == '"' && Next(index) == '"')
            {
                index = Blank(index, index + 2);
            }
            else if (string.CompareOrdinal(_text, index, closing, 0, closing.Length) == 0)
            {
                return index + closing.Length;
            }
            else if (dollars > 0 && _text[index] == '{')
            {
                var braces = 1;
                while (_text[index + braces] == '{') braces++;
                var isHole = raw ? braces >= dollars : braces % 2 == 1;
                if (!isHole)
                {
                    index = Blank(index, index + braces);
                    continue;
                }

                index = Blank(index, index + braces);
                _code[index - 1] = HoleOpen;
                index = ReadCode(index, inHole: true);
                index = Blank(index, index + (raw ? dollars : 1));
                _code[index - 1] = HoleClose;
            }
            else
            {
                index = Blank(index, index + 1);
            }
        }

        return index;
    }

    private char Next(int index) => index + 1 < _text.Length ? _text[index + 1] : '\0';

    private bool IsLineStart(int index)
    {
        for (index--; index >= 0 && _text[index] != '\n'; index--)
        {
            if (!char.IsWhiteSpace(_text[index])) return false;
        }

        return true;
    }

    private int Blank(int from, int to)
    {
        for (var index = from; index < to; index++)
        {
            if (_code[index] is not ('\n' or '\r')) _code[index] = ' ';
        }

        return to;
    }

    private sealed class Block
    {
        public int Open { get; init; }
        public int Close { get; set; } = int.MaxValue;
        public Block? Parent { get; init; }
        public bool IsType { get; set; }
    }
}
