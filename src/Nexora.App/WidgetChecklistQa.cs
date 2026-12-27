using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    internal void VerifyChecklistHosted(string fixtureRoot,Func<bool> guard)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows" || safeMode || readOnly || desktopAllowed || !guard() ||
            !string.Equals(Path.GetFullPath(fixtureRoot),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Checklist QA requires the existing isolated hosted profile.");
        void Require(bool ok,string step){if(!ok||!guard())throw new InvalidOperationException("Checklist hosted QA: "+step);}
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string path=Path.Combine(fixtureRoot,"widgets","widget-board.json");
        var profileBytes=File.ReadAllBytes(store.FilePath);
        WidgetsNav.IsChecked=true;Click(BoardTab);UpdateLayout();
        Require(ChecklistAvailable&&ChecklistTile is null&&AddChecklistWidget.IsEnabled,"legacy board open");
        var beforeTiles=board.Tiles.ToArray();
        Click(AddChecklistWidget);
        WidgetChecklist Current()=>WidgetStore.Load().Tiles.Single(t=>t.Id==ChecklistTileId).Checklist!;
        Require(ChecklistCard.IsVisible&&!checklistRevealed&&Current().Items.Count==0&& !AddChecklistWidget.IsEnabled,"explicit empty card");
        byte[] empty=File.ReadAllBytes(path);
        ChecklistInput.Text="hidden-injected";
        Click(ChecklistAdd);Require(File.ReadAllBytes(path).SequenceEqual(empty)&&ChecklistInput.Text.Length==0,"forged hidden write blocked");
        Click(ChecklistPrivacy);ChecklistInput.Text="   ";Click(ChecklistAdd);
        Require(File.ReadAllBytes(path).SequenceEqual(empty),"blank task denied");
        ChecklistInput.Text="Список задач";Click(ChecklistAdd); // Also a localization key: user's content must never be translated/cached.
        ChecklistInput.Text="Synthetic second item";Click(ChecklistAdd);
        Require(Current().Items.Count==2&&ChecklistInput.Text.Length==0,"add two real entries");
        Guid first=Current().Items[0].Id,second=Current().Items[1].Id;
        Button Action(Guid id,bool remove) => ChecklistRows.Children.OfType<DockPanel>().SelectMany(r=>r.Children.OfType<Button>())
            .Where(b=>Equals(b.Tag,id)).Skip(remove?0:1).First();
        var oldToggle=Action(first,false);Click(oldToggle);
        Require(Current().Items.Single(t=>t.Id==first).Completed&&!Current().Items.Single(t=>t.Id==second).Completed,"complete by ID");
        Click(oldToggle);Require(Current().Items.Single(t=>t.Id==first).Completed,"detached event cannot toggle");
        Click(Action(first,false));Require(!Current().Items.Single(t=>t.Id==first).Completed,"reopen");
        var oldConsent=checklistHostedDeleteConsent;
        try
        {
            var both=File.ReadAllBytes(path);checklistHostedDeleteConsent=()=>false;Click(Action(second,true));
            Require(File.ReadAllBytes(path).SequenceEqual(both),"declined deletion");
            checklistHostedDeleteConsent=()=>true;Click(Action(second,true));
            Require(Current().Items.Single().Id==first,"only selected deleted");
            ChecklistInput.Text="Synthetic unsaved secret";
            var heldLabel=ChecklistRows.Children.OfType<DockPanel>().SelectMany(r=>r.Children.OfType<TextBlock>()).Single();
            var peer = UIElementAutomationPeer.CreatePeerForElement(ChecklistInput);
            var heldTextPeer = UIElementAutomationPeer.CreatePeerForElement(heldLabel);
            var saved=File.ReadAllBytes(path);
            Click(ChecklistPrivacy);
            bool Redacted()=>!checklistRevealed&&ChecklistEntries.Visibility==Visibility.Collapsed&&ChecklistInput.Text.Length==0&&
                !ChecklistInput.CanUndo&&ChecklistRows.Children.Count==0;
            Require(Redacted()&&heldLabel.Text.Length==0&&(heldTextPeer?.GetName()??"").Length==0&&
                (peer?.GetPattern(PatternInterface.Value) is not IValueProvider value||value.Value.Length==0)&&File.ReadAllBytes(path).SequenceEqual(saved),
                "hidden controls, retained automation peers, draft and undo cleared");
            Click(ChecklistPrivacy);
            Require(ChecklistRows.Children.OfType<DockPanel>().SelectMany(r=>r.Children.OfType<TextBlock>()).Single().Text=="Список задач","explicit reload of saved content only");
            var snapshot=Current();EditLayout.IsChecked=true;Click(ColumnsTemplate);
            Require(undoTemplatePositions is not null&&undoTemplatePositions.All(t=>t.Checklist is null&&t.Note is null)&&
                Current().Equals(snapshot),"geometry template snapshot has no private payload");
            Click(Action(first,false));Click(UndoTemplate);
            Require(Current().Items.Single().Completed,"layout undo preserves newer task state");
            EditLayout.IsChecked=false;
            ChecklistCard.BringIntoView();UpdateLayout();CaptureWindow(Path.Combine(fixtureRoot,"studio-checklist-synthetic.png"));
            ChecklistInput.Text="Do not retain input";HomeNav.IsChecked=true;UpdateLayout();
            Require(Redacted(),"navigation revokes reveal");
            WidgetsNav.IsChecked=true;Click(BoardTab);UpdateLayout();Require(Redacted(),"no implicit next reveal");
            widgetNoteOpened=false;OpenWidgets(); // Existing view initializer, not an actual process restart.
            Require(Redacted()&&Current().Items.Single().Id==first&&Current().Items.Single().Completed,"board reload preserves completed task, default hidden");
            Click(ChecklistPrivacy);bool oldGaming=gaming;
            try{gaming=true;RefreshChecklistProtection();Require(Redacted()&&!ChecklistPrivacy.IsEnabled,"gaming privacy hold");}
            finally{gaming=oldGaming;RefreshChecklistProtection();}
            Click(ChecklistPrivacy);
            checklistHostedDeleteConsent=()=>{
                var current=WidgetStore.Load();
                WidgetStore.Save(new(current.Schema,current.Tiles.Select(t=>t.Id==ChecklistTileId?t with{Checklist=t.Checklist!.Add("External")}:t).ToArray()));
                return true;
            };
            Click(Action(first,true));
            Require(!EditLayout.IsEnabled&&Redacted()&&Current().Items.Count==2&&Current().Items.Any(t=>t.Id==first),"external edit during modal protected");
            Require(WidgetStore.Load().Tiles.Where(t=>t.Id!=ChecklistTileId).SequenceEqual(beforeTiles)&&
                File.ReadAllBytes(store.FilePath).SequenceEqual(profileBytes),"legacy board tiles/profile untouched");
        }
        finally{checklistHostedDeleteConsent=oldConsent;HideChecklist();}
    }
}
