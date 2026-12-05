using GestionCarp.Core.Security;
using GestionCarp.Core.Watch;
using Xunit;

namespace GestionCarp.Core.Tests;

/// <summary>Lectura del contrato JSON de mi-antivirus (versión 1) sin necesidad de tenerlo instalado.</summary>
public class AntivirusReportTests
{
    private static string Json(string files, int code = 1) =>
        "{\"contrato\": 1, \"programa\": {\"nombre\": \"mi-antivirus\", \"version\": \"0.1.0\"}, \"fecha\": \"2026-12-04T22:09:14+00:00\", " +
        "\"segundos\": 0.9, \"codigo_salida\": " + code + ", \"firmas\": {\"hashes\": 1000, \"yara\": true, \"aviso\": null}, " +
        "\"cuarentena_activada\": false, \"resumen\": {}, \"archivos\": [" + files + "], \"clave_nueva\": {\"x\": 1}}";

    private static string File(string path, string state, string reasons = "", string? quarantine = null) =>
        "{\"ruta\": \"" + path.Replace("\\", "\\\\") + "\", \"estado\": \"" + state + "\", \"sha256\": null, \"motivos\": [" + reasons + "], " +
        "\"cuarentena_id\": " + (quarantine is null ? "null" : "\"" + quarantine + "\"") + ", \"detalle\": null}";

    [Fact]
    public void MapsEveryState()
    {
        var report = AntivirusReport.Parse(Json(string.Join(",",
            File("/d/a", "limpio"), File("/d/b", "detectado", "\"hash\", \"yara:propias/senuelo/X\""), File("/d/c", "tiempo_agotado"),
            File("/d/e", "error"), File("/d/f", "saltado"), File("/d/g", "no_existe"), File("/d/h", "estado_del_futuro"))), 1);

        Assert.False(report.Failed);
        Assert.Equal(1000, report.Hashes);
        Assert.True(report.Yara);
        Assert.Equal(ScanVerdict.Clean, report.Get("/d/a").Verdict);
        Assert.Equal(ScanVerdict.Detected, report.Get("/d/b").Verdict);
        Assert.Equal(new[] { "hash", "yara:propias/senuelo/X" }, report.Get("/d/b").Reasons);
        Assert.Equal(ScanVerdict.Unchecked, report.Get("/d/c").Verdict);
        Assert.Equal(ScanVerdict.Unchecked, report.Get("/d/e").Verdict);
        Assert.Equal(ScanVerdict.Skipped, report.Get("/d/f").Verdict);
        Assert.Equal(ScanVerdict.Missing, report.Get("/d/g").Verdict);
        Assert.Equal(ScanVerdict.Unchecked, report.Get("/d/h").Verdict); // estado desconocido = no revisado
        Assert.Equal(ScanVerdict.Unchecked, report.Get("/d/no-esta").Verdict); // no aparece = no revisado
    }

    [Fact]
    public void FindsPathsIgnoringCaseAndKeepsQuarantineId()
    {
        var report = AntivirusReport.Parse(Json(File(@"C:\Users\Yo\Downloads\Setup.EXE", "detectado", "\"hash\"", "7d3f0c56-0000-4000-8000-000000000000")), 1);
        var file = report.Get(@"c:\users\yo\downloads\setup.exe");
        Assert.Equal(ScanVerdict.Detected, file.Verdict);
        Assert.True(file.Quarantined);
        Assert.Equal(@"c:\users\yo\downloads\setup.exe", file.Path);
    }

    [Theory]
    [InlineData(2, "", "uso incorrecto")]
    [InlineData(4, "{\"contrato\": 1, \"error\": \"se rompió\"}", "se rompió")]
    [InlineData(-1, "", "exit code -1")]
    [InlineData(137, "", "exit code 137")]
    public void FailedCallsLeaveEverythingUnchecked(int code, string stdout, string expected)
    {
        var report = AntivirusReport.Parse(stdout, code, code == 2 ? "uso: ...\nuso incorrecto\n" : "");
        Assert.True(report.Failed);
        Assert.Equal(expected, report.Error);
        Assert.Equal(ScanVerdict.Unchecked, report.Get("/d/a").Verdict);
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("{\"contrato\": 2, \"archivos\": []}")]
    [InlineData("[]")]
    public void RejectsGarbageAndOtherContracts(string stdout)
    {
        var report = AntivirusReport.Parse(stdout, 0);
        Assert.True(report.Failed);
        Assert.Equal(ScanVerdict.Unchecked, report.Get("/d/a").Verdict);
    }
}

