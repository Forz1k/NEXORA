using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nexora.App;

public partial class MainWindow
{
    // Local Studio-only UI choice. No device, DWM, wallpaper or desktop access.
    // The dirty bit is the only external navigation predicate: no inspection of
    // visual controls or draft content from a private route fence.
    private StudioOptions? materialDraftBasis;
    private bool materialDraftDirty,materialRefreshing,materialSavedGlass;
    private bool StudioMaterialDraftActive=>materialDraftBasis is not null&&materialDraftDirty;
    private bool MayEditStudioMaterial=>ready&&!safeMode&&!readOnly&&!preferencesLocked&&!desktopSessionLocked&&
        !gaming&&desktopNotificationsActive&&!SystemParameters.HighContrast&&IsVisible&&WindowState!=WindowState.Minimized&&
        LooksPage.IsVisible&&AppearanceColorsPane.IsVisible&&AppearanceColorsPane.IsEnabled;

    private sealed record StudioMaterialPaint(Brush Surface,bool Glass,int Radius);
    private static Color MaterialMix(Color a,Color b,double t)=>Color.FromRgb(
        (byte)Math.Round(a.R+(b.R-a.R)*t),(byte)Math.Round(a.G+(b.G-a.G)*t),(byte)Math.Round(a.B+(b.B-a.B)*t));

    // Conservative component bounds cover every backing between black and
    // white and both gradient ends, not just the current visual's ground.
    // A user accent that is already at its contrast threshold may therefore
    // force an opaque material for that palette. No impossible promise.
    private static bool MaterialTextContrast(Color low,Color high,IEnumerable<Color> inks)
    {
        double lower=StudioContrast(low,Colors.Black),upper=StudioContrast(high,Colors.Black);
        return lower<=upper&&inks.All(ink=>{
            double tone=StudioContrast(ink,Colors.Black);
            return (tone<lower||tone>upper)&&Math.Min(StudioContrast(ink,low),StudioContrast(ink,high))>=4.5;
        });
    }
    private static (Color Low,Color High) GlassPaintBounds(Color first,Color second,byte alpha)
    {
        double weight=alpha/255d;
        Color lo=Color.FromRgb(Math.Min(first.R,second.R),Math.Min(first.G,second.G),Math.Min(first.B,second.B));
        Color hi=Color.FromRgb(Math.Max(first.R,second.R),Math.Max(first.G,second.G),Math.Max(first.B,second.B));
        // Round outward by one source value rather than optimistic rounding.
        Color low=Color.FromRgb((byte)Math.Floor(lo.R*weight),(byte)Math.Floor(lo.G*weight),(byte)Math.Floor(lo.B*weight));
        Color high=Color.FromRgb((byte)Math.Ceiling(hi.R*weight+255*(1-weight)),(byte)Math.Ceiling(hi.G*weight+255*(1-weight)),(byte)Math.Ceiling(hi.B*weight+255*(1-weight)));
        return(low,high);
    }
    private static StudioMaterialPaint BuildStudioMaterial(Brush opaque,Color ground,Color panel,Color upper,
        IReadOnlyList<Color> inks,bool requestedGlass,int radius,bool highContrast)
    {
        int validRadius=radius is >=4 and <=20?radius:12;
        if(!requestedGlass||highContrast||inks.Count==0)return new(opaque,false,highContrast?12:validRadius);
        bool light=ground.R>145;
        Color first=MaterialMix(panel,upper,light?.24:.43),second=MaterialMix(panel,ground,.22);
        foreach(byte alpha in new byte[]{235,242,248})
        {
            var bounds=GlassPaintBounds(first,second,alpha);
            if(!MaterialTextContrast(bounds.Low,bounds.High,inks))continue;
            var brush=new LinearGradientBrush(Color.FromArgb(alpha,first.R,first.G,first.B),
                Color.FromArgb(alpha,second.R,second.G,second.B),68);
            brush.Freeze();
            return new(brush,true,validRadius);
        }
        return new(opaque,false,validRadius);
    }
    private static readonly string[] workspaceInkKeys=[
        "Ink","Muted","Accent","Positive","MetricBlue","MetricMint","RoleCpuInk","RoleGpuInk","RoleRamInk","RoleDiskInk","RoleVramInk"
    ];
    private StudioMaterialPaint ResolveWorkspaceMaterial(bool requestedGlass,int radius,bool hc)
    {
        Brush opaque=ResourceBrush("Panel");
        if(hc||!requestedGlass)return new(opaque,false,hc?12:radius);
        if(opaque is not SolidColorBrush panel||ResourceBrush("Ground") is not SolidColorBrush ground||
            ResourceBrush("Elevated") is not SolidColorBrush upper)return new(opaque,false,radius);
        var inks=workspaceInkKeys.Select(ResourceBrush).OfType<SolidColorBrush>().Select(b=>b.Color).ToArray();
        if(inks.Length!=workspaceInkKeys.Length)return new(opaque,false,radius);
        return BuildStudioMaterial(opaque,ground.Color,panel.Color,upper.Color,inks,true,radius,false);
    }
    private static void SetWorkspaceMaterialKeys(ResourceDictionary resources,StudioMaterialPaint result)
    {
        resources["StudioWorkspaceCardPaint"]=result.Surface;
        resources["StudioWorkspaceCardRadius"]=new CornerRadius(result.Radius);
        resources["StudioActionRadius"]=new CornerRadius(Math.Clamp(result.Radius-1,3,18));
        resources["StudioActionFocusRadius"]=new CornerRadius(Math.Clamp(result.Radius-2,2,17));
        resources["StudioSampleRadius"]=new CornerRadius(Math.Clamp(result.Radius-3,1,16));
    }
    private static readonly string[] workspaceMaterialKeys=[
        "StudioWorkspaceCardPaint","StudioWorkspaceCardRadius","StudioActionRadius","StudioActionFocusRadius","StudioSampleRadius"
    ];
    private void PaintWorkspaceMaterial(bool highContrast)
    {
        // Other windows retain the original palette and geometry. Only the
        // main content's visual subtree gets the owner's workspace override.
        var normal=new StudioMaterialPaint(ResourceBrush("Panel"),false,12);
        SetWorkspaceMaterialKeys(StudioThemeResources,normal);
        var actual=ResolveWorkspaceMaterial(studioOptions.GlassCards,studioOptions.WorkspaceRadius,highContrast);
        SetWorkspaceMaterialKeys(MainContent.Resources,actual);materialSavedGlass=actual.Glass;
        // Liquid Aurora dark uses the reference body on every page. The saved radius still applies.
        if(!highContrast&&!actual.Glass&&referenceSurface)MainContent.Resources["StudioWorkspaceCardPaint"]=ResourceBrush("ReferenceCardBody");
        RefreshStudioMaterialAccess();
    }

