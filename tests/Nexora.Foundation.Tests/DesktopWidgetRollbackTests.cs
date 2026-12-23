using System.Text;
using System.Text.Json;
using Nexora.Core;

internal static class DesktopWidgetRollbackTests
{
    internal static void Verify(string root)
    {
        byte[] original = Encoding.UTF8.GetBytes("""
            [
                {"Display":"QA-2", "Kind":"clock", "Y":8, "Scale":80, "X":4, "Locked":true},
                {"Kind":"gpu", "Display":"QA-2", "X":70, "Y":8}
            ]
            """ + "\r\n");
        var cards = JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(original, DesktopWidgetLayout.Json)!;
        byte[] modern = JsonSerializer.SerializeToUtf8Bytes(
            new[] {cards[0] with { Panel=2, Font=1 },cards[1],cards[1] with { Slot=1, X=26 }});
        bool Legacy(byte[] bytes) => DesktopWidgetRollback.IsV19Readable(bytes);
        Check(Legacy(original) && !Legacy(modern) &&
            !Legacy("""[{"Kind":"clock","Display":"QA-2","X":0,"Y":0,"Slot":0}]"""u8.ToArray()) &&
            !Legacy("""[{"Kind":"clock","Display":"QA-2","X":0,"Y":0,"Font":0}]"""u8.ToArray()) &&
            !Legacy("""[{"Kind":"clock","Display":"QA-2","X":0,"Y":0,"Panel":0}]"""u8.ToArray()),
            "strict V19 real-format compatibility changed");

        string profile = Directory.CreateDirectory(Path.Combine(root,"legacy-profile")).FullName;
        string active = Path.Combine(profile,DesktopWidgetRollback.LayoutName);
        string backup = Path.Combine(profile,DesktopWidgetRollback.SnapshotName);
        string marker = Path.Combine(profile,"desktop-widgets-worker-v19.txt");
        byte[] markerPayload = "V20 test sentinel; not authorization"u8.ToArray();
        File.WriteAllBytes(active,original);
        File.WriteAllBytes(marker,markerPayload);
        DesktopWidgetRollback.PreserveBeforeWrite(profile,original,original);
        Check(!File.Exists(backup), "an Ordinary V19 edit created a legacy migration");
        var direct = DesktopWidgetRollback.ReadExportCopy(profile);
        Check(direct?.Source == DesktopWidgetRollback.CopySource.CurrentCompatible && direct.Bytes.SequenceEqual(original) &&
            !File.Exists(backup), "reading legacy snapshot modified the profile");
        Fails(() => DesktopWidgetRollback.PreserveBeforeWrite(profile,null,modern), "stale snapshot created an empty rollback copy");
        DesktopWidgetRollback.PreserveBeforeWrite(profile,original,modern);
        Check(File.ReadAllBytes(backup).SequenceEqual(original) && File.ReadAllBytes(active).SequenceEqual(original) &&
            File.ReadAllBytes(marker).SequenceEqual(markerPayload), "legacy bytes or opt-in changed during preservation");

        File.WriteAllBytes(active,modern);
        var frozen = DesktopWidgetRollback.ReadExportCopy(profile);
        Check(frozen?.Source == DesktopWidgetRollback.CopySource.FrozenRollback && frozen.Bytes.SequenceEqual(original) &&
            File.ReadAllBytes(active).SequenceEqual(modern), "export selected or stripped the modern bytes");
        string output = Path.Combine(root,"chosen-v19.json");
        DesktopWidgetRollback.ExportToNewFile(profile,output,frozen!);
        Check(File.ReadAllBytes(output).SequenceEqual(original) && File.ReadAllBytes(active).SequenceEqual(modern) &&
            File.ReadAllBytes(marker).SequenceEqual(markerPayload), "export changed the live profile");
        Fails(() => DesktopWidgetRollback.ExportToNewFile(profile,output,frozen!), "existing export overwritten");
        Fails(() => DesktopWidgetRollback.ExportToNewFile(profile,Path.Combine(profile,"new.json"),frozen!), "export into profile succeeded");

        byte[] differentCommon = """[{"Kind":"ram","Display":"QA-2","X":100,"Y":100}]"""u8.ToArray();
        File.WriteAllBytes(active,differentCommon);
        DesktopWidgetRollback.PreserveBeforeWrite(profile,differentCommon,modern);
        var latest = DesktopWidgetRollback.ReadExportCopy(profile);
        Check(latest?.Source == DesktopWidgetRollback.CopySource.CurrentCompatible && latest.Bytes.SequenceEqual(differentCommon) &&
            File.ReadAllBytes(backup).SequenceEqual(original), "lost either current common or frozen first compatible copy");

        File.WriteAllBytes(active,new byte[DesktopWidgetLayout.MaxBytes+1]);
        Check(DesktopWidgetRollback.ReadExportCopy(profile)?.Bytes.SequenceEqual(original)==true,
            "damaged current layout hid an intact snapshot");
        File.WriteAllBytes(active,original);
        File.WriteAllBytes(backup,"not JSON"u8.ToArray());
        Fails(() => DesktopWidgetRollback.PreserveBeforeWrite(profile,original,modern), "ineligible backup silently overwritten");

        string past = Directory.CreateDirectory(Path.Combine(root,"already-expanded")).FullName;
        File.WriteAllBytes(Path.Combine(past,DesktopWidgetRollback.LayoutName),modern);
        DesktopWidgetRollback.PreserveBeforeWrite(past,modern,modern);
        Check(DesktopWidgetRollback.ReadExportCopy(past) is null && Directory.EnumerateFiles(past).Count()==1,
            "an exact legacy layout was invented from extended cards");

        string unused = Directory.CreateDirectory(Path.Combine(root,"previously-unconfigured")).FullName;
        DesktopWidgetRollback.PreserveBeforeWrite(unused,null,modern);
        Check(File.ReadAllBytes(Path.Combine(unused,DesktopWidgetRollback.SnapshotName)).SequenceEqual("[]"u8.ToArray()) &&
            !File.Exists(Path.Combine(unused,DesktopWidgetRollback.LayoutName)), "empty baseline inadvertently created a live board");

        if (OperatingSystem.IsLinux())
        {
            string target = Path.Combine(root,"unchanged-target.json");
            File.WriteAllBytes(target,original);
            string redirected = Directory.CreateDirectory(Path.Combine(root,"redirected-backup")).FullName;
            File.CreateSymbolicLink(Path.Combine(redirected,DesktopWidgetRollback.SnapshotName),target);
            Fails(() => DesktopWidgetRollback.PreserveBeforeWrite(redirected,original,modern), "redirected baseline read for migration");
            Check(File.ReadAllBytes(target).SequenceEqual(original), "redirected target mutated");
        }
    }

    private static void Check(bool yes,string message)
    {
        if (!yes) throw new InvalidOperationException(message);
    }

    private static void Fails(Action action,string message)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }
}
