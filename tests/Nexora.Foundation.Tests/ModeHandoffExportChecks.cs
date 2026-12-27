using System.Reflection;
using System.Security.Cryptography;
using Nexora.Core;

internal static class ModeHandoffExportChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Existing Studio ModeProfile exporter produces exact Browser handoff fixture without changing preferences",Fixture),
        ("Exact Browser ModeProfile exporter is accepted by existing Studio file import and read-only preview",BrowserFixture)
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
        bool created=ModeProfileFiles.ExportNew(file,profile);
        bool refusedOverwrite=!ModeProfileFiles.ExportNew(file,profile);
        byte[] fileBytes=File.Exists(file)?File.ReadAllBytes(file):[];
        byte[] written=ModeProfileDocument.Write(profile)??[];
        bool roundtrip=ModeProfileFiles.Import(file)==profile;
        bool originalUnchanged=File.ReadAllBytes(settings.FilePath).SequenceEqual(original);
        if(!created||!refusedOverwrite||!fileBytes.SequenceEqual(fixture)||!fixture.SequenceEqual(written)||!roundtrip||!originalUnchanged)
            throw new InvalidOperationException($"Actual synthetic export: created={created}; refusedOverwrite={refusedOverwrite}; fileSha={Convert.ToHexString(SHA256.HashData(fileBytes))}; writerSha={Convert.ToHexString(SHA256.HashData(written))}; roundtrip={roundtrip}; preferencesUnchanged={originalUnchanged}.");
    }
    private static void BrowserFixture(string dir)
    {
        const string expected="04C4F16721820861ED0477BBF0CBA923E68D12136B6D1DA09657A5D669859B74";
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("Nexora.ModeHandoff.BrowserV51.json")
            ??throw new InvalidOperationException("Missing exact Browser exporter fixture.");
        using var data=new MemoryStream();resource.CopyTo(data);var fixture=data.ToArray();
        var profile=new ModeProfile{Name="NEXORA Browser",Theme="Light",Accent="#818CF8",ReduceMotion=true};
        if(Convert.ToHexString(SHA256.HashData(fixture))!=expected||ModeProfileDocument.Read(fixture)!=profile)
            throw new InvalidOperationException("Exact Browser export rejected by Studio document parser.");
        var settings=new SettingsStore(dir);var before=new Preferences{Theme="Dark",Accent="#112233"};settings.Save(before);
        var original=File.ReadAllBytes(settings.FilePath);
        string file=Path.Combine(dir,"browser-mode.json");
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.Write(fixture);
        var imported=ModeProfileFiles.Import(file);
        var preview=imported?.PreviewOn(before);
        if(imported!=profile||preview!=before with {Theme="Light",Accent="#818CF8",ReduceMotion=true}||
            !File.ReadAllBytes(settings.FilePath).SequenceEqual(original)||settings.Load().Value!=before||
            !File.ReadAllBytes(file).SequenceEqual(fixture))
            throw new InvalidOperationException("Browser handoff preview changed preferences or source.");
    }

}
