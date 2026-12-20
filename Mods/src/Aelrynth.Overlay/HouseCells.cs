using ACE.Server.Entity;

namespace Aelrynth.Overlay;

/// <summary>
/// House tables for the mansion outside Holtburg (landblock 0xAAB2, house 10002) and its basement (0x5500).
/// The tables are plain static dictionaries in ACE, so adding entries at start-up needs no patch.
/// </summary>
internal static class HouseCells
{
    public static void Apply()
    {
        try
        {
            var cells = new (uint Cell, uint Mansion)[]
            {
                (0xAAB2001E, 0x7AAB2042),
                (0xAAB2001F, 0x7AAB2041),
                (0xAAB20026, 0x7AAB2043),
                (0xAAB20027, 0x7AAB2044),
            };

            var roots = new (uint Cell, uint Root)[]
            {
                (0x7AAB2041, 0x7AAB2041),
                (0x7AAB2042, 0x7AAB2041),
                (0x7AAB2043, 0x7AAB2041),
                (0x7AAB2044, 0x7AAB2041),
                (0x7550001A, 0x7AAB2041),
            };

            foreach (var (cell, mansion) in cells)
                HouseCell.HouseCells[cell] = mansion;

            foreach (var (cell, root) in roots)
                HouseCell.RootGuids[cell] = root;
        }
        catch (Exception ex)
        {
            ModManager.Log($"[{Mod.Name}] could not add the mansion house cells: {ex.Message}", ModManager.LogLevel.Error);
        }
    }
}
