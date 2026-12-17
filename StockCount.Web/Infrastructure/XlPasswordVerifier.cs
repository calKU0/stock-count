using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using cdn_api;
using Microsoft.Extensions.Options;

namespace StockCount.Web.Infrastructure;

public enum PasswordCheckResult { Valid, WrongPassword, UnknownOperator, XlError }

/// <summary>
/// Verifies an operator password by logging in to Comarch XL (XLLogin + XLLogout).
///
/// This must run in a separate process: in a process that already holds an XL session, XLLogin returns 0
/// for any password and XLLogout kills the main session. The app starts itself with <see cref="ChildProcessArgument"/>
/// and passes the data over stdin.
/// </summary>
public sealed class XlPasswordVerifier(IOptions<XlApiOptions> options, ILogger<XlPasswordVerifier> logger)
{
    public const string ChildProcessArgument = "--verify-xl-password";
    private const int WrongPasswordCode = -5;
    private const int UnknownOperatorCode = -6;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    // Each check briefly takes an XL licence
    private static readonly SemaphoreSlim Concurrency = new(4);

    public async Task<PasswordCheckResult> VerifyAsync(string acronym, string password, CancellationToken ct)
    {
        try
        {
            await Concurrency.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return PasswordCheckResult.XlError;
        }

        int code;
        try
        {
            code = await RunChildProcessAsync(acronym, password, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not verify the XL password of operator {Acronym}", acronym);
            return PasswordCheckResult.XlError;
        }
        finally
        {
            Concurrency.Release();
        }

        switch (code)
        {
            case 0:
                return PasswordCheckResult.Valid;
            case WrongPasswordCode or UnknownOperatorCode:
                logger.LogWarning("Failed login of operator {Acronym} (XL code {Code})", acronym, code);
                return code == WrongPasswordCode ? PasswordCheckResult.WrongPassword : PasswordCheckResult.UnknownOperator;
            default:
                logger.LogError("XLLogin of operator {Acronym} returned {Code}", acronym, code);
                return PasswordCheckResult.XlError;
        }
    }

    private async Task<int> RunChildProcessAsync(string acronym, string password, CancellationToken ct)
    {
        var o = options.Value;
        var directory = AppContext.BaseDirectory;
        var name = typeof(XlPasswordVerifier).Assembly.GetName().Name;
        var exe = Path.Combine(directory, name + ".exe");
        var psi = File.Exists(exe)
            ? new ProcessStartInfo(exe, ChildProcessArgument)
            : new ProcessStartInfo("dotnet", $"\"{Path.Combine(directory, name + ".dll")}\" {ChildProcessArgument}");
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        // Explicit UTF-8: under IIS the default encodings of parent and child differ and break non-ASCII passwords
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.WorkingDirectory = directory;

        var process = Process.Start(psi) ?? throw new InvalidOperationException("Password check process did not start.");
        // The child logs out of XL on its own after printing the result; just clean up later
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ =>
        {
            try { if (!process.HasExited) process.Kill(); } catch { }
            process.Dispose();
        }, TaskScheduler.Default);

        foreach (var line in new[] { o.InstallDirectory ?? "", o.Version.ToString(), o.ProgramId, o.Database, acronym, password })
            await process.StandardInput.WriteLineAsync(line);
        process.StandardInput.Close();

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } output)
            {
                if (output.StartsWith("RESULT ", StringComparison.Ordinal) && int.TryParse(output.AsSpan(7), out var code))
                    return code;
            }
            throw new InvalidOperationException("Password check process exited without a result.");
        }
        catch
        {
            // Do not leave a hung process holding an XL licence
            try { if (!process.HasExited) process.Kill(); } catch { }
            throw;
        }
    }

    /// <summary>Child process entry point: XLLogin, print "RESULT code", XLLogout.</summary>
    public static int RunChildProcess()
    {
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            Console.OutputEncoding = new UTF8Encoding(false);
            string Read() => input.ReadLine() ?? "";
            var installDirectory = Read();
            var version = int.Parse(Read());
            var programId = Read();
            var database = Read();
            var acronym = Read();
            var password = Read();

            if (Directory.Exists(installDirectory))
                Environment.SetEnvironmentVariable("PATH", installDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));

            AttachThreadToClarion(1);
            int session = 0;
            int result = cdn_api.cdn_api.XLLogin(new XLLoginInfo_20251
            {
                Wersja = version,
                ProgramID = programId,
                Baza = database,
                OpeIdent = acronym,
                OpeHaslo = password,
                Winieta = -1,
                TrybWsadowy = 1
            }, ref session);

            Console.Out.WriteLine("RESULT " + result);
            Console.Out.Flush();

            if (result == 0) cdn_api.cdn_api.XLLogout(session);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    [DllImport("ClaRUN.dll")]
    private static extern void AttachThreadToClarion(int flag);
}
