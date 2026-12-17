using System.Runtime.InteropServices;
using cdn_api;
using Microsoft.Extensions.Options;

namespace StockCount.Web.Infrastructure;

/// <summary>
/// One shared Comarch XL API session (technical operator) for the whole app.
/// The XL API is not thread-safe, so every call is serialized by a lock.
/// Readings stay open in XL (opening takes ~1.2 s) and are closed after 30 s without use.
/// </summary>
public sealed class XlService(IOptions<XlApiOptions> options, ILogger<XlService> logger)
{
    private const int AddItemFunction = 103;
    private const int OpenReadingFunction = 105;
    private const int AddAction = 0;
    private const int DeleteAction = 2;
    private const int ReadingClosedError = 228;

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReloginInterval = TimeSpan.FromMinutes(1);

    [DllImport("ClaRUN.dll")]
    private static extern void AttachThreadToClarion(int flag);

    private readonly XlApiOptions _options = options.Value;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, OpenReading> _openReadings = [];
    private Timer? _idleTimer;
    private int _session;
    private bool _loggedIn;
    private DateTime _lastRelogin = DateTime.MinValue;

    private sealed class OpenReading(int handle)
    {
        public int Handle { get; } = handle;
        public DateTime LastUsed { get; set; } = DateTime.UtcNow;
    }

    public void Login()
    {
        lock (_lock)
        {
            AttachThreadToClarion(1);
            LoginCore();
        }
    }

    public void Logout()
    {
        lock (_lock)
        {
            if (!_loggedIn) return;
            AttachThreadToClarion(1);
            foreach (var id in _openReadings.Keys.ToList()) CloseReading(id);
            LogoutCore();
        }
    }

    public void AddItem(int readingId, int productId, string quantity) =>
        OnOpenReading(readingId, handle => cdn_api.cdn_api.XLDodajPozycjeOdczytuInw(_session, handle,
            new XLPozycjaOdczytuInwInfo_20251
            {
                Wersja = _options.Version,
                TwrNumer = productId,
                Ilosc = quantity,
                Akcja = AddAction
            }));

    public void DeleteItem(int readingId, int itemId, int productId) =>
        OnOpenReading(readingId, handle => cdn_api.cdn_api.XLDodajPozycjeOdczytuInw(_session, handle,
            new XLPozycjaOdczytuInwInfo_20251
            {
                Wersja = _options.Version,
                TwrNumer = productId,
                IOTID = itemId,
                Akcja = DeleteAction
            }));