public class WatchScanTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0);
    private static readonly WatchRule Rule = new() { Name = "Descargas", Folder = "/d", ScanWithAntivirus = true };

    private static AntivirusReport Report(params (string Path, string State)[] files) => AntivirusReport.Parse(
        "{\"contrato\":1,\"archivos\":[" + string.Join(",", files.Select(f =>
            "{\"ruta\":\"" + f.Path + "\",\"estado\":\"" + f.State + "\",\"sha256\":null,\"motivos\":[\"hash\"],\"cuarentena_id\":null,\"detalle\":null}")) + "]}", 1);

    [Fact]
    public void OnlyCleanAndSkippedFilesAreProcessed()
    {
        var files = new[] { "/d/limpio", "/d/malo", "/d/grande", "/d/borrado", "/d/en-uso" };
        var result = WatchScan.Apply(Rule, files,
            Report(("/d/limpio", "limpio"), ("/d/malo", "detectado"), ("/d/grande", "saltado"), ("/d/borrado", "no_existe"), ("/d/en-uso", "error")),
            tracker: null, Now);

        Assert.Equal(new[] { "/d/limpio", "/d/grande" }, result.Allowed);
        Assert.Equal(1, result.Detected);
        Assert.Contains(result.Log, e => e.File == "malo" && e.IsError);
        Assert.Contains(result.Log, e => e.File == "en-uso" && e.IsError);
        Assert.DoesNotContain(result.Log, e => e.File == "borrado");
    }

    [Fact]
    public void UncheckedFilesAreRetriedAndThenLeftAlone()
    {
        var tracker = new ArrivalTracker();
        var report = Report(("/d/en-uso", "tiempo_agotado"));
        for (int attempt = 1; attempt <= WatchScan.MaxAttempts; attempt++)
        {
            var result = WatchScan.Apply(Rule, new[] { "/d/en-uso" }, report, tracker, Now);
            Assert.Empty(result.Allowed);
            Assert.Equal(1, tracker.PendingCount); // vuelve a la cola para reintentarlo
            // Antes de que pase el tiempo de espera no se vuelve a entregar.
            Assert.Empty(tracker.TakeReady(Now.AddMinutes(1), TimeSpan.FromSeconds(10), _ => 5, _ => false));
            Assert.Equal(new[] { "/d/en-uso" }, tracker.TakeReady(Now.AddMinutes(3), TimeSpan.FromSeconds(10), _ => 5, _ => false));
        }
        var last = WatchScan.Apply(Rule, new[] { "/d/en-uso" }, report, tracker, Now);
        Assert.Equal(0, tracker.PendingCount);
        Assert.Contains(last.Log, e => e.IsError);
    }

    [Fact]
    public void AFailedCallTouchesNothing()
    {
        var tracker = new ArrivalTracker();
        var result = WatchScan.Apply(Rule, new[] { "/d/a", "/d/b" }, AntivirusReport.Fail("timeout"), tracker, Now);
        Assert.Empty(result.Allowed);
        Assert.Equal(2, tracker.PendingCount);
        Assert.Single(result.Log); // una sola línea para todo el lote
    }

    [Fact]
    public async Task WithoutAntivirusNothingIsProcessed()
    {
        string dir = Directory.CreateTempSubdirectory("gc-av-").FullName;
        try
        {
            string file = Path.Combine(dir, "a.txt");
            System.IO.File.WriteAllText(file, "hola");
            var rule = new WatchRule { Name = "t", Folder = dir, ScanWithAntivirus = true, Organize = true, Template = "{tipo}" };
            var outcome = await WatchScan.ProcessAsync(rule, new[] { file }, null, client: null, tracker: null);
            Assert.True(System.IO.File.Exists(file)); // no se ha movido
            Assert.Equal(0, outcome.Processed);
            Assert.Contains(outcome.Log, e => e.IsError);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>
/// Contra el antivirus de verdad, si está instalado (variable GESTIONCARP_ANTIVIRUS o los sitios habituales).
/// Sin antivirus, estas pruebas no comprueban nada.
/// </summary>
public class AntivirusIntegrationTests
{
    private static AntivirusClient? Client()
    {
        var folder = AntivirusClient.Locate(Environment.GetEnvironmentVariable("GESTIONCARP_ANTIVIRUS"));
        return folder is null ? null : new AntivirusClient(folder);
    }

    [Fact]
    public async Task ProbesAndScansWithTheRealProgram()
    {
        if (Client() is not { } client) return;
        var info = await client.ProbeAsync();
        Assert.NotNull(info);
        Assert.Equal("mi-antivirus", info!.Name);

        string dir = Directory.CreateTempSubdirectory("gc-av-").FullName;
        try
        {
            string clean = Path.Combine(dir, "canción ñandú.txt");
            string decoy = Path.Combine(dir, "señuelo.txt");
            string gone = Path.Combine(dir, "no-existe.txt");
            File.WriteAllText(clean, "nada raro");
            File.WriteAllText(decoy, "MI-ANTIVIRUS-PRUEBA-RAUDEL");

            var report = await client.ScanAsync(new[] { clean, decoy, gone }, quarantine: false);
            Assert.False(report.Failed, report.Error);
            Assert.Equal(ScanVerdict.Clean, report.Get(clean).Verdict);
            Assert.Equal(ScanVerdict.Missing, report.Get(gone).Verdict);
            if (report.Yara)
            {
                Assert.Equal(1, report.ExitCode);
                Assert.Equal(ScanVerdict.Detected, report.Get(decoy).Verdict);
                Assert.Contains(report.Get(decoy).Reasons, r => r.StartsWith("yara:", StringComparison.Ordinal));
            }
            Assert.True(File.Exists(decoy)); // sin --cuarentena no toca nada

            var rule = new WatchRule { Name = "t", Folder = dir, ScanWithAntivirus = true, AntivirusQuarantine = false, Organize = true, Template = "{tipo}" };
            var outcome = await WatchScan.ProcessAsync(rule, new[] { clean, decoy }, null, client, tracker: null);
            Assert.False(File.Exists(clean)); // organizado en su subcarpeta
            if (report.Yara)
            {
                Assert.True(File.Exists(decoy)); // detectado: se queda donde estaba
                Assert.Equal(1, outcome.Detected);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
