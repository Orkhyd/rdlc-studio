using System.Text;
using System.Xml;

namespace RdlcStudio.Engine;

/// <summary>
/// Lossless XML tree. Every untouched node is written back from its original text, so an edit can only
/// change the characters it is about: line endings, entity spelling, quotes and "/>" style all survive.
/// </summary>
public abstract class Node
{
    public Elem? Parent { get; internal set; }
    /// <summary>Offset range in the source text this node was parsed from; -1 for nodes created by an edit.</summary>
    public int Start { get; internal set; } = -1;
    public int End { get; internal set; } = -1;
    public abstract void WriteTo(StringBuilder sb);

    public string ToXml()
    {
        var sb = new StringBuilder();
        WriteTo(sb);
        return sb.ToString();
    }
}

/// <summary>Character data, comments, CDATA, processing instructions: kept as raw text.</summary>
public sealed class Raw : Node
{
    public enum Kind { Text, CData, Other }
    public string Content { get; set; } = "";
    public Kind NodeKind { get; init; } = Kind.Text;
    public bool IsWhitespace => NodeKind == Kind.Text && string.IsNullOrWhiteSpace(Content);
    public override void WriteTo(StringBuilder sb) => sb.Append(Content);
}

public sealed class Elem : Node
{
    private string _open;
    private string _close;
    private Dictionary<string, string>? _attrs;
    internal CstDocument? OwnerDocument;

    /// <summary>Qualified name as written (e.g. "rd:TypeName").</summary>
    public string Name { get; }
    public List<Node> Children { get; } = new();

    internal Elem(string name, string open, string close)
    {
        Name = name;
        _open = open;
        _close = close;
    }

    /// <summary>Creates a new element. Content: child elements, text, or (attribute, value) pairs.</summary>
    public Elem(string name, params object?[] content) : this(name, "<" + name + " />", "")
    {
        foreach (var c in content)
        {
            switch (c)
            {
                case null: break;
                case Elem e: AddRaw(e); break;
                case ValueTuple<string, string> a: SetAttr(a.Item1, a.Item2); break;
                case string s: if (s.Length > 0) SetValue(s); break;
                case IEnumerable<Elem> es: foreach (var e in es.ToList()) AddRaw(e); break;
                default: throw new ArgumentException("Unsupported content: " + c.GetType());
            }
        }
    }

    public bool IsSelfClosing => _close.Length == 0;
    internal void SetClose(string close) => _close = close;

    public override void WriteTo(StringBuilder sb)
    {
        sb.Append(_open);
        foreach (var c in Children) c.WriteTo(sb);
        sb.Append(_close);
    }

    // ---- attributes ---------------------------------------------------------------------------------------

