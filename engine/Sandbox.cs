using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RdlcStudio.Engine;

/// <summary>
/// Public mode (RDLC_PUBLIC_MODE=true): anonymous visitors send layouts whose VB expressions and code the report engine
/// compiles and runs in-process, without any sandbox. Before rendering, refuse layouts that could reach the file system,
/// the network, processes or reflection, external images and subreports.
/// </summary>
public static partial class Sandbox
{
    public static bool PublicMode { get; } = IsTrue(Environment.GetEnvironmentVariable("RDLC_PUBLIC_MODE"));

    public static bool IsTrue(string? v) => v is not null && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static readonly HashSet<string> Forbidden = new(StringComparer.Ordinal)
    {
        "system", "microsoft", "io", "file", "files", "filesystem", "directory", "directoryinfo", "fileinfo", "path", "drive", "driveinfo",
        "process", "processstartinfo", "diagnostics", "environment", "environ", "command", "appdomain", "assembly", "assemblies",
        "reflection", "activator", "gettype", "gettypes", "gettypefromprogid", "type", "typeof", "getmethod", "getmethods", "getfield",
        "getproperty", "getmember", "invokemember", "invoke", "dynamicinvoke", "createinstance", "createdelegate", "delegate", "addressof",
        "createobject", "getobject", "callbyname", "shell", "appactivate", "sendkeys", "interaction", "net", "webclient", "webrequest",
        "httpwebrequest", "httpclient", "sockets", "socket", "tcpclient", "udpclient", "dns", "uri", "web", "xml", "xmldocument",
        "xmlreader", "xmltextreader", "xdocument", "xelement", "linq", "runtime", "interopservices", "marshal", "unsafe", "gchandle",
        "threading", "thread", "threadpool", "tasks", "task", "timer", "timers", "security", "cryptography", "configuration",
        "resources", "data", "sqlclient", "odbc", "oledb", "console", "gc", "my", "imports", "inherits", "implements", "declare", "lib",
        "alias", "kill", "rename", "fileopen", "fileclose", "fileget", "fileput", "filecopy", "filelen", "filedatetime", "fileattr",
        "freefile", "lineinput", "inputstring", "input", "print", "printline", "write", "writeline", "getattr", "setattr", "dir",
        "mkdir", "rmdir", "chdir", "chdrive", "curdir", "savesetting", "getsetting", "getallsettings", "deletesetting", "beep",
        "registry", "win32", "serialization", "binaryformatter", "codedom", "compiler", "emit", "dynamic", "expressions", "loader",
        "native", "nativelibrary", "dllimport", "intptr", "uintptr",
    };

    /// <summary>Throws an EditException naming what is not allowed.</summary>
    public static void Check(string xml)
    {
        if (Problem(xml) is { } p) throw new EditException(p);
    }

    /// <summary>What is not allowed, else null. Does not throw: under Wine, unwinding a managed exception here can hang the engine.</summary>
    public static string? Problem(string xml)
    {
        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart((char)0xFEFF)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            return "This layout is not valid XML: " + e.Message;
        }
        foreach (var e in doc.Descendants())
        {
            var name = e.Name.LocalName;
            if (name is "CodeModules" or "Classes" or "Subreport")
                return $"<{name}> is not allowed in the public sandbox.";
            if (name == "Image" && e.Elements().FirstOrDefault(x => x.Name.LocalName == "Source")?.Value.Trim() is { } src && !src.Equals("Embedded", StringComparison.OrdinalIgnoreCase) && !src.Equals("Database", StringComparison.OrdinalIgnoreCase))
                return $"Images from '{src}' are not allowed in the public sandbox: embed them in the layout.";
            if (e.HasElements) continue;
            var text = e.Value;
            var problem = name == "Code" ? Scan(text, "the VB code") : text.TrimStart().StartsWith('=') ? Scan(text, $"an expression of <{name}>") : null;
            if (problem != null) return problem;
        }
        return null;
    }

    private static string? Scan(string vb, string where)
    {
        var code = FoldWidth(Strip(vb)).ToLowerInvariant();
        foreach (Match m in Identifier().Matches(code))
        {
            if (m.Index > 0 && code[m.Index - 1] == '!') continue;
            if (Forbidden.Contains(m.Value))
                return $"'{m.Value}' in {where} is not allowed in the public sandbox (no file, network, process or reflection access).";
        }
        return null;
    }

    /// <summary>VB matches identifiers regardless of width: full-width letters are folded to ASCII (no string.Normalize, which hangs under Wine).</summary>
    private static string FoldWidth(string s)
    {
        var a = s.ToCharArray();
        for (var i = 0; i < a.Length; i++)
            if (a[i] is >= '\uFF01' and <= '\uFF5E') a[i] = (char)(a[i] - 0xFEE0);
        return new string(a);
    }

    /// <summary>The VB text without string literals and comments.</summary>
    private static string Strip(string vb)
    {
        var sb = new StringBuilder(vb.Length);
        for (var i = 0; i < vb.Length; i++)
        {
            var c = vb[i];
            if (c is '"' or '“' or '”')
            {
                i++;
                while (i < vb.Length)
                {
                    if (vb[i] is '"' or '“' or '”')
                    {
                        if (i + 1 < vb.Length && vb[i + 1] is '"' or '“' or '”') { i += 2; continue; }
                        break;
                    }
                    i++;
                }
                sb.Append(" \"\" ");
                continue;
            }
            if (c is '\'' or '‘' or '’' || (char.ToLowerInvariant(c) == 'r' && RemAt(vb, i)))
            {
                while (i < vb.Length && vb[i] != '\n') i++;
                sb.Append('\n');
                continue;
            }
            sb.Append(c is '[' or ']' ? ' ' : c);
        }
        return sb.ToString();
    }

    private static bool RemAt(string s, int i) =>
        (i == 0 || !char.IsLetterOrDigit(s[i - 1]) && s[i - 1] != '_') && i + 3 <= s.Length && s.AsSpan(i, 3).Equals("rem", StringComparison.OrdinalIgnoreCase) && (i + 3 == s.Length || char.IsWhiteSpace(s[i + 3]));

    [GeneratedRegex(@"[\p{L}_][\p{L}\p{N}_]*")]
    private static partial Regex Identifier();
}
