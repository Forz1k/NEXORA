using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // An opt-in path reachable only during --smoke-test in hosted CI. Invented
    // sessions are injected into RAM in a disposable safe-mode Studio; no scanner,
    // collector, RPC, local profile writes or approval is involved.
    private void VerifyGamingV11ScenesForSmoke(string output)
    {
        if(Environment.GetEnvironmentVariable("NEXORA_GAMING_V11_VISUALS")!="1")return;
        if(!safeMode || CanEditGames || desktopAllowed || gameProbeTimer.IsEnabled ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v1-1-physical-visual" ||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push")
            throw new InvalidOperationException("V11 visual probe requires scoped hosted safe-mode Studio.");
        var temp=Environment.GetEnvironmentVariable("RUNNER_TEMP")??throw new InvalidOperationException();
        var rel=Path.GetRelativePath(Path.GetFullPath(temp),Path.GetFullPath(output));
        if(rel.StartsWith("..",StringComparison.Ordinal)||Path.IsPathRooted(rel)||!rel.StartsWith("gh-v11-ui-",StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected disposable output path");
        var oldGames=gameLibrary;var past=savedHub;var reports=storedWindows;var oldContrast=DarkTheme.IsChecked;var oldScopes=scopeReceipts;
        bool open=hubSection.IsExpanded,details=reportDetails.IsExpanded,insights=insightPanel.IsExpanded;
        var stamp=new DateTimeOffset(2027,1,1,12,0,0,TimeSpan.Zero);
        const string gameName="Орбита: Арена · ДЕМО";
        var s1=new HubRecord(Guid.Parse("00000000-0000-4000-8000-000000000101"),gameName,stamp,45,38,HubEnd.NoLongerRunning);
        var s2=new HubRecord(Guid.Parse("00000000-0000-4000-8000-000000000102"),gameName,stamp.AddDays(-1),24,21,HubEnd.NoLongerRunning);
        // No compare identity/scene receipt. Even with two samples the honest outcome is *not comparable*.
        HubFrameWindow BuildWindow(int frames,int length,HubRecord record) =>
            new(Guid.NewGuid(),record.StartUtc.AddSeconds(record.ElapsedSeconds),frames,length,frames>=300?49d:null,null,65,0,
                Enumerable.Range(1,length).Select(n=>new HubFramePoint(n*1000,1000d*length/frames)).ToArray(),0,0,0);
        var rows=new[]{new HubFrameReport(s1.Id,[BuildWindow(600,10,s1)]),new HubFrameReport(s2.Id,[BuildWindow(180,3,s2)])};
        if(rows.Any(r=>!HubFrameAnalysis.Valid(r.Windows[0])))throw new InvalidOperationException("Invalid demonstration window");
        var geo=new List<object>();var area=Path.Combine(output,"v11-demo");Directory.CreateDirectory(area);
        void Shot(string name,FrameworkElement focus,string kind){
            UpdateLayout();focus.BringIntoView(new Rect(0,0,1,1));UpdateLayout();
            PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+focus.TranslatePoint(new Point(),PageScroll).Y-35);UpdateLayout();
            double y=focus.TranslatePoint(new Point(),PageScroll).Y;
            if(!focus.IsVisible||focus.ActualWidth<8||focus.ActualHeight<8||y< -2||
                y+Math.Min(40,focus.ActualHeight)>PageScroll.ActualHeight+1||hubActions.Any(x=>x.IsEnabled)||
                gameProbeTimer.IsEnabled||hubSensors.IsChecked==true||endpointWriter!=null)
                throw new InvalidOperationException("Unreachable or unsafe demonstration scene: "+name);
            CaptureWindow(Path.Combine(area,name+".png"));
            geo.Add(new{state=name,scope="DEMO: WPF own window; synthetic RAM-only inputs",focus=kind,viewportY=y,
                controlWidth=focus.ActualWidth,controlHeight=focus.ActualHeight,windowWidth=ActualWidth,windowHeight=ActualHeight});
        }
        try{
            DarkTheme.IsChecked=true;GamingNav.IsChecked=true;hubSection.IsExpanded=true;
            gameLibrary=new([new GameProfile(gameName,Path.Combine(output,"Uninstalled-Orbita-Demo.exe"))],[]);
            SyncGameBoost();GamePicker.SelectedIndex=0;savedHub=[s1,s2];storedWindows=rows;RenderHubHistory();hubPast.SelectedIndex=0;
            if(!ReferenceEquals(SelectedReport,s1)||hubPast.Items.Count!=2)throw new InvalidOperationException("History selection invalid");
            Shot("16-history",hubPast,"two synthetic session rows");
            reportDetails.IsExpanded=true;insightPanel.IsExpanded=true;RefreshSessionReport();RefreshGamingInsight(SelectedReport);
            if(!insightEvidence.Text.Contains("600")||draftInsight.IsEnabled||AuroraProposalInput.Text.Length!=0)
                throw new InvalidOperationException("Local insight missing or external action available");
            Shot("14-aurora-insights",insightEvidence,"local fact-only diagnosis; no AI request");
            comparePrevious.IsChecked=true;RefreshSessionReport(false);
            if(string.IsNullOrWhiteSpace(reportComparisonText.Text)||Regex.IsMatch(reportComparisonText.Text,@"[+−-]?\d+[.,]?\d*\s*%"))
                throw new InvalidOperationException("Uncomparable sessions may not have percent delta");
            Shot("17-comparison",reportComparisonText,"no supported comparison; no gain stated");
            // Explicitly labelled fixture for the *positive* existing comparison path. Two fully
            // covered fictional 30s observations with a synthetic local scope; not owner attestation.
            var completed1=s1 with{ElapsedSeconds=30,ForegroundSeconds=28};
            var completed2=s2 with{ElapsedSeconds=30,ForegroundSeconds=28};
            var fakeScope=Guid.Parse("00000000-0000-4000-8000-000000000103");
            scopeReceipts=[new(completed1.Id,fakeScope),new(completed2.Id,fakeScope)];
            savedHub=[completed1,completed2];
            storedWindows=[new(completed1.Id,[BuildWindow(1800,30,completed1)]),new(completed2.Id,[BuildWindow(1650,30,completed2)])];
            if(storedWindows.Any(r=>!HubFrameAnalysis.Valid(r.Windows[0])))throw new InvalidOperationException("Invalid positive demo windows");
            RenderHubHistory();hubPast.SelectedIndex=0;
            comparePrevious.IsChecked=true;RefreshSessionReport(false);
            if(Regex.IsMatch(reportComparisonText.Text,@"[+−-]?[0-9]+[.,]?[0-9]*\s*%"))throw new InvalidOperationException("Comparison bypassed explicit conditions");
            sameConditions.IsChecked=true;RefreshSessionReport(false);
            if(!reportComparisonText.Text.Contains("Разница измеренных окон:")||!Regex.IsMatch(reportComparisonText.Text,@"[+]9[.,]1%")||
                !reportComparisonText.Text.Contains("не доказательство ускорения"))throw new InvalidOperationException("Positive demo comparison arithmetic mismatch");
            reportComparisonText.Text="ДЕМО · синтетические сопоставимые окна\n"+reportComparisonText.Text;
            Shot("17b-comparable-demo",reportComparisonText,"explicit synthetic same-conditions receipt; no physical gain claim");
            sameConditions.IsChecked=false;
            Shot("18b-icon-consent",shareGameExeIcon,"own EXE icon grant default off; safe mode cannot enable");
            if(shareGameExeIcon.IsEnabled||shareGameExeIcon.IsChecked==true)throw new InvalidOperationException("Unsafe demo icon grant");

            GameTab26.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));GameShowSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            if(!GameProfilePane.IsVisible||SelectedGame?.Name!=gameName)throw new InvalidOperationException("Saved profile not selected");
            Shot("15-profile",GameRuleProfileName,"selected explicitly fictional local profile");
            var editor=GameRuleContents.Children.OfType<Expander>().Single(e=>e.Content is Panel g&&
                g.Children.OfType<Panel>().Any(row=>row.Children.OfType<ComboBox>().Any(cb=>ReferenceEquals(cb,compactSlots[0]))));
            editor.IsExpanded=true;
            try{Shot("18-island-settings",compactSlots[0],"priority selectors in existing game profile");}
            finally{editor.IsExpanded=false;}
            File.WriteAllText(Path.Combine(area,"scenes.json"),JsonSerializer.Serialize(geo));
        }finally{
            comparePrevious.IsChecked=false;insightPanel.IsExpanded=insights;reportDetails.IsExpanded=details;hubSection.IsExpanded=open;
            savedHub=past;storedWindows=reports;scopeReceipts=oldScopes;gameLibrary=oldGames;SyncGameBoost();RenderHubHistory();RefreshSessionReport();
            GameTab25.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(oldContrast==true)DarkTheme.IsChecked=true;else LightTheme.IsChecked=true;UpdateLayout();
        }
    }
}
