using System.Reflection;
using System.Security.Cryptography;
using Nexora.Core;

internal static class ModeHandoffExportChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Existing Studio ModeProfile exporter produces exact Browser handoff fixture without changing preferences",Fixture)
    ];
    private static void Fixture(string dir)
    {
        const string expected="93A1F91581645AF28A1F7C011809FFA7E59C3E616D0D39556D9405469F823346";
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("Nexora.ModeHandoff.V47.json")
            ??throw new InvalidOperationException("Missing exact fixture.");
        using var data=new MemoryStream();resource.CopyTo(data);var fixture=data.ToArray();
        if(Convert.ToHexString(SHA256.HashData(fixture))!=expected)throw new InvalidOperationException("Fixture digest changed.");
        var profile=new ModeProfile{Name="Синтетический V47",Theme="Light",Accent="#9D87FF",ReduceMotion=true};
        var settings=new SettingsStore(dir);settings.Save(new Preferences{Theme="Dark",Accent="#112233"});
        var original=File.ReadAllBytes(settings.FilePath);
        string file=Path.Combine(dir,"mode.json");
        if(!ModeProfileFiles.ExportNew(file,profile)||ModeProfileFiles.ExportNew(file,profile)||
            !File.ReadAllBytes(file).SequenceEqual(fixture)||!fixture.SequenceEqual(ModeProfileDocument.Write(profile)!)||
            ModeProfileFiles.Import(file)!=profile||!File.ReadAllBytes(settings.FilePath).SequenceEqual(original))
            throw new InvalidOperationException("Actual current export, strict roundtrip or original profile differs.");
    }
}
