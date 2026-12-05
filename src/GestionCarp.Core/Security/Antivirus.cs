using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GestionCarp.Core.Security;

/// <summary>Qué dijo el antivirus de un archivo, reducido a lo que importa para decidir si se toca.</summary>
public enum ScanVerdict
{
    /// <summary>Revisado y limpio: se puede procesar.</summary>
    Clean,

    /// <summary>Detectado: no se renombra ni se mueve.</summary>
    Detected,

    /// <summary>No se pudo revisar del todo (en uso, tiempo agotado, fallo del antivirus…): no se toca, se reintenta.</summary>
    Unchecked,

    /// <summary>El antivirus no lo revisa a propósito (demasiado grande, enlace…).</summary>
    Skipped,

    /// <summary>Ya no existe (lo borró o lo movió otro programa).</summary>
    Missing,
}

public sealed record ScannedFile(string Path, ScanVerdict Verdict, IReadOnlyList<string> Reasons, string? QuarantineId, string? Detail)
{
    public bool Quarantined => QuarantineId is not null;
}

/// <summary>
/// Resultado de una llamada a «mi-antivirus escanear --json» (contrato versión 1, ver CONTRATO_JSON.md del antivirus).
/// </summary>
public sealed class AntivirusReport
{
    public const int Contract = 1;

    private readonly Dictionary<string, ScannedFile> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ScannedFile> _filesIgnoreCase = new(StringComparer.OrdinalIgnoreCase);

    private AntivirusReport() { }

    /// <summary>Texto del fallo si la llamada entera no sirvió (todo cuenta como no revisado).</summary>
    public string? Error { get; private init; }

    public bool Failed => Error is not null;
    public int ExitCode { get; private init; }

    /// <summary>Hashes maliciosos cargados (0 = sin listas descargadas).</summary>
    public long Hashes { get; private init; }

    public bool Yara { get; private init; }
    public string? Warning { get; private init; }
    public IReadOnlyCollection<ScannedFile> Files => _files.Values;

    /// <summary>Lo que dijo de una ruta. Si no aparece en la respuesta, no está revisada.</summary>
    public ScannedFile Get(string path)
    {
        if (!Failed && (_files.TryGetValue(path, out var file) || _filesIgnoreCase.TryGetValue(path, out file)))
            return file with { Path = path };
        return new ScannedFile(path, ScanVerdict.Unchecked, Array.Empty<string>(), null, Error);
    }

    public static AntivirusReport Fail(string error, int exitCode = -1) => new() { Error = error, ExitCode = exitCode };

    /// <summary>Interpreta la salida estándar y el código de salida del antivirus.</summary>
    public static AntivirusReport Parse(string stdout, int exitCode, string? stderr = null)
    {
        string? LastLine(string? text) => text?.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);

        if (exitCode is not (0 or 1 or 3))
        {
            string? error = null;
            if (exitCode == 4)
            {
                try
                {
                    using var failure = JsonDocument.Parse(stdout);
                    if (failure.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) error = e.GetString();
                }
                catch (JsonException) { }
            }
            return Fail(error ?? LastLine(stderr) ?? $"exit code {exitCode}", exitCode);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(stdout);
        }
        catch (JsonException)
        {
            return Fail(LastLine(stderr) ?? "invalid JSON", exitCode);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("contrato", out var contract)
                || contract.ValueKind != JsonValueKind.Number || contract.GetInt32() != Contract)
                return Fail("unsupported contract", exitCode);

            long hashes = 0;
            bool yara = false;
            string? warning = null;
            if (root.TryGetProperty("firmas", out var signatures) && signatures.ValueKind == JsonValueKind.Object)
            {
                if (signatures.TryGetProperty("hashes", out var h) && h.ValueKind == JsonValueKind.Number) hashes = h.GetInt64();
                if (signatures.TryGetProperty("yara", out var y)) yara = y.ValueKind == JsonValueKind.True;
                warning = Text(signatures, "aviso");
            }

            var report = new AntivirusReport { ExitCode = exitCode, Hashes = hashes, Yara = yara, Warning = warning };
            if (root.TryGetProperty("archivos", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in files.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || Text(item, "ruta") is not { Length: > 0 } path) continue;
                    var reasons = new List<string>();
                    if (item.TryGetProperty("motivos", out var m) && m.ValueKind == JsonValueKind.Array)
                        reasons.AddRange(m.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!));
                    var file = new ScannedFile(path, VerdictOf(Text(item, "estado")), reasons, Text(item, "cuarentena_id"), Text(item, "detalle"));
                    report._files[path] = file;
                    report._filesIgnoreCase.TryAdd(path, file);
                }
            }
            return report;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static ScanVerdict VerdictOf(string? state) => state switch
    {
        "limpio" => ScanVerdict.Clean,
        "detectado" => ScanVerdict.Detected,
        "saltado" => ScanVerdict.Skipped,
        "no_existe" => ScanVerdict.Missing,
        _ => ScanVerdict.Unchecked, // «tiempo_agotado», «error» o un estado que no conocemos
    };
}

