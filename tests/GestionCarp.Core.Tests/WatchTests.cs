using GestionCarp.Core.Organize;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Rename.Rules;
using GestionCarp.Core.Watch;

namespace GestionCarp.Core.Tests;

public class WatchTests
{
    [Fact]
    public void RuleAcceptsOnlyMatchingFinishedFiles()
    {
        var rule = new WatchRule { Folder = Path.Combine(Path.GetTempPath(), "Descargas"), Patterns = "*.jpg; *.mkv" };
        string F(string name) => Path.Combine(rule.Folder, name);
        Assert.True(rule.Accepts(F("foto.JPG")));
        Assert.False(rule.Accepts(F("documento.pdf")));                 // no cumple el filtro
        Assert.False(rule.Accepts(F("peli.mkv.crdownload")));           // descarga a medias
        Assert.False(rule.Accepts(F("peli.mkv.part")));
        Assert.False(rule.Accepts(F("~$borrador.jpg")));
        Assert.False(rule.Accepts(Path.Combine(rule.Folder, "sub", "foto.jpg"))); // subcarpeta sin activar
        rule.IncludeSubfolders = true;
        Assert.True(rule.Accepts(Path.Combine(rule.Folder, "sub", "foto.jpg")));
        Assert.False(rule.Accepts(Path.Combine(rule.Folder + "2", "foto.jpg"))); // carpeta parecida, no la misma
    }

    [Fact]
    public void TrackerWaitsUntilTheFileIsQuiet()
    {
        var tracker = new ArrivalTracker();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        var quiet = TimeSpan.FromSeconds(10);
        long size = 100;
        bool busy = false;
        long? Probe(string _) => size;

        tracker.Touch("a.mkv", t0);
        Assert.Empty(tracker.TakeReady(t0.AddSeconds(1), quiet, Probe, _ => busy));   // primera medida
        size = 500;                                                                    // sigue creciendo
        Assert.Empty(tracker.TakeReady(t0.AddSeconds(12), quiet, Probe, _ => busy));
        Assert.Empty(tracker.TakeReady(t0.AddSeconds(20), quiet, Probe, _ => busy));  // quieto solo 8 s
        busy = true;
        Assert.Empty(tracker.TakeReady(t0.AddSeconds(23), quiet, Probe, _ => busy));  // abierto por otro programa
        busy = false;
        Assert.Empty(tracker.TakeReady(t0.AddSeconds(30), quiet, Probe, _ => busy));
        Assert.Equal(new[] { "a.mkv" }, tracker.TakeReady(t0.AddSeconds(34), quiet, Probe, _ => busy));
        Assert.Equal(0, tracker.PendingCount);

        // Lo que produce la propia vigilancia se ignora un rato; lo que desaparece se olvida.
        tracker.Suppress("b.mkv", t0.AddMinutes(1));
        tracker.Touch("b.mkv", t0.AddSeconds(40));
        tracker.Touch("c.mkv", t0.AddSeconds(40));
        Assert.Equal(1, tracker.PendingCount);
        Assert.Empty(tracker.TakeReady(t0.AddSeconds(41), quiet, _ => null, _ => false));
        Assert.Equal(0, tracker.PendingCount);
    }

    [Fact]
    public void ProcessRenamesThenOrganizes()
    {
        using var t = new TempFolder();
        var photo = t.File("Descargas/foto.jpg");
        var video = t.File("Descargas/video.mkv");
        t.File("Descargas/JPG/FOTO.jpg");                                // ya hay una igual en el destino
        var rule = new WatchRule
        {
            Name = "Descargas",
            Folder = t.Combine("Descargas"),
            RenamePreset = "Mayúsculas",
            Organize = true,
            Template = "{ext}",
        };
        var rules = new List<RenameRule> { new CaseRule { Mode = CaseMode.Upper } };

        var outcome = WatchProcessor.Process(rule, new[] { photo, video }, rules, DateTime.Now);

        Assert.Equal(2, outcome.Processed);
        Assert.True(File.Exists(t.Combine("Descargas/MKV/VIDEO.mkv")));
        Assert.True(File.Exists(t.Combine("Descargas/JPG/FOTO (2).jpg")));      // numerada, sin sobrescribir
        Assert.Contains(outcome.Outputs, o => o.EndsWith("VIDEO.mkv"));
        var batch = Assert.Single(outcome.Results).Batch!;                // renombrar + mover = un solo lote
        Assert.Contains(batch.Operations, o => o.SourcePath == video && o.TargetPath.EndsWith(Path.Combine("MKV", "VIDEO.mkv")));
        Assert.All(outcome.Log, l => Assert.False(l.IsError));

        // Deshacer deja todo como estaba.
        Assert.True(RenameExecutor.Undo(batch).Success);
        Assert.True(File.Exists(photo));
        Assert.True(File.Exists(video));
    }

    [Fact]
    public void MissingPresetIsReportedButOrganizingStillWorks()
    {
        using var t = new TempFolder();
        var file = t.File("In/a.txt");
        var rule = new WatchRule { Name = "R", Folder = t.Combine("In"), RenamePreset = "No existe", Template = "{tipo}", Destination = t.Combine("Out") };
        var outcome = WatchProcessor.Process(rule, new[] { file }, null, DateTime.Now);
        Assert.Contains(outcome.Log, l => l.IsError);
        Assert.False(File.Exists(file));
        Assert.Single(Directory.GetFiles(t.Combine("Out"), "a.txt", SearchOption.AllDirectories));
        Assert.Empty(WatchProcessor.ExistingFiles(new WatchRule { Folder = t.Combine("In") }));
        t.File("In/b.txt");
        t.File("In/c.part");
        Assert.Single(WatchProcessor.ExistingFiles(new WatchRule { Folder = t.Combine("In") }));
    }
}