    private void InitializeStudioMaterial()
    {
        AppearanceColorsPane.IsVisibleChanged+=(_,_)=>RefreshStudioMaterialAccess();
        Closed+=(_,_)=>ClearStudioMaterialDraft();
    }
    private void LayoutStudioMaterialEditor(bool inline)
    {
        if(StudioMaterialChoiceColumn==null)return;
        StudioMaterialChoiceColumn.Width=StudioMaterialRadiusColumn.Width=inline?new GridLength(227):new GridLength(0);
        Grid.SetRow(StudioMaterialChoices,inline?0:1);Grid.SetColumn(StudioMaterialChoices,inline?1:0);
        Grid.SetRow(StudioMaterialRadiusControls,inline?0:1);Grid.SetColumn(StudioMaterialRadiusControls,inline?1:0);
        Grid.SetColumnSpan(StudioMaterialChoiceCaption,inline?1:2);Grid.SetColumnSpan(StudioMaterialRadiusCaption,inline?1:2);
        StudioMaterialChoices.Margin=StudioMaterialRadiusControls.Margin=inline?new Thickness(0):new Thickness(0,7,0,0);
        if(!inline){Grid.SetColumnSpan(StudioMaterialChoices,2);Grid.SetColumnSpan(StudioMaterialRadiusControls,2);}
        else{Grid.SetColumnSpan(StudioMaterialChoices,1);Grid.SetColumnSpan(StudioMaterialRadiusControls,1);}
    }
    private void ClearStudioMaterialPreview()
    {
        if(AppearanceSampleBox==null)return;
        AppearanceSampleBox.ClearValue(Border.BackgroundProperty);
        AppearanceSampleBox.ClearValue(Border.CornerRadiusProperty);
        foreach(string key in workspaceMaterialKeys)AppearanceSampleBox.Resources.Remove(key);
        StudioMaterialSampleCaption.Text=TranslateStudio("Образец использует текущие цвета Studio.");
    }
    private void ClearStudioMaterialDraft()
    {
        materialDraftBasis=null;materialDraftDirty=false;
        ClearStudioMaterialPreview();
        if(StudioSaveMaterial!=null)StudioSaveMaterial.IsEnabled=StudioCancelMaterial.IsEnabled=false;
    }
    private void ResetStudioMaterialDraft()
    {
        if(StudioMaterialRadius==null||AppearanceSampleBox==null)return;
        materialRefreshing=true;
        try{
            ClearStudioMaterialDraft();
            if(MayEditStudioMaterial)materialDraftBasis=studioOptions;
            StudioMaterialOpaque.IsChecked=!studioOptions.GlassCards;
            StudioMaterialGlass.IsChecked=studioOptions.GlassCards;
            StudioMaterialRadius.Value=studioOptions.WorkspaceRadius;
            StudioMaterialRadiusValue.Text=$"{studioOptions.WorkspaceRadius} DIP";
            StudioMaterialStatus.Text=TranslateStudio(SystemParameters.HighContrast
                ?"Высокая контрастность: непрозрачный материал и стандартное скругление."
                :!MayEditStudioMaterial?"Материал Studio недоступен в текущем состоянии."
                :studioOptions.GlassCards&&!materialSavedGlass?"Текущая палитра использует непрозрачный материал для контраста."
                :"Сохранённое оформление Studio.");
        }finally{materialRefreshing=false;}
    }
    private void RefreshStudioMaterialAccess()
    {
        if(materialRefreshing||StudioMaterialEditor==null||AppearanceSampleBox==null)return;
        bool edit=MayEditStudioMaterial;
        StudioMaterialEditor.IsEnabled=edit;
        if(!edit||materialDraftBasis!=studioOptions){ResetStudioMaterialDraft();return;}
        if(materialDraftDirty)RenderStudioMaterialDraft();
        else{
            StudioMaterialStatus.Text=TranslateStudio(studioOptions.GlassCards&&!materialSavedGlass
                ?"Текущая палитра использует непрозрачный материал для контраста.":"Сохранённое оформление Studio.");
        }
    }
    private bool TryGetStudioMaterialDraft(out bool glass,out int radius)
    {
        glass=StudioMaterialGlass.IsChecked==true;
        double raw=StudioMaterialRadius.Value;radius=0;
        if(!double.IsFinite(raw)||raw<4||raw>20)return false;
        radius=(int)Math.Round(raw);
        return raw==radius&&radius is >=4 and <=20&&
            (StudioMaterialOpaque.IsChecked==true)!=glass;
    }
    private void RenderStudioMaterialDraft()
    {
        if(!MayEditStudioMaterial||materialDraftBasis!=studioOptions)return;
        bool valid=TryGetStudioMaterialDraft(out bool glass,out int radius);
        materialDraftDirty=!valid||glass!=studioOptions.GlassCards||radius!=studioOptions.WorkspaceRadius;
        StudioMaterialRadiusValue.Text=valid?$"{radius} DIP":"—";
        StudioSaveMaterial.IsEnabled=valid&&materialDraftDirty;
        StudioCancelMaterial.IsEnabled=materialDraftDirty;
        if(!valid||!materialDraftDirty){
            ClearStudioMaterialPreview();
            StudioMaterialStatus.Text=TranslateStudio(valid?"Сохранённое оформление Studio.":"Проверь значение скругления.");
            return;
        }
        var preview=ResolveWorkspaceMaterial(glass,radius,false);
        SetWorkspaceMaterialKeys(AppearanceSampleBox.Resources,preview);
        AppearanceSampleBox.Background=preview.Surface;AppearanceSampleBox.CornerRadius=new CornerRadius(preview.Radius);
        StudioMaterialSampleCaption.Text=TranslateStudio("Предпросмотр материала и скругления. Остальная Studio не изменена.");
        StudioMaterialStatus.Text=TranslateStudio(glass&&!preview.Glass
            ?"Предпросмотр использует непрозрачный материал для контраста.":"Предпросмотр только в образце. Сохранение применит оформление Studio.");
    }
    private void StudioMaterialDraftChanged(object sender,RoutedEventArgs e)
    {
        if(materialRefreshing||StudioMaterialRadius==null||StudioMaterialGlass==null||
            materialDraftBasis!=studioOptions||!MayEditStudioMaterial)return;
        RenderStudioMaterialDraft();
    }
    private void CancelStudioMaterial(object sender,RoutedEventArgs e)
    {
        if(sender!=StudioCancelMaterial||!MayEditStudioMaterial||!StudioMaterialDraftActive)return;
        ResetStudioMaterialDraft();
    }
    private void SaveStudioMaterial(object sender,RoutedEventArgs e)
    {
        if(sender!=StudioSaveMaterial||!StudioSaveMaterial.IsEnabled||!MayEditStudioMaterial||
            !StudioMaterialDraftActive||materialDraftBasis!=studioOptions||!TryGetStudioMaterialDraft(out bool glass,out int radius))return;
        if(glass==studioOptions.GlassCards&&radius==studioOptions.WorkspaceRadius)return;
        // One explicit owner action, no write on a choice or slider movement.
        // Reuse the established per-Studio options writer and cancellation rules.
        materialRefreshing=true;
        try{
            ClearStudioMaterialDraft();
            UpdateStudioOptions(studioOptions with{GlassCards=glass,WorkspaceRadius=radius});
            ApplyTheme();
        }finally{materialRefreshing=false;}
        ResetStudioMaterialDraft();
        StudioMaterialStatus.Text=TranslateStudio(!lastStudioOptionsWriteSucceeded
            ?"Оформление действует до закрытия Studio. Файл не сохранён."
            :glass&&!materialSavedGlass?"Сохранено. Текущая палитра использует непрозрачный материал для контраста."
            :"Оформление Studio сохранено.");
    }
}
