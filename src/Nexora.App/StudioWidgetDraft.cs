using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // One last result per fixed channel, copied from an existing read. No timer, subscription or extra OS read.
    private readonly Dictionary<string,(long Tick,DateTime At,string Text)> draftReadout = new(StringComparer.Ordinal);
    private void KeepDraftReading(string id,string? text)
    {
        if(string.IsNullOrWhiteSpace(text) || text=="—") draftReadout.Remove(id);
        else draftReadout[id]=(Environment.TickCount64,DateTime.Now,text);
    }
    private string RecentDraftReading(string id) =>
        draftReadout.TryGetValue(id,out var v) && Environment.TickCount64-v.Tick is >=0 and <=30000 ? v.Text : "—";

    private sealed class DraftWidgetView : StackPanel
    {
        internal readonly TextBlock Title=new(), Value=new(), Source=new();
    }
    private FrameworkElement BuildWidgetDraft(MapRow row,string title,double factor,double width=double.PositiveInfinity,int? panelOverride=null,int? fontOverride=null)
    {
        var clock=DateTime.Now;
        int panel=panelOverride??WidgetPanelStyle(row.Key),font=fontOverride??WidgetFontStyle(row.Key);
        if(row.Kind=="note")
        {
            var size=DesktopWidgetLayout.CardSize(row.Kind);
            return new Viewbox { Child=new DesktopNoteCard(panel,font) { Width=size.Width, Height=size.Height }, Stretch=Stretch.Uniform, IsHitTestVisible=false };
        }
        if (row.Kind=="month")
        {
            var size=DesktopWidgetLayout.CardSize(row.Kind);
            var month=new DesktopMonthCard(panel,font) { Width=size.Width, Height=size.Height };
            // Match the existing independent worker's Russian desktop labels, even
            // when the Studio shell itself is translated.
            month.Update(DesktopMonthCalendar.Build(DateOnly.FromDateTime(clock)),(label,text)=>label.Text=text);
            return new Viewbox { Child=month, Stretch=Stretch.Uniform, IsHitTestVisible=false };
        }
        var draft=new DraftWidgetView { Margin=new Thickness(10*factor,5*factor,7*factor,4*factor),
            VerticalAlignment=VerticalAlignment.Center, IsHitTestVisible=false };
        var chosenFont=font switch { 1=>.87,2=>1.09,_=>1.0 };
        var line=new DockPanel();var glyph=WidgetStripItems.Children.OfType<Button>()
            .FirstOrDefault(b=>b.Content is MapRow candidate && candidate.Kind==row.Kind)?.Tag as Geometry;
        if(glyph!=null)
        {
            var icon=new System.Windows.Shapes.Path{Data=glyph,Stretch=Stretch.Uniform,Width=14*factor,Height=14*factor,
                StrokeThickness=1.6,Margin=new Thickness(0,0,6*factor,0)};
            if(panel==0)icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Accent");
            else icon.Stroke=DesktopWidgetPalette.Ink;
            line.Children.Add(icon);
        }
        foreach(var label in new[]{draft.Title,draft.Value,draft.Source})
        {
            label.TextTrimming=TextTrimming.CharacterEllipsis;label.TextWrapping=TextWrapping.NoWrap;
            if(panel==0)label.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            else label.Foreground=DesktopWidgetPalette.Ink;
        }
        draft.Title.Text=title;draft.Title.FontSize=12*factor*chosenFont;draft.Title.FontWeight=FontWeights.SemiBold;
        line.Children.Add(draft.Title);draft.Children.Add(line);
        string reading=RecentDraftReading(row.Kind);
        string snapshot=studioOptions.English?"Snapshot":"Снимок";
        string stamped=reading!="—" && draftReadout.TryGetValue(row.Kind,out var taken)?snapshot+" · "+taken.At.ToString("HH:mm:ss"):snapshot;
        string missing=studioOptions.English?"No recent reading":"Нет свежего показания";
        var culture=studioOptions.English?CultureInfo.GetCultureInfo("en-US"):CultureInfo.GetCultureInfo("ru-RU");
        (draft.Value.Text,draft.Source.Text)=row.Kind switch {
            "clock"=>(clock.ToString("HH:mm",culture),clock.ToString("ddd, d MMM",culture)+" · "+snapshot),
            "calendar"=>(clock.ToString("d MMMM",culture),clock.ToString("ddd · yyyy",culture)+" · "+snapshot),
            "uptime"=>(TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\.hh\:mm"),studioOptions.English?"System uptime · d.hh:mm":"С момента запуска · д.чч:мм"),
            "power"=>(TranslateStudio(reading),reading=="—"?missing:stamped),
            "tasks"=>("—",TranslateStudio("Снимок после применения")),
            "photo"=>("—",TranslateStudio("Фото выбирается отдельно")),
            "summary"=>("CPU "+RecentDraftReading("cpu")+"     RAM "+RecentDraftReading("ram"),
                RecentDraftReading("cpu")=="—" && RecentDraftReading("ram")=="—"?missing:(studioOptions.English?"Most recent readings":"Последние показания")),
            _=>(reading,reading=="—"?missing:stamped)};
        draft.Value.FontSize=(row.Kind=="summary"?14:row.Kind=="clock"?31:22)*chosenFont*factor;
        if (row.Kind=="clock")
        {
            draft.Children.Clear();
            draft.Value.FontSize=39*chosenFont*factor;
            // Only the edit preview adapts its calendar caption; saved widget geometry/font and the worker are unchanged.
            string fullDate=clock.ToString(studioOptions.English?"dddd, MMMM d":"dddd, d MMMM",culture);
            draft.Source.Text=width<190*factor?clock.ToString(studioOptions.English?"MMM d":"d MMMM",culture):fullDate;
            System.Windows.Automation.AutomationProperties.SetName(draft.Source,fullDate);
            draft.Value.FontWeight=FontWeights.Light;
            draft.Source.FontSize=12*factor;
        }
        else
        {
            draft.Value.FontWeight=FontWeights.SemiBold;
            draft.Source.FontSize=10.5*factor;
        }
        draft.Value.Margin=new Thickness(0,1,0,0);
        draft.Source.Opacity=.88;
        draft.Children.Add(draft.Value);draft.Children.Add(draft.Source);return draft;
    }
}
