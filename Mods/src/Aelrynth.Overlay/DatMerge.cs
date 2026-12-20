using System.Runtime.CompilerServices;

namespace Aelrynth.Overlay;

/// <summary>
/// Layers a supplementary DAT over a retail one while the server opens it. Records in the supplement replace records
/// with the same id and add new ones; everything else keeps coming from the retail file, which is never written.
///
/// Done with Harmony so the server source is untouched: a postfix on the DatDatabase constructor (which runs before
/// the subclasses read their tables, so they see the merged result), a prefix on GetReaderForFile so merged records are
/// read from the supplement file, and a postfix on Iteration.
/// </summary>
internal static class DatMerge
{
    internal sealed class Info
    {
        public DatDatabase Supplement = null!;
        public readonly HashSet<uint> Ids = new();
        public int MaxIteration;
    }

    /// <summary>Which databases have a supplement merged in, and what it brought.</summary>
    internal static readonly ConditionalWeakTable<DatDatabase, Info> Merged = new();

    /// <summary>
    /// The raw BitFlags of each directory entry in a supplement. ACE reads and discards them, but the overlay endpoint
    /// needs them (bit 0 = stored compressed, high 16 bits = record version).
    /// </summary>
    internal static readonly ConditionalWeakTable<DatFile, StrongBox<uint>> Flags = new();

    [ThreadStatic] private static bool _opening;

    /// <summary>True while a supplement is being opened, so DatFile.Unpack records BitFlags and the constructor patch ignores it.</summary>
    internal static bool Opening => _opening;

    internal static void OnOpened(DatDatabase db, string filePath, bool keepOpen)
    {
        if (_opening)
            return;

        try
        {
            var directory = Mod.Settings.SupplementaryDatDirectory;
            if (string.IsNullOrWhiteSpace(directory))
                return;

            var supplementPath = Path.Combine(Settings.ResolveDirectory(directory), Path.GetFileName(filePath));

            if (!File.Exists(supplementPath)
                || string.Equals(Path.GetFullPath(supplementPath), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
                return;

            DatDatabase supplement;
            _opening = true;
            try
            {
                supplement = new DatDatabase(supplementPath, keepOpen);
            }
            catch (Exception ex)
            {
                ModManager.Log($"[{Mod.Name}] unable to open supplementary dat {supplementPath}, it will be ignored: {ex.Message}", ModManager.LogLevel.Error);
                return;
            }
            finally
            {
                _opening = false;
            }

            if (supplement.Header.DataSet != db.Header.DataSet)
            {
                ModManager.Log($"[{Mod.Name}] supplementary dat {supplementPath} is a {supplement.Header.DataSet} dat but {filePath} is a {db.Header.DataSet} dat, it will be ignored.",
                               ModManager.LogLevel.Error);
                return;
            }

            var info = new Info { Supplement = supplement };
            var added = 0;
            var replaced = 0;

            foreach (var entry in supplement.AllFiles)
            {
                // 0xFFFF0001 is the iteration list, 0xFFFF0002 and 0xFFFF0003 are Pyreal's tombstones and manifest. They describe the
                // supplement file itself, not the world, so they are never merged.
                if (entry.Key >= 0xFFFF0001 && entry.Key <= 0xFFFF0003)
                    continue;

                if (db.AllFiles.ContainsKey(entry.Key))
                    replaced++;
                else
                    added++;

                db.AllFiles[entry.Key] = entry.Value;
                db.FileCache.TryRemove(entry.Key, out _);
                info.Ids.Add(entry.Key);
                info.MaxIteration = Math.Max(info.MaxIteration, (int)entry.Value.Iteration);
            }

            Merged.Add(db, info);

            ModManager.Log($"[{Mod.Name}] merged supplementary dat {supplementPath}: {replaced} records replaced, {added} added, highest iteration {info.MaxIteration}");
        }
        catch (Exception ex)
        {
            ModManager.Log($"[{Mod.Name}] merging a supplementary dat for {filePath} failed: {ex}", ModManager.LogLevel.Error);
        }
    }
}

[HarmonyPatch]
internal static class DatMergePatches
{
    [HarmonyPostfix]
    [HarmonyPatch(typeof(DatDatabase), MethodType.Constructor, new[] { typeof(string), typeof(bool) })]
    public static void PostConstruct(DatDatabase __instance, string filePath, bool keepOpen) =>
        DatMerge.OnOpened(__instance, filePath, keepOpen);

    /// <summary>Records merged from a supplement are read from the supplement's own file, with its own block size.</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(DatDatabase), nameof(DatDatabase.GetReaderForFile))]
    public static bool PreGetReaderForFile(DatDatabase __instance, uint fileId, ref DatReader __result)
    {
        if (DatMerge.Merged.TryGetValue(__instance, out var info) && info.Ids.Contains(fileId))
        {
            __result = info.Supplement.GetReaderForFile(fileId);
            return false;
        }

        return true;
    }

    /// <summary>Unless Settings.SupplementChangesIterations, merged records do not raise the iteration reported to clients.</summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(DatDatabase), nameof(DatDatabase.Iteration), MethodType.Getter)]
    public static void PostIteration(DatDatabase __instance, ref int __result)
    {
        if (Mod.Settings.SupplementChangesIterations && DatMerge.Merged.TryGetValue(__instance, out var info))
            __result = Math.Max(__result, info.MaxIteration);
    }

    /// <summary>While a supplement is opened, peeks at each entry's BitFlags before ACE discards them.</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(DatFile), nameof(DatFile.Unpack))]
    public static void PreUnpack(DatFile __instance, BinaryReader reader)
    {
        if (!DatMerge.Opening)
            return;

        var stream = reader.BaseStream;
        var position = stream.Position;
        var flags = reader.ReadUInt32();
        stream.Position = position;
        DatMerge.Flags.AddOrUpdate(__instance, new StrongBox<uint>(flags));
    }

    /// <summary>Once the server has opened its DATs, start serving what was merged.</summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(DatManager), nameof(DatManager.Initialize))]
    public static void PostInitialize() => OverlayServer.Start();
}
