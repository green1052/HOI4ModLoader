using System.Reflection;
using HOI4ModLoader;

namespace Signatures.Tests;

public class SignatureTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>Every `[Signature]` / `[VTable]` const in this folder's assemblies (loader + every plugin), as "assembly|type|field".</summary>
    public static TheoryData<string> All()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            Type?[] types;
            try { types = Assembly.LoadFrom(file).GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; } // plugin classes reference types that only resolve in-game
            catch (BadImageFormatException) { continue; }
            foreach (var field in types.OfType<Type>().SelectMany(t => t.GetFields()))
                if (field.IsDefined(typeof(SignatureAttribute)) || field.IsDefined(typeof(VTableAttribute)))
                    data.Add($"{field.DeclaringType!.Assembly.GetName().Name}|{field.DeclaringType.FullName}|{field.Name}");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(All))]
    public void MatchesInstalledGame(string id)
    {
        var parts = id.Split('|');
        var field = Assembly.Load(parts[0]).GetType(parts[1])!.GetField(parts[2])!;
        var value = (string)field.GetRawConstantValue()!;
        if (field.GetCustomAttribute<SignatureAttribute>() is { } sig)
            Game.Value.FindAll(value, sig.Count, sig.Anchor); // throws with the match count on failure
        else
            Game.Value.VTable(value);
    }

    [Fact]
    public void FoundSignatures() => Assert.True(All().Count >= 10, $"only {All().Count} signatures discovered");

    /// <summary>Every [assembly: GuiPatch] in this folder's assemblies, as "assembly|index".</summary>
    public static TheoryData<string> GuiPatches()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            Assembly assembly;
            try { assembly = Assembly.LoadFrom(file); }
            catch (BadImageFormatException) { continue; }
            var count = assembly.GetCustomAttributes<GuiPatchAttribute>().Count();
            for (var i = 0; i < count; i++) data.Add($"{assembly.GetName().Name}|{i}");
        }
        return data;
    }

    /// <summary>The changed GUI files still build from the installed game's (the loader builds them at startup).</summary>
    [Theory]
    [MemberData(nameof(GuiPatches))]
    public void GuiPatchFitsInstalledGame(string id)
    {
        var parts = id.Split('|');
        var assembly = Assembly.Load(parts[0]);
        var patch = assembly.GetCustomAttributes<GuiPatchAttribute>().ElementAt(int.Parse(parts[1]));
        var vanilla = File.ReadAllText(Path.Combine(InstalledGame.Dir, patch.File));
        Assert.True(patch.Apply(vanilla, patch.ReadSnippet(assembly)) != null, $"{patch.File}: pattern not found");
    }

    /// <summary>The assemblies that declare a GUI patch, by name: the scan of the built DLLs must find every patch their attributes declare.</summary>
    [Fact]
    public void FoundGuiPatches() =>
        Assert.Equal(new[] { "HOI4ModLoader", "ArmySupport", "AutoConstruction" }.Sum(a => Assembly.Load(a).GetCustomAttributes<GuiPatchAttribute>().Count()),
            GuiPatches().Count);

    /// <summary>
    /// IsA follows the RTTI class hierarchy without building strings, as the multiplayer check polls it every 250 ms. A fake
    /// object: one whose vtable is the exe's own CNetworkServer one.
    /// </summary>
    [Fact]
    public unsafe void IsAFollowsTheHierarchyWithoutAllocating()
    {
        var image = Game.Value;
        nint server = image.VTable("CNetworkServer");
        var obj = (nint)(&server);
        Assert.True(image.IsA(obj, "CNetworkServer"));
        Assert.True(image.IsA(obj, "CServer"));
        Assert.False(image.IsA(obj, "CProxyServer"));

        var before = GC.GetAllocatedBytesForCurrentThread();
        image.IsA(obj, "CProxyServer");
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