    public string? Attr(string name)
    {
        if (_attrs == null)
        {
            _attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (n, _, _, v) in ScanAttrs(_open)) _attrs[n] = Xml.Decode(v);
        }
        return _attrs.GetValueOrDefault(name);
    }

    private static List<(string Name, int ValStart, int ValEnd, string Value)> ScanAttrs(string open)
    {
        var list = new List<(string, int, int, string)>();
        var i = 1;
        while (i < open.Length && !char.IsWhiteSpace(open[i]) && open[i] != '>' && open[i] != '/') i++;
        while (i < open.Length)
        {
            while (i < open.Length && char.IsWhiteSpace(open[i])) i++;
            if (i >= open.Length || open[i] == '>' || open[i] == '/') break;
            var ns = i;
            while (i < open.Length && open[i] != '=' && !char.IsWhiteSpace(open[i])) i++;
            var name = open[ns..i];
            while (i < open.Length && open[i] != '"' && open[i] != '\'') i++;
            if (i >= open.Length) break;
            var q = open[i++];
            var vs = i;
            while (i < open.Length && open[i] != q) i++;
            list.Add((name, vs, i, open[vs..i]));
            i++;
        }
        return list;
    }

    public void SetAttr(string name, string value)
    {
        foreach (var (n, vs, ve, _) in ScanAttrs(_open))
        {
            if (n != name) continue;
            _open = _open[..vs] + Xml.EncodeAttr(value) + _open[ve..];
            _attrs = null;
            return;
        }
        var end = _open.EndsWith("/>", StringComparison.Ordinal) ? _open.Length - 2 : _open.Length - 1;
        while (end > 0 && char.IsWhiteSpace(_open[end - 1])) end--;
        _open = _open[..end] + " " + name + "=\"" + Xml.EncodeAttr(value) + "\"" + (IsSelfClosing ? " />" : ">");
        _attrs = null;
    }

    // ---- navigation ---------------------------------------------------------------------------------------

    public Elem? El(string name)
    {
        foreach (var c in Children) if (c is Elem e && e.Name == name) return e;
        return null;
    }

    public Elem? El(string a, string b) => El(a)?.El(b);
    public Elem? El(string a, string b, string c) => El(a)?.El(b)?.El(c);

    public IEnumerable<Elem> Els(string? name = null)
    {
        foreach (var c in Children) if (c is Elem e && (name == null || e.Name == name)) yield return e;
    }

    public IEnumerable<Elem> Descendants(string? name = null)
    {
        var stack = new Stack<Elem>();
        Push(this);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (name == null || e.Name == name) yield return e;
            Push(e);
        }

        void Push(Elem p)
        {
            for (var i = p.Children.Count - 1; i >= 0; i--)
                if (p.Children[i] is Elem c) stack.Push(c);
        }
    }

    public IEnumerable<Elem> Ancestors()
    {
        for (var p = Parent; p != null; p = p.Parent) yield return p;
    }

    public string Value
    {
        get
        {
            var sb = new StringBuilder();
            Collect(this, sb);
            return sb.ToString();

            static void Collect(Elem e, StringBuilder sb)
            {
                foreach (var c in e.Children)
                {
                    if (c is Elem ce) Collect(ce, sb);
                    else if (c is Raw { NodeKind: Raw.Kind.Text } t) sb.Append(Xml.Decode(t.Content));
                    else if (c is Raw { NodeKind: Raw.Kind.CData } d) sb.Append(d.Content[9..^3].Replace("\r\n", "\n"));
                }
            }
        }
    }

    public string? Text(string child) => El(child)?.Value;

    // ---- mutation -----------------------------------------------------------------------------------------

    private void OpenUp()
    {
        if (!IsSelfClosing) return;
        var end = _open.Length - 2;
        while (end > 0 && char.IsWhiteSpace(_open[end - 1])) end--;
        _open = _open[..end] + ">";
        _close = "</" + Name + ">";
    }

    private void CollapseIfEmpty()
    {
        if (IsSelfClosing || Children.Any(c => c is not Raw { IsWhitespace: true })) return;
        Children.Clear();
        _open = _open[..^1].TrimEnd() + " />";
        _close = "";
    }

    /// <summary>Adds without touching whitespace. Used while building new subtrees.</summary>
    internal void AddRaw(Node n)
    {
        OpenUp();
        n.Parent = this;
        Children.Add(n);
    }

    public bool SetValue(string value)
    {
        value = value.Replace("\r\n", "\n");
        if (Value == value && !Children.OfType<Elem>().Any()) return false;
        Children.Clear();
        if (value.Length == 0)
        {
            CollapseIfEmpty();
            return true;
        }
        AddRaw(new Raw { Content = Xml.EncodeText(value, Doc()?.Eol ?? "\n") });
        return true;
    }

    private CstDocument? Doc()
    {
        for (var e = this; e != null; e = e.Parent) if (e.OwnerDocument != null) return e.OwnerDocument;
        return null;
    }

    public Elem Ensure(string name)
    {
        var e = El(name);
        if (e != null) return e;
        e = new Elem(name);
        Append(e);
        return e;
    }

    /// <summary>Sets the text of a child, creating it when needed. Null removes the child.</summary>
    public void Set(string name, string? value)
    {
        if (value == null)
        {
            El(name)?.Remove();
            return;
        }
        var e = El(name);
        if (e != null) e.SetValue(value);
        else Append(new Elem(name, value));
    }

    public void Append(Elem child)
    {
        var last = Els().LastOrDefault();
        if (last != null) InsertAfter(last, child);
        else InsertFirst(child);
    }

    /// <summary>Inserts so that the new element becomes the index-th child element.</summary>
    public void InsertAt(int index, Elem child)
    {
        var els = Els().ToList();
        if (els.Count == 0) Append(child);
        else if (index >= els.Count) InsertAfter(els[^1], child);
        else InsertBefore(els[index], child);
    }

    private void InsertFirst(Elem child)
    {
        var doc = Doc();
        OpenUp();
        child.Parent = this;
        if (doc == null)
        {
            Children.Add(child);
            return;
        }
        var myIndent = doc.IndentOf(this);
        var indent = myIndent + doc.IndentUnit;
        Children.Clear();
        Children.Add(new Raw { Content = doc.Eol + indent, Parent = this });
        Children.Add(child);
        Children.Add(new Raw { Content = doc.Eol + myIndent, Parent = this });
        doc.Prettify(child, indent);
    }

    public void InsertAfter(Elem sibling, Elem child)
    {
        var i = Children.IndexOf(sibling);
        child.Parent = this;
        var doc = Doc();
        if (doc == null)
        {
            Children.Insert(i + 1, child);
            return;
        }
        var indent = doc.IndentOf(sibling);
        Children.Insert(i + 1, new Raw { Content = doc.Eol + indent, Parent = this });
        Children.Insert(i + 2, child);
        doc.Prettify(child, indent);
    }

    public void InsertBefore(Elem sibling, Elem child)
    {
        var i = Children.IndexOf(sibling);
        child.Parent = this;
        var doc = Doc();
        if (doc == null)
        {
            Children.Insert(i, child);
            return;
        }
        var indent = doc.IndentOf(sibling);
        Children.Insert(i, child);
        Children.Insert(i + 1, new Raw { Content = doc.Eol + indent, Parent = this });
        doc.Prettify(child, indent);
    }

    /// <summary>Removes this element together with the whitespace that indented it.</summary>
    public void Remove()
    {
        if (Parent == null) return;
        var p = Parent;
        var i = p.Children.IndexOf(this);
        p.Children.RemoveAt(i);
        if (i > 0 && p.Children[i - 1] is Raw { IsWhitespace: true }) p.Children.RemoveAt(i - 1);
        Parent = null;
        p.CollapseIfEmpty();
    }

    public void ReplaceWith(Elem other)
    {
        var p = Parent ?? throw new InvalidOperationException("Detached element.");
        var i = p.Children.IndexOf(this);
        p.Children[i] = other;
        other.Parent = p;
        Parent = null;
        var doc = p.Doc();
        doc?.Prettify(other, doc.IndentOf(other));
    }

    /// <summary>Deep copy without formatting whitespace (it is re-created when the copy is inserted).</summary>
    public Elem CloneBare()
    {
        var hasElems = Children.Any(c => c is Elem);
        var e = new Elem(Name, _open, _close);
        foreach (var c in Children)
        {
            switch (c)
            {
                case Elem ce:
                    e.AddRaw(ce.CloneBare());
                    break;
                case Raw { IsWhitespace: true } when hasElems:
                    break;
                case Raw r:
                    e.AddRaw(new Raw { Content = r.Content, NodeKind = r.NodeKind });
                    break;
            }
        }
        return e;
    }

    public override string ToString() => "<" + Name + (Attr("Name") is { } n ? " Name=" + n : "") + ">";
}