/// <summary>Versión del antivirus instalado.</summary>
public sealed record AntivirusInfo(string Name, string Version);

/// <summary>
/// Lanza «mi-antivirus» (un programa en Python aparte) como proceso: cada llamada es independiente.
/// Si no está instalado, GestionCarp oculta sus opciones.
/// </summary>
public sealed class AntivirusClient
{
    public const string ProgramName = "mi-antivirus";

    public AntivirusClient(string folder) => Folder = folder;

    /// <summary>Carpeta del antivirus (la que tiene config.py y .venv).</summary>
    public string Folder { get; }

    /// <summary>El Python de su entorno virtual.</summary>
    public string PythonPath => PythonFor(Folder);

    public static string PythonFor(string folder) => OperatingSystem.IsWindows()
        ? Path.Combine(folder, ".venv", "Scripts", "python.exe")
        : Path.Combine(folder, ".venv", "bin", "python");

    /// <summary>¿Parece la carpeta del antivirus? (comprobación rápida, sin lanzarlo).</summary>
    public static bool LooksInstalled(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, "config.py"))
        && Directory.Exists(Path.Combine(folder, "mi_antivirus")) && File.Exists(PythonFor(folder));

    /// <summary>La carpeta configurada o, si no hay, la primera de los sitios habituales donde esté instalado.</summary>
    public static string? Locate(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return LooksInstalled(configured) ? configured : null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var bases = new[]
        {
            home,
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(home, "source", "repos"),
            Path.Combine(home, "Projects"),
            Path.Combine(home, "Proyectos"),
            Path.Combine(home, "dev"),
        };
        return bases.Where(b => b.Length > 0).Distinct().Select(b => Path.Combine(b, ProgramName)).FirstOrDefault(LooksInstalled);
    }

    /// <summary>«version --json»: null si no arranca, falla o habla otro contrato.</summary>
    public async Task<AntivirusInfo?> ProbeAsync(CancellationToken ct = default)
    {
        var run = await RunAsync(new[] { "-m", "mi_antivirus", "version", "--json" }, null, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (run is not { ExitCode: 0 } r) return null;
        try
        {
            using var doc = JsonDocument.Parse(r.Stdout);
            var root = doc.RootElement;
            if (!root.TryGetProperty("contrato", out var c) || c.ValueKind != JsonValueKind.Number || c.GetInt32() != AntivirusReport.Contract) return null;
            string name = ProgramName, version = "";
            if (root.TryGetProperty("programa", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                if (p.TryGetProperty("nombre", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString()!;
                if (p.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String) version = v.GetString()!;
            }
            return new AntivirusInfo(name, version);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Tiempo límite de una llamada: cargar las firmas más un margen por archivo.</summary>
    public static TimeSpan TimeoutFor(int files) => TimeSpan.FromSeconds(Math.Min(1800, 60 + 10L * files));

    /// <summary>Escanea unas rutas absolutas en una sola llamada (las rutas van por la entrada estándar).</summary>
    /// <param name="quarantine">Apartar lo detectado. Sin esto el antivirus no toca nada.</param>
    public async Task<AntivirusReport> ScanAsync(IReadOnlyList<string> paths, bool quarantine, CancellationToken ct = default)
    {
        if (paths.Count == 0) return AntivirusReport.Parse("{\"contrato\":1,\"archivos\":[]}", 0);
        var args = new List<string> { "-m", "mi_antivirus", "escanear", "--json", "--lista", "-" };
        if (quarantine) args.Add("--cuarentena");
        string input = string.Join("\n", paths.Select(Path.GetFullPath)) + "\n";
        var run = await RunAsync(args, input, TimeoutFor(paths.Count), ct).ConfigureAwait(false);
        if (run is not { } r) return AntivirusReport.Fail("not available");
        if (r.TimedOut) return AntivirusReport.Fail("timeout");
        return AntivirusReport.Parse(r.Stdout, r.ExitCode, r.Stderr);
    }

    private sealed record Run(int ExitCode, string Stdout, string Stderr, bool TimedOut);

    private async Task<Run?> RunAsync(IEnumerable<string> args, string? input, TimeSpan timeout, CancellationToken ct)
    {
        string python = PythonPath;
        if (!File.Exists(python)) return null;
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(python)
        {
            WorkingDirectory = Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try
            {
                if (input is not null) await process.StandardInput.WriteAsync(input).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException) { } // terminó antes de leer (por ejemplo, un error de uso)

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                ct.ThrowIfCancellationRequested();
                return new Run(-1, "", "", TimedOut: true);
            }
            return new Run(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), false);
        }
    }
}
