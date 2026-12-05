using GestionCarp.Core.Localization;
using GestionCarp.Core.Organize;
using GestionCarp.Core.Rename;

namespace GestionCarp.Core.Watch;

/// <summary>Lo que hizo la vigilancia con un archivo (para el registro de actividad).</summary>
public sealed record WatchLogEntry(DateTime Time, string Rule, string File, string Result, bool IsError);

public sealed class WatchOutcome
{
    public List<WatchLogEntry> Log { get; } = new();

    /// <summary>Lotes ejecutados (para poder deshacerlos).</summary>
    public List<RenameResult> Results { get; } = new();

    /// <summary>Rutas finales de los archivos procesados (para no volver a procesarlos).</summary>
    public List<string> Outputs { get; } = new();

    public int Processed { get; set; }

    /// <summary>Archivos que el antivirus detectó (no se han tocado).</summary>
    public int Detected { get; set; }
}

/// <summary>Aplica una regla de vigilancia a unos archivos: primero el renombrado y después el organizado.</summary>
public static class WatchProcessor
{
    /// <param name="presetRules">Reglas del preset de renombrado (null si la regla no renombra o el preset no existe).</param>
    public static WatchOutcome Process(WatchRule rule, IReadOnlyList<string> files, IReadOnlyList<RenameRule>? presetRules, DateTime now)
    {
        var outcome = new WatchOutcome();
        var current = files.Where(File.Exists).ToList();
        if (current.Count == 0) return outcome;
        var renamedFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1. Renombrar con el preset.
        if (rule.RenamePreset.Trim().Length > 0)
        {
            if (presetRules is null || presetRules.Count == 0)
            {
                outcome.Log.Add(new WatchLogEntry(now, rule.Name, "", L.F("watch_preset_missing", rule.RenamePreset), true));
            }
            else
            {
                var rows = RenamePlanner.Plan(current.Select(f => new RenameItem(f, false)).ToList(), presetRules);
                foreach (var row in rows.Where(r => r.Status == RenameStatus.Error))
                    outcome.Log.Add(new WatchLogEntry(now, rule.Name, Path.GetFileName(row.SourcePath), row.Message ?? L.T("err_unknown"), true));
                var operations = RenamePlanner.ToOperations(rows);
                if (operations.Count > 0)
                {
                    var result = RenameExecutor.Execute(operations, L.F("watch_batch_rename", rule.Name));
                    if (result.Success)
                    {
                        outcome.Results.Add(result);
                        foreach (var op in result.Executed)
                        {
                            renamedFrom[op.TargetPath] = op.SourcePath;
                            int i = current.FindIndex(f => string.Equals(f, op.SourcePath, StringComparison.OrdinalIgnoreCase));
                            if (i >= 0) current[i] = op.TargetPath;
                            else current.Add(op.TargetPath); // subtítulo acompañante
                            outcome.Outputs.Add(op.TargetPath);
                        }
                    }
                    else
                    {
                        outcome.Log.Add(new WatchLogEntry(now, rule.Name, "", result.Error ?? L.T("err_unknown"), true));
                    }
                }
            }
        }

        // 2. Organizar en carpetas.
        var organized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (rule.Organize)
        {
            var options = new OrganizeOptions
            {
                Destination = rule.EffectiveDestination,
                Template = rule.Template,
                Action = rule.OrganizeAction,
            };
            var plan = Organizer.Plan(current, options);
            foreach (var item in plan.Where(p => p.Status is OrganizeStatus.Error or OrganizeStatus.Skipped))
                outcome.Log.Add(new WatchLogEntry(now, rule.Name, Path.GetFileName(item.Source), item.Message ?? L.T("err_unknown"), true));
            if (plan.Any(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed))
            {
                var result = Organizer.Execute(plan, rule.OrganizeAction, rule.Folder, removeEmptyFolders: false, L.F("watch_batch_organize", rule.Name));
                if (result.Success)
                {
                    outcome.Results.Add(result);
                    foreach (var item in plan.Where(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed))
                    {
                        organized[item.Source] = item.Target;
                        outcome.Outputs.Add(item.Target);
                    }
                }
                else
                {
                    outcome.Log.Add(new WatchLogEntry(now, rule.Name, "", result.Error ?? L.T("err_unknown"), true));
                }
            }
        }

        // Renombrar + mover se junta en un solo lote («a.jpg» → «JPG/A.jpg»), para deshacerlo de una vez.
        if (outcome.Results.Count == 2 && rule.OrganizeAction == OrganizeAction.Move && renamedFrom.Count > 0)
        {
            var renameBatch = outcome.Results[0].Batch!;
            var moveBatch = outcome.Results[1].Batch!;
            var moved = new HashSet<string>(moveBatch.Operations.Select(o => o.SourcePath), StringComparer.OrdinalIgnoreCase);
            var operations = moveBatch.Operations
                .Select(o => renamedFrom.TryGetValue(o.SourcePath, out var first) ? o with { SourcePath = first } : o)
                .Concat(renameBatch.Operations.Where(o => !moved.Contains(o.TargetPath)))
                .ToList();
            var merged = new RenameBatch
            {
                Description = L.F("watch_batch_both", rule.Name),
                Timestamp = moveBatch.Timestamp,
                Operations = operations,
                CreatedPaths = moveBatch.CreatedPaths,
                RemovedFolders = moveBatch.RemovedFolders,
            };
            outcome.Results.Clear();
            outcome.Results.Add(new RenameResult { Success = true, Batch = merged });
        }

        // 3. Una línea por archivo con lo que se hizo.
        foreach (var file in current)
        {
            string original = renamedFrom.GetValueOrDefault(file, file);
            var parts = new List<string>();
            if (!string.Equals(original, file, StringComparison.OrdinalIgnoreCase)) parts.Add(L.F("watch_did_rename", Path.GetFileName(file)));
            if (organized.TryGetValue(file, out var target))
            {
                string folder = Path.GetRelativePath(rule.EffectiveDestination, Path.GetDirectoryName(target)!);
                parts.Add(L.F(rule.OrganizeAction == OrganizeAction.Copy ? "watch_did_copy" : "watch_did_move", folder));
                if (!string.Equals(Path.GetFileName(target), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))
                    parts.Add(L.F("watch_did_number", Path.GetFileName(target)));
            }
            if (parts.Count == 0) continue;
            outcome.Processed++;
            outcome.Log.Add(new WatchLogEntry(now, rule.Name, Path.GetFileName(original), string.Join(" · ", parts), false));
        }
        return outcome;
    }

    /// <summary>Los archivos que ya hay en la carpeta (para «Procesar ahora»).</summary>
    public static List<string> ExistingFiles(WatchRule rule)
    {
        if (!Directory.Exists(rule.Folder)) return new List<string>();
        try
        {
            return Directory.EnumerateFiles(rule.Folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = rule.IncludeSubfolders,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            }).Where(rule.Accepts).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new List<string>();
        }
    }
}
