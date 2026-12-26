using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Called exclusively from VerifyAppearanceSequenceHosted after its owned
    // Windows fixture and original sequence editor checks succeeded.
    private void VerifyAppearanceSequenceCatalogHosted(string fixtureRoot, Func<bool> guard, byte[] originalSettings)
    {
        void Require(bool ok, string step)
        {
            if (!guard() || !ok) throw new InvalidOperationException("Appearance catalog hosted QA: " + step);
        }
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string path = Path.Combine(fixtureRoot, AppearanceSequenceCatalog.FileName);
        var disk = new AppearanceSequenceCatalog(new SettingsStore(fixtureRoot));
        Require(CanEditSequence && !File.Exists(path) && !desktopAllowed, "owns an unused catalog");
        SequenceCatalogPanel.IsExpanded = true;
        SequenceCatalogPanel.BringIntoView(); UpdateLayout();
        Require(!SequenceCatalogSave.IsEnabled && SequenceCatalogRefresh.IsEnabled &&
            sequenceCatalogSnapshot?.Entries.Count == 0 && !File.Exists(path), "empty catalog read is nonmutating");

        // Exercise the real Studio controls, not a second catalog UI.
        SequenceName.Text = "Каталог Альфа";
        SequenceKind.SelectedIndex = 1; SequenceValue.SelectedIndex = 0; Click(SequenceAdd);
        SequenceKind.SelectedIndex = 2; SequenceAccent.Text = "#4488AA"; Click(SequenceAdd);
        Click(SequenceCatalogSave);
        var first = disk.Load()!.Entries.Single();
        Require(first.Sequence.Name == "Каталог Альфа" && first.Sequence.Steps.Count == 2 &&
            SelectedCatalogChoice?.Id == first.Id && !SequenceApply.IsEnabled, "save-new");
        byte[] firstBytes = File.ReadAllBytes(path);
        SequenceName.Text = "каталог альфа"; Click(SequenceCatalogSave);
        Require(File.ReadAllBytes(path).SequenceEqual(firstBytes) &&
            SequenceCatalogStatus.Text == TranslateStudio("Это название уже занято. Выбери другое."), "duplicate name");
        Click(SequenceNew); SequenceName.Text = "Каталог Бета";
        SequenceKind.SelectedIndex = 3; SequenceValue.SelectedIndex = 0; Click(SequenceAdd);
        Click(SequenceCatalogSave);
        var beta = disk.Load()!.Entries.Single(x => x.Id != first.Id);
        Require(disk.Load()!.Entries.Count == 2 && beta.Sequence.Name == "Каталог Бета", "second record persisted");

        void Pick(Guid id) => SequenceCatalogList.SelectedItem = SequenceCatalogList.Items.OfType<CatalogChoice>().Single(x=>x.Id==id);
        Pick(first.Id);
        sequenceHostedConsent = _ => false;
        Click(SequenceCatalogOpen);
        Require(SequenceName.Text == beta.Sequence.Name, "declined draft replacement");
        sequenceHostedConsent = _ => true;
        Click(SequenceCatalogOpen);
        Require(SequenceName.Text == first.Sequence.Name && DraftSequence()!.Export().SequenceEqual(first.Sequence.Export()) &&
            !SequenceApply.IsEnabled, "open as draft, no apply");
        Click(SequencePreview);
        Require(SequenceApply.IsEnabled, "shared typed preview");
        Pick(beta.Id); Click(SequenceCatalogOpen);
        Require(!SequenceApply.IsEnabled && SequenceName.Text == beta.Sequence.Name, "load invalidates earlier preview");

        Pick(first.Id); SequenceCatalogRenameName.Text = "Каталог Утро"; Click(SequenceCatalogRename);
        var renamed=disk.Load()!.Entries.Single(x=>x.Id==first.Id);
        Require(renamed.Sequence.Name=="Каталог Утро" && SequenceName.Text==beta.Sequence.Name &&
            renamed.Sequence.Steps.Select(s=>(s.Kind,s.Value)).SequenceEqual(first.Sequence.Steps.Select(s=>(s.Kind,s.Value))), "stable ID rename");
        byte[] renamedBytes=File.ReadAllBytes(path);
        SequenceCatalogRenameName.Text=beta.Sequence.Name; Click(SequenceCatalogRename);
        Require(File.ReadAllBytes(path).SequenceEqual(renamedBytes), "rename collision");

        var external=disk.SaveNew(disk.Load()!,AppearanceSequence.Create("Каталог Гамма",[AppearanceStep.Parse("motion","normal")])!);
        Require(external.Outcome==CatalogOutcome.Saved, "independent synthetic change");
        byte[] externalBytes=File.ReadAllBytes(path);
        Pick(first.Id);
        Click(SequenceCatalogRemove); // stale snapshot despite explicit owner receipt
        Require(File.ReadAllBytes(path).SequenceEqual(externalBytes) &&
            SequenceCatalogStatus.Text==TranslateStudio("Каталог изменился. Операция не выполнена; проверь список.") &&
            disk.Load()!.Entries.Count==3, "stale delete rejected");
        Pick(first.Id);
        sequenceHostedConsent = _ => false; Click(SequenceCatalogRemove);
        Require(File.ReadAllBytes(path).SequenceEqual(externalBytes), "declined catalog remove");
        sequenceHostedConsent = _ => true; Click(SequenceCatalogRemove);
        Require(disk.Load()!.Entries.Count==2 && disk.Load()!.Entries.All(e=>e.Id!=first.Id) &&
            SequenceName.Text==beta.Sequence.Name, "confirmed remove only selected entry");

        Click(SequenceCatalogRefresh);
        Require(sequenceCatalogSnapshot?.Entries.Count==2 && SequenceCatalogList.Items.Count==2, "fresh disk read into UI");
        Pick(beta.Id); Click(SequenceCatalogOpen);
        Click(SequencePreview);
        byte[] saved=File.ReadAllBytes(path);
        bool originalGaming=gaming;
        try
        {
            gaming=true; RefreshSequenceAvailability();
            Require(!SequenceCard.IsEnabled && !SequenceCatalogRemove.IsEnabled && !SequenceCatalogSave.IsEnabled && !SequenceApply.IsEnabled, "gaming gate");
            Click(SequenceCatalogRemove); Click(SequenceCatalogSave); Click(SequenceApply);
            Require(File.ReadAllBytes(path).SequenceEqual(saved) && File.ReadAllBytes(store.FilePath).SequenceEqual(originalSettings),
                "forged clicks during gaming did not mutate");
        }
        finally { gaming=originalGaming; RefreshSequenceAvailability(); }
        Require(SequenceCard.IsEnabled && !SequenceApply.IsEnabled, "stale preview not restored after gaming");

        // Real shared registration removal, bounded injected failure between
        // subscriptions, and real normal re-registration; no OS locking/sleep.
        Require(desktopNotificationsActive, "shared registration initially available");
        Click(SequencePreview);
        Require(SequenceApply.IsEnabled, "preview before loss of notifications");
        try
        {
            RemoveDesktopNotifications();
            Require(!desktopNotificationsActive && !SequenceCard.IsEnabled && !SequenceApply.IsEnabled && !SequenceCatalogSave.IsEnabled,
                "removed shared registration revokes offers");
            RegisterWallpaperSessionNotifications(() => throw new InvalidOperationException("synthetic catalog notification registration failure"));
            Require(!desktopNotificationsActive && !SequenceCard.IsEnabled && !SequenceCatalogOpen.IsEnabled &&
                !SequenceCatalogRename.IsEnabled && !SequenceCatalogRemove.IsEnabled, "failed registration blocks catalog");
            Click(SequenceCatalogSave); Click(SequenceCatalogOpen); Click(SequenceCatalogRename); Click(SequenceCatalogRemove); Click(SequenceApply);
            Require(File.ReadAllBytes(path).SequenceEqual(saved) && File.ReadAllBytes(store.FilePath).SequenceEqual(originalSettings),
                "forged clicks without notifications did not mutate");
        }
        finally { RegisterWallpaperSessionNotifications(); }
        Require(desktopNotificationsActive && SequenceCard.IsEnabled && SequenceCatalogRefresh.IsEnabled && !SequenceApply.IsEnabled,
            "actual registration restores access, not preview");

        // Synthetic stranded backup simulates absent live catalog after a
        // partial publication. UI must report recovery, not an empty catalog.
        string backup=Path.Combine(fixtureRoot,AppearanceSequenceCatalog.BackupName);
        File.Move(path,backup);
        Click(SequenceCatalogRefresh);
        Require(sequenceCatalogSnapshot is null && !SequenceCatalogSave.IsEnabled &&
            SequenceCatalogStatus.Text==TranslateStudio(CatalogRecoveryRequired), "stranded backup recovery status");
        Click(SequenceCatalogSave); Click(SequenceCatalogRemove); Click(SequenceCatalogOpen);
        Require(!File.Exists(path) && File.ReadAllBytes(backup).SequenceEqual(saved), "stranded backup preserved");
        File.Move(backup,path); // test-owned restoration only
        Click(SequenceCatalogRefresh);
        Require(sequenceCatalogSnapshot?.Entries.Count==2, "synthetic catalog reopened after fixture restoration");

        // Simulate only this synthetic catalog being externally damaged.
        File.WriteAllText(path,"{");
        Click(SequenceCatalogRefresh);
        Require(sequenceCatalogSnapshot is null && !SequenceCatalogSave.IsEnabled && !SequenceCatalogOpen.IsEnabled &&
            SequenceCatalogRefresh.IsEnabled, "corrupt file blocked");
        Click(SequenceCatalogSave); Click(SequenceCatalogRemove);
        Require(File.ReadAllText(path)=="{", "corrupt file was overwritten");
        File.WriteAllBytes(path,saved); // test-owned restoration, not product auto-recovery
        Click(SequenceCatalogRefresh);
        Pick(beta.Id); Click(SequenceCatalogOpen);
        Require(disk.Load()!.Entries.Count==2 && SequenceName.Text==beta.Sequence.Name &&
            File.ReadAllBytes(store.FilePath).SequenceEqual(originalSettings) &&
            !File.Exists(Path.Combine(fixtureRoot,AppearanceSequenceCatalog.PendingName)) &&
            !File.Exists(Path.Combine(fixtureRoot,AppearanceSequenceCatalog.RecoveryName)) && !File.Exists(backup),
            "restored fixture and no appearance changes");
        SequenceCatalogPanel.BringIntoView(); UpdateLayout();
        CaptureWindow(Path.Combine(fixtureRoot,"studio-appearance-catalog.png"));
        Click(SequenceNew);
        SequenceCatalogPanel.IsExpanded=false;
    }
}
