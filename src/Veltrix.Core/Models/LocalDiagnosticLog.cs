namespace Veltrix.Core.Models;

public static class LocalDiagnosticLog
{
    private const long MaximumBytes = 128 * 1024;
    private static readonly object Gate = new();

    public static void Write(string fileName, string operation, Exception error)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(Path.GetDirectoryName(AgentProtocol.StartupErrorPath)!, fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (new FileInfo(path) is { Exists: true, Length: >= MaximumBytes })
                    File.Move(path, path + ".previous", overwrite: true);
                var detail = error.ToString();
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {operation} 0x{error.HResult:X8}{Environment.NewLine}" +
                    detail[..Math.Min(detail.Length, 12000)] + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
