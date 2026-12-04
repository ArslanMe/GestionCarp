using GestionCarp.Core.Localization;
using GestionCarp.Core.Security;

namespace GestionCarp.Core.Watch;

/// <summary>Qué archivos se pueden procesar después de pasarlos por el antivirus.</summary>
public sealed class WatchScanResult
{
    public List<string> Allowed { get; } = new();
    public List<WatchLogEntry> Log { get; } = new();
    public int Detected { get; set; }
}

/// <summary>
/// «Escanear antes de procesar»: antes de renombrar u organizar, los archivos que llegan se pasan por mi-antivirus.
/// Lo detectado no se toca; lo que no se pudo revisar se reintenta más tarde (y no se toca mientras tanto).
/// </summary>
public static class WatchScan
{
    /// <summary>Veces que se reintenta un archivo que no se pudo revisar antes de dejarlo estar.</summary>
    public const int MaxAttempts = 3;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(2);

    /// <param name="client">null si el antivirus no está disponible (entonces no se procesa nada y se reintenta).</param>
    /// <param name="tracker">Para reintentar lo no revisado (null en «Procesar ahora»: solo se avisa).</param>
    public static async Task<WatchScanResult> CheckAsync(WatchRule rule, IReadOnlyList<string> files, AntivirusClient? client,
        ArrivalTracker? tracker, DateTime now, CancellationToken ct = default)
    {
        var report = client is null
            ? AntivirusReport.Fail(L.T("av_not_available"))
            : await client.ScanAsync(files, rule.AntivirusQuarantine, ct).ConfigureAwait(false);
        return Apply(rule, files, report, tracker, now);
    }

    /// <summary>
    /// Lo que hace la vigilancia con un lote: si la regla lo pide, primero el antivirus y luego renombrar/organizar lo permitido.
    /// </summary>
    public static async Task<WatchOutcome> ProcessAsync(WatchRule rule, IReadOnlyList<string> files, IReadOnlyList<Rename.RenameRule>? presetRules,
        AntivirusClient? client, ArrivalTracker? tracker, CancellationToken ct = default)
    {
        IReadOnlyList<string> allowed = files;
        WatchScanResult? scan = null;
        if (rule.ScanWithAntivirus)
        {
            scan = await CheckAsync(rule, files, client, tracker, DateTime.Now, ct).ConfigureAwait(false);
            allowed = scan.Allowed;
        }
        var outcome = allowed.Count == 0 ? new WatchOutcome() : await Task.Run(() => WatchProcessor.Process(rule, allowed, presetRules, DateTime.Now), ct).ConfigureAwait(false);
        if (scan is not null)
        {
            outcome.Log.InsertRange(0, scan.Log);
            outcome.Detected = scan.Detected;
        }
        return outcome;
    }

    /// <summary>Decide archivo por archivo según lo que dijo el antivirus.</summary>
    public static WatchScanResult Apply(WatchRule rule, IReadOnlyList<string> files, AntivirusReport report, ArrivalTracker? tracker, DateTime now)
    {
        var result = new WatchScanResult();
        if (report.Failed)
            result.Log.Add(new WatchLogEntry(now, rule.Name, "🛡", L.F("av_failed", report.Error ?? ""), true));

        foreach (var path in files)
        {
            var file = report.Get(path);
            string name = Path.GetFileName(path);
            switch (file.Verdict)
            {
                case ScanVerdict.Clean:
                    tracker?.ForgetAttempts(path);
                    result.Allowed.Add(path);
                    break;
                case ScanVerdict.Skipped:
                    // El antivirus no revisa esto a propósito (por ejemplo, más de 200 MB): se procesa, pero se dice.
                    tracker?.ForgetAttempts(path);
                    result.Allowed.Add(path);
                    result.Log.Add(new WatchLogEntry(now, rule.Name, name, L.T("av_skipped"), false));
                    break;
                case ScanVerdict.Detected:
                    tracker?.ForgetAttempts(path);
                    result.Detected++;
                    string reasons = file.Reasons.Count > 0 ? string.Join(", ", file.Reasons) : "?";
                    result.Log.Add(new WatchLogEntry(now, rule.Name, name,
                        L.F(file.Quarantined ? "av_detected_quarantined" : "av_detected_kept", reasons), true));
                    break;
                case ScanVerdict.Missing:
                    tracker?.ForgetAttempts(path);
                    break;
                default:
                    if (tracker is null)
                    {
                        if (!report.Failed) result.Log.Add(new WatchLogEntry(now, rule.Name, name, L.T("av_unchecked"), true));
                    }
                    else if (tracker.Retry(path, now + RetryDelay, MaxAttempts) is var attempt && attempt > 0)
                    {
                        if (!report.Failed) result.Log.Add(new WatchLogEntry(now, rule.Name, name, L.F("av_unchecked_retry", attempt, MaxAttempts), true));
                    }
                    else
                    {
                        result.Log.Add(new WatchLogEntry(now, rule.Name, name, L.T("av_gave_up"), true));
                    }
                    break;
            }
        }
        return result;
    }
}
