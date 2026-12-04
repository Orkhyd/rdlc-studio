using System.Text;

namespace RdlcStudio.Engine;

/// <summary>Reads and writes a file without changing its encoding signature.</summary>
public sealed record TextFile(string Text, bool Bom)
{
    public static TextFile Read(string path)
    {
        var bytes = ReadShared(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return new TextFile(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), true);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return new TextFile(Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    public static void Write(string path, string text, bool bom)
    {
        // Through a temporary file and one rename, so a reader (an AI agent, a watcher) sees the old report or the new
        // one, never half of one and never none. File.Replace leaves a moment without the file on Windows.
        var tmp = path + ".tmp~";
        File.WriteAllText(tmp, text, new UTF8Encoding(bom));
        try
        {
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException)
        {
            // Replace fails on some network shares and when another program holds the file open.
            File.WriteAllText(path, text, new UTF8Encoding(bom));
            File.Delete(tmp);
        }
    }

    private static byte[] ReadShared(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
            catch (IOException) when (attempt < 5 && File.Exists(path))
            {
                Thread.Sleep(30);
            }
        }
    }
}
