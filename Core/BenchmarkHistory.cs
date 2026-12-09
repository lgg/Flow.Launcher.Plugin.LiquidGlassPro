using System.IO;
using System.Text;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal static class BenchmarkHistory
{
    internal static string Load(string root)
    {
        try
        {
            string path = Path.Combine(root, "last-benchmark.txt");
            if (!File.Exists(path) || new FileInfo(path).Length > 128 * 1024) return "No completed benchmark.";
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (IOException) { return "No readable completed benchmark."; }
        catch (UnauthorizedAccessException) { return "No readable completed benchmark."; }
    }

    internal static bool Save(string root, string report)
    {
        string temporary = Path.Combine(root, "last-benchmark-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(temporary, report, Encoding.UTF8);
            File.Move(temporary, Path.Combine(root, "last-benchmark.txt"), true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