public sealed class CstDocument
{
    private int[]? _lineStarts;

    public required string Text { get; init; }
    public List<Node> Nodes { get; } = new();
    public Elem Root { get; private set; } = null!;
    public string Eol { get; private set; } = "\r\n";
    public string IndentUnit { get; private set; } = "  ";

    public static CstDocument Parse(string text)
    {
        // Let the framework parser reject malformed input with a good message before scanning by hand.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
        using (var reader = XmlReader.Create(new StringReader(text.TrimStart((char)0xFEFF)), settings))
        {
            while (reader.Read()) { }
        }

        var doc = new CstDocument { Text = text, Eol = DetectEol(text) };
        doc.Scan();
        doc.Root.OwnerDocument = doc;
        var firstChild = doc.Root.Els().FirstOrDefault();
        if (firstChild != null)
        {
            var unit = doc.IndentOf(firstChild);
            doc.IndentUnit = unit.Length > 0 ? unit : "  ";
        }
        return doc;
    }

    public static string DetectEol(string text)
    {
        var i = text.IndexOf('\n');
        if (i < 0) return "\r\n";
        return i > 0 && text[i - 1] == '\r' ? "\r\n" : "\n";
    }

    public string ToXml()
    {
        var sb = new StringBuilder(Text.Length + 1024);
        foreach (var n in Nodes) n.WriteTo(sb);
        return sb.ToString();
    }

    private void Scan()
    {
        var s = Text;
        var i = 0;
        Elem? cur = null;

        void Add(Node n, int start, int end)
        {
            n.Start = start;
            n.End = end;
            n.Parent = cur;
            if (cur == null) Nodes.Add(n);
            else cur.Children.Add(n);
        }

        bool Is(string p) => string.CompareOrdinal(s, i, p, 0, p.Length) == 0;

        void Other(string end, Raw.Kind kind)
        {
            var j = s.IndexOf(end, i, StringComparison.Ordinal) + end.Length;
            Add(new Raw { Content = s[i..j], NodeKind = kind }, i, j);
            i = j;
        }

        while (i < s.Length)
        {
            if (s[i] != '<')
            {
                var j = s.IndexOf('<', i);
                if (j < 0) j = s.Length;
                Add(new Raw { Content = s[i..j] }, i, j);
                i = j;
            }
            else if (Is("<!--")) Other("-->", Raw.Kind.Other);
            else if (Is("<![CDATA[")) Other("]]>", Raw.Kind.CData);
            else if (Is("<?")) Other("?>", Raw.Kind.Other);
            else if (Is("<!")) Other(">", Raw.Kind.Other);
            else if (Is("</"))
            {
                var j = s.IndexOf('>', i) + 1;
                cur!.SetClose(s[i..j]);
                cur.End = j;
                cur = cur.Parent;
                i = j;
            }
            else
            {
                var j = i + 1;
                while (s[j] != '>' && s[j] != '/' && !char.IsWhiteSpace(s[j])) j++;
                var name = s[(i + 1)..j];
                var quote = '\0';
                for (; ; j++)
                {
                    if (quote != '\0')
                    {
                        if (s[j] == quote) quote = '\0';
                    }
                    else if (s[j] is '"' or '\'') quote = s[j];
                    else if (s[j] == '>') break;
                }
                j++;
                var self = s[j - 2] == '/';
                var e = new Elem(name, s[i..j], "");
                Add(e, i, j);
                if (cur == null && Root == null) Root = e;
                if (!self) cur = e;
                i = j;
            }
        }
        if (Root == null) throw new InvalidOperationException("The document has no root element.");
    }

