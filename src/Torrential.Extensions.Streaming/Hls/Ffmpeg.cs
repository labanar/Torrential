using System.Diagnostics;
using System.Text;

namespace Torrential.Extensions.Streaming.Hls;

internal static class Ffmpeg
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr);

    public static Process Start(string exe, IEnumerable<string> args, StringBuilder? stderr = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}");
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null && stderr is not null) lock (stderr) stderr.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        return p;
    }

    public static async Task<Result> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var err = new StringBuilder();
        using var p = Start(exe, args, err);
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { Kill(p); throw; }
        return new Result(p.ExitCode, await stdout, err.ToString());
    }

    public static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
    }
}
