using GestionCarp.Core.Backup;

namespace GestionCarp.Core.Tests;

public class BackupTests
{
    [Fact]
    public void PlansCopiesUpdatesAndKeepsDeletedFilesAside()
    {
        using var src = new TempFolder();
        using var disk = new TempFolder();
        src.File("Fotos/a.jpg", "AAAA");
        src.File("Fotos/b.jpg", "BBBB");
        src.File("Thumbs.db", "basura");
        string target = disk.Combine("Copias/Mis cosas");

        var first = BackupEngine.Plan(src.Path, target, "Thumbs.db", mirrorDeletes: true);
        Assert.Equal(2, first.Count(BackupActionKind.Copy));                 // Thumbs.db excluido
        var r1 = BackupEngine.Execute(first, src.Path, target, new DateTime(2026, 1, 1, 10, 0, 0));
        Assert.Equal(2, r1.Copied);
        Assert.Equal("AAAA", File.ReadAllText(Path.Combine(target, "Fotos", "a.jpg")));
        Assert.True(BackupEngine.Plan(src.Path, target, "Thumbs.db", true).IsEmpty);  // ya está todo

        File.WriteAllText(src.Combine("Fotos/a.jpg"), "AAAA-editada");
        File.Delete(src.Combine("Fotos/b.jpg"));
        src.File("Docs/c.txt", "C");
        var second = BackupEngine.Plan(src.Path, target, "Thumbs.db", true);
        Assert.Equal(1, second.Count(BackupActionKind.Copy));
        Assert.Equal(1, second.Count(BackupActionKind.Update));
        Assert.Equal(1, second.Count(BackupActionKind.Archive));
        var r2 = BackupEngine.Execute(second, src.Path, target, new DateTime(2026, 2, 1, 9, 30, 0));
        Assert.Empty(r2.Failed);

        string archive = Path.Combine(target, BackupEngine.ArchiveFolder, "2026-02-01 09.30");
        Assert.Equal("AAAA-editada", File.ReadAllText(Path.Combine(target, "Fotos", "a.jpg")));
        Assert.Equal("AAAA", File.ReadAllText(Path.Combine(archive, "Fotos", "a.jpg")));     // versión anterior guardada
        Assert.Equal("BBBB", File.ReadAllText(Path.Combine(archive, "Fotos", "b.jpg")));     // lo borrado, apartado
        Assert.False(File.Exists(Path.Combine(target, "Fotos", "b.jpg")));
        var third = BackupEngine.Plan(src.Path, target, "Thumbs.db", true);
        Assert.True(third.IsEmpty, string.Join(", ", third.Actions));        // la carpeta de borrados no cuenta

        // Sin «reflejar borrados», lo que ya no está en el origen se queda en el disco.
        File.Delete(src.Combine("Docs/c.txt"));
        Assert.True(BackupEngine.Plan(src.Path, target, "Thumbs.db", mirrorDeletes: false).IsEmpty);
    }

    [Fact]
    public void FindsTheDiskByLabelAndSizeWhateverTheLetter()
    {
        var job = new BackupJob { TargetLabel = "Copias", TargetDiskSize = 1000, TargetFolder = Path.Combine("Backup", "Fotos") };
        var drives = new[] { ("C:" + Path.DirectorySeparatorChar, "Windows", 5000L), ("F:" + Path.DirectorySeparatorChar, "COPIAS", 1000L) };
        Assert.Equal(Path.Combine("F:" + Path.DirectorySeparatorChar, "Backup", "Fotos"), BackupEngine.ResolveTarget(job, drives));
        Assert.Null(BackupEngine.ResolveTarget(job, new[] { ("G:" + Path.DirectorySeparatorChar, "Copias", 2000L) }));  // otro disco con el mismo nombre
    }
}