    private void OnOpenReading(int readingId, Func<int, int> operation)
    {
        lock (_lock)
        {
            AttachThreadToClarion(1);
            if (!_loggedIn) LoginCore();

            var (reading, justOpened) = EnsureOpen(readingId);
            int result = operation(reading.Handle);
            if (result != 0 && !justOpened)
            {
                // The cached handle may be stale (e.g. the reading changed in XL)
                logger.LogWarning("Operation on reading {Reading} returned {Code}, reopening the reading", readingId, result);
                CloseReading(readingId);
                (reading, _) = EnsureOpen(readingId);
                result = operation(reading.Handle);
            }

            if (result != 0)
            {
                CloseReading(readingId);
                throw new XlException(DescribeError(AddItemFunction, result));
            }

            reading.LastUsed = DateTime.UtcNow;
            _idleTimer ??= new Timer(_ => CloseIdleReadings(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        }
    }

    private (OpenReading Reading, bool JustOpened) EnsureOpen(int readingId)
    {
        if (_openReadings.TryGetValue(readingId, out var open)) return (open, false);

        int handle = 0;
        int result = OpenReadingCore(readingId, ref handle);
        if (result != 0 && CanRelogin(result))
        {
            // The session may have expired. Relogin invalidates every terminal's open readings, so not too often.
            logger.LogWarning("XLOtworzOdczytInw returned {Code} for reading {Reading}, logging in to XL again", result, readingId);
            _lastRelogin = DateTime.UtcNow;
            LogoutCore();
            LoginCore();
            result = OpenReadingCore(readingId, ref handle);
        }
        if (result != 0)
            throw new XlException(DescribeError(OpenReadingFunction, result));

        open = new OpenReading(handle);
        _openReadings[readingId] = open;
        return (open, true);
    }

    private bool CanRelogin(int code) =>
        Math.Abs(code) != ReadingClosedError && DateTime.UtcNow - _lastRelogin > ReloginInterval;

    private void CloseReading(int readingId)
    {
        if (!_openReadings.Remove(readingId, out var reading)) return;
        try
        {
            int result = cdn_api.cdn_api.XLZamknijOdczytInw(_session, reading.Handle, new XLZamknijOdczytInwInfo_20251
            {
                Wersja = _options.Version,
                InOID = readingId,
                OdczytZamkniety = 0, // keep the reading open for further counting
                TrybWsadowy = 1
            });
            if (result != 0)
                logger.LogWarning("XLZamknijOdczytInw returned {Code} for reading {Reading}", result, readingId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to close reading {Reading}", readingId);
        }
    }

    private void CloseIdleReadings()
    {
        // An exception on the timer thread would crash the process
        try
        {
            lock (_lock)
            {
                var cutoff = DateTime.UtcNow - IdleTimeout;
                var idle = _openReadings.Where(r => r.Value.LastUsed < cutoff).Select(r => r.Key).ToList();
                if (idle.Count == 0) return;
                AttachThreadToClarion(1);
                foreach (var id in idle) CloseReading(id);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to close idle readings");
        }
    }

    private int OpenReadingCore(int readingId, ref int handle) =>
        cdn_api.cdn_api.XLOtworzOdczytInw(_session, ref handle, new XLOtworzOdczytInwInfo_20251
        {
            Wersja = _options.Version,
            InOID = readingId
        });

    private void LoginCore()
    {
        var info = new XLLoginInfo_20251
        {
            Wersja = _options.Version,
            ProgramID = _options.ProgramId,
            Baza = _options.Database,
            OpeIdent = _options.Operator,
            OpeHaslo = _options.Password,
            Winieta = -1,
            TrybWsadowy = 1 // no dialogs on the server
        };

        int session = 0;
        int result = cdn_api.cdn_api.XLLogin(info, ref session);
        if (result != 0)
        {
            _loggedIn = false;
            throw new XlException($"Nie udało się zalogować do Comarch XL (kod błędu {result}).");
        }

        _session = session;
        _loggedIn = true;
        logger.LogInformation("Logged in to Comarch XL, database {Database}, session {Session}", _options.Database, _session);
    }

    private void LogoutCore()
    {
        _openReadings.Clear(); // handles die with the session
        if (!_loggedIn) return;
        try
        {
            int result = cdn_api.cdn_api.XLLogout(_session);
            if (result != 0) logger.LogWarning("XLLogout returned {Code}", result);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to log out of XL");
        }
        _loggedIn = false;
    }

    private string DescribeError(int function, int code)
    {
        try
        {
            var info = new XLKomunikatInfo_20251 { Wersja = _options.Version, Funkcja = function, Blad = code, Tryb = 0 };
            if (cdn_api.cdn_api.XLOpisBledu(info) != 0 || string.IsNullOrWhiteSpace(info.OpisBledu))
                return $"Błąd Comarch XL (kod {code}).";

            // e.g. "BŁĘDY:|Odczyt inwentaryzacyjny jest zamknięty. (OtworzOdczytInw-228)"
            var text = info.OpisBledu.Replace("BŁĘDY:", "", StringComparison.OrdinalIgnoreCase);
            return string.Join(" ", text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        catch
        {
            return $"Błąd Comarch XL (kod {code}).";
        }
    }
}

/// <summary>Logs in to XL at startup without blocking it, and logs out on shutdown.</summary>
public sealed class XlLoginHostedService(XlService xl, ILogger<XlLoginHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(() =>
        {
            try { xl.Login(); }
            catch (Exception ex) { logger.LogError(ex, "XL login at startup failed; will retry on first save"); }
        }, cancellationToken);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        try { xl.Logout(); }
        catch (Exception ex) { logger.LogError(ex, "XL logout failed"); }
        return Task.CompletedTask;
    }
}
