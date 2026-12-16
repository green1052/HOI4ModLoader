using HOI4ModLoader;

namespace ArmySupport;

/// <summary>Byte patterns (reverse engineered against HOI4 1.19.3), checked by tests\Signatures.Tests.</summary>
public static partial class Signatures
{
    /// <summary>Sets an air wing's aggressiveness (the wing panel's dropdown). No country field.</summary>
    [VTable] public const string AggressivenessCommand = "CStratAirChangeAggressivnessCommand";

    /// <summary>Sets when an air wing flies its missions: by day, by night or both. No country field.</summary>
    [VTable] public const string DayNightCommand = "CStratAirDayNightCommand";
}

/// <summary>
/// Wing settings: an air wing the player puts on a mission gets the chosen aggressiveness and flying hours, by the game's
/// own commands, so multiplayer works. Wings on a mission when a game loads are left as they are, and so is a value picked
/// by hand while the wing keeps its mission; a wing put on a mission again gets the values again.
/// </summary>
public unsafe partial class ArmySupport
{
    // Layouts for HOI4 1.20.2.0. Both commands: the wing's reference, then the value, as the game's constructors set them.
    private const int SettingSize = 0x38, WingOfSetting = 0x28, ValueOfSetting = 0x30;
    private const int DayNightOfWing = 0xA8, AggressivenessOfWing = 0xAC; // CAirWing: a byte, an int
    private const int NoRetreat = 1, Off = 0; // the choices' numbers: off, then the game's values from 0
    private static readonly string[] AggressivenessNames = ["Off", "No retreat", "Normal operations", "Low intensity"];
    private static readonly string[] DayNightNames = ["Off", "Day", "Night", "Day and night"];
    private HashSet<nint> _deployed = [];
    private int _aggressiveness, _dayNight, _deployedWorld = -1;

    /// <summary>Binds a choice of off and the game's values of a wing setting: its value, or -1 when off.</summary>
    private int WingSetting(string key, string[] names, int defaultChoice, string description)
    {
        string[] choices = [.. names.Select((name, i) => Loc.Get($"com.green1052.armysupport.{key}{i}", name))];
        Config.Choices("Air", key, () => choices);
        var picked = Config.Bind("Air", key, choices[defaultChoice], description);
        var choice = Array.FindIndex(choices, c => c.Equals(picked, StringComparison.OrdinalIgnoreCase));
        if (choice < 0) choice = Math.Max(0, Array.FindIndex(names, n => n.Equals(picked, StringComparison.OrdinalIgnoreCase))); // another language's pick
        return choice - 1;
    }

    /// <summary>The choices to pick from, in the game's language.</summary>
    private static string[] WingChoices(string key, string[] names) =>
        [.. names.Select((name, i) => Loc.Get($"com.green1052.armysupport.{key}{i}", name))];

    private void LoadWingSettings(int aggressiveness, int dayNight)
    {
        (_aggressiveness, _dayNight) = (aggressiveness, dayNight);
        _ = Sig.VTable(Signatures.AggressivenessCommand) + Sig.VTable(Signatures.DayNightCommand) + Sig.FindAll(Game.StrategicAirSig, 2)[0];
        MainThread.Every(TimeSpan.FromSeconds(1), AutoWingSettings);
    }

    /// <summary>Every second: the player's wings put on a mission since the last look get the values, unless they have them.</summary>
    private void AutoWingSettings()
    {
        var tag = Game.HasStarted ? Game.ControlledTag : 0;
        var air = tag == 0 ? 0 : Game.StrategicAir(tag);
        if (air == 0) return;
        var wings = new List<nint>();
        foreach (var pool in Native.PdxArray(air + PoolsOfAir))
            foreach (var wing in Native.PdxArray(pool + WingsOfPool))
                if (*(uint*)(wing + MissionMask) is not (0 or Exercise)) wings.Add(wing);
        if (_deployedWorld != Game.Generation) // another game: its wings on a mission were deployed before we looked
        {
            (_deployedWorld, _deployed) = (Game.Generation, [.. wings]);
            return;
        }
        var (set, hours) = (0, 0);
        foreach (var wing in wings)
            if (_deployed.Add(wing))
            {
                if (_aggressiveness >= 0 && *(int*)(wing + AggressivenessOfWing) != _aggressiveness
                    && PostWingSetting(Signatures.AggressivenessCommand, wing, _aggressiveness)) set++;
                if (_dayNight >= 0 && *(byte*)(wing + DayNightOfWing) != _dayNight
                    && PostWingSetting(Signatures.DayNightCommand, wing, _dayNight)) hours++;
            }
        _deployed = [.. wings]; // a wing off its mission is forgotten: back on one, it gets the values again
        if (set > 0) Log.Info($"aggressiveness set to {WingChoices("AutoAggressiveness", AggressivenessNames)[_aggressiveness + 1]} on {set} air wing(s) put on a mission");
        if (hours > 0) Log.Info($"flying hours set to {WingChoices("AutoDayNight", DayNightNames)[_dayNight + 1]} on {hours} air wing(s) put on a mission");
    }

    private static bool PostWingSetting(string command, nint wing, int value)
    {
        var cmd = Commands.New(command, SettingSize, 0, 0);
        *(long*)(cmd + 0x14) = 0xFFFFL << 32; // their constructors' base fields: 0FFFFh at +18h, 0 at +14h
        *(long*)(cmd + WingOfSetting) = *(long*)(wing + WingRef);
        *(int*)(cmd + ValueOfSetting) = value;
        return Commands.TryPost(cmd);
    }
}
