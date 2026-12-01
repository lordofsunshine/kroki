using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Kroki.Agent;

public sealed class ProcessResult
{
    public int ExitCode { get; init; }
    public string Output { get; init; } = "";
    public bool TimedOut { get; init; }
}

public static class ProcessRunner
{
    private const int MaxOutputChars = 20000;
    private const int HeadChars = 15000;

    static ProcessRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static async Task<ProcessResult> RunAsync(
        string workspace,
        string command,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new InvalidDataException("a command is required");
        if (!Directory.Exists(workspace))
            throw new DirectoryNotFoundException("workspace not found");

        string shell = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        var encoding = ConsoleEncoding();
        var startInfo = new ProcessStartInfo
        {
            FileName = shell,
            WorkingDirectory = workspace,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/s");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add(command);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
                throw new IOException("the command could not be started");
        }
        catch (Win32Exception ex)
        {
            throw new IOException("the command could not be started: " + ex.Message, ex);
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        var deadline = DateTime.UtcNow + timeout;
        bool timedOut = false;
        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutSource.CancelAfter(timeout);
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            if (ct.IsCancellationRequested)
                throw;
            timedOut = true;
        }

        string standardOutput = await FinishAsync(output);
        string standardError = await FinishAsync(error);
        try
        {
            if (!process.HasExited)
                KillTree(process);
        }
        catch (InvalidOperationException)
        {
        }

        int exitCode = timedOut ? -1 : SafeExitCode(process);
        string text = Compose(standardOutput, standardError, timedOut, exitCode, timeout);
        return new ProcessResult { ExitCode = exitCode, Output = text, TimedOut = timedOut };

        static async Task<string> FinishAsync(Task<string> task)
        {
            try
            {
                return await task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                return "";
            }
        }

        string Compose(string stdout, string stderr, bool expired, int code, TimeSpan limit)
        {
            var builder = new StringBuilder();
            if (expired)
                builder.AppendLine("timeout: the command was stopped after " + Math.Round(limit.TotalSeconds) + " s");
            else
                builder.AppendLine("exit code: " + code);
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                builder.AppendLine("stdout:");
                builder.AppendLine(stdout.TrimEnd());
            }
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                builder.AppendLine("stderr:");
                builder.AppendLine(stderr.TrimEnd());
            }
            if (string.IsNullOrWhiteSpace(stdout) && string.IsNullOrWhiteSpace(stderr))
                builder.AppendLine("(no output)");
            string result = builder.ToString().TrimEnd();
            return result.Length <= MaxOutputChars
                ? result
                : result[..HeadChars] + "\n… output truncated (" + (result.Length - MaxOutputChars) + " characters) …\n" +
                  result[^4000..];
        }
    }

    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(true);
            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static Encoding ConsoleEncoding()
    {
        try
        {
            int codePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            if (codePage == Encoding.UTF8.CodePage)
                return new UTF8Encoding(false);
            return Encoding.GetEncoding(codePage, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }
}