    internal string IndentOf(Elem e)
    {
        var siblings = e.Parent?.Children ?? Nodes;
        var i = siblings.IndexOf(e);
        if (i > 0 && siblings[i - 1] is Raw { IsWhitespace: true } w)
        {
            var nl = w.Content.LastIndexOf('\n');
            if (nl >= 0) return w.Content[(nl + 1)..];
        }
        return e.Parent == null ? "" : IndentOf(e.Parent) + IndentUnit;
    }

    /// <summary>Indents a freshly created subtree; subtrees that already carry whitespace are left alone.</summary>
    internal void Prettify(Elem e, string indent)
    {
        if (!e.Children.Any(c => c is Elem)) return;
        if (e.Children.Any(c => c is Raw { IsWhitespace: true })) return;
        var inner = indent + IndentUnit;
        var old = e.Children.ToList();
        e.Children.Clear();
        foreach (var c in old)
        {
            e.Children.Add(new Raw { Content = Eol + inner, Parent = e });
            e.Children.Add(c);
            c.Parent = e;
            if (c is Elem ce) Prettify(ce, inner);
        }
        e.Children.Add(new Raw { Content = Eol + indent, Parent = e });
    }

    /// <summary>1-based line and column of an offset.</summary>
    public (int Line, int Column) Position(int offset)
    {
        if (_lineStarts == null)
        {
            var starts = new List<int> { 0 };
            for (var i = 0; i < Text.Length; i++) if (Text[i] == '\n') starts.Add(i + 1);
            _lineStarts = starts.ToArray();
        }
        var idx = Array.BinarySearch(_lineStarts, offset);
        if (idx < 0) idx = ~idx - 1;
        return (idx + 1, offset - _lineStarts[idx] + 1);
    }

    /// <summary>Innermost element whose source range contains the offset.</summary>
    public Elem? ElementAt(int offset)
    {
        Elem? best = null;
        var cur = Root;
        while (cur != null && cur.Start <= offset && offset < cur.End)
        {
            best = cur;
            cur = cur.Els().FirstOrDefault(c => c.Start <= offset && offset < c.End);
        }
        return best;
    }
}

public static class Xml
{
    public static string Decode(string raw)
    {
        if (raw.Contains('\r')) raw = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        if (!raw.Contains('&')) return raw;
        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] != '&')
            {
                sb.Append(raw[i]);
                continue;
            }
            var j = raw.IndexOf(';', i);
            if (j < 0)
            {
                sb.Append('&');
                continue;
            }
            var ent = raw[(i + 1)..j];
            switch (ent)
            {
                case "lt": sb.Append('<'); break;
                case "gt": sb.Append('>'); break;
                case "amp": sb.Append('&'); break;
                case "quot": sb.Append('"'); break;
                case "apos": sb.Append('\''); break;
                default:
                    if (ent.StartsWith("#x", StringComparison.OrdinalIgnoreCase) && int.TryParse(ent.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var h)) sb.Append(char.ConvertFromUtf32(h));
                    else if (ent.StartsWith('#') && int.TryParse(ent.AsSpan(1), out var d)) sb.Append(char.ConvertFromUtf32(d));
                    else sb.Append('&').Append(ent).Append(';');
                    break;
            }
            i = j;
        }
        return sb.ToString();
    }

    public static string EncodeText(string v, string eol)
    {
        var sb = new StringBuilder(v.Length + 8);
        foreach (var c in v)
        {
            switch (c)
            {
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '&': sb.Append("&amp;"); break;
                case '\n': sb.Append(eol); break;
                case '\r': break;
                default:
                    if (c >= 0x20 || c == '\t') sb.Append(c); // other control characters are not valid XML 1.0
                    break;
            }
        }
        return sb.ToString();
    }

    public static string EncodeAttr(string v) => EncodeText(v, " ").Replace("\"", "&quot;");
}
