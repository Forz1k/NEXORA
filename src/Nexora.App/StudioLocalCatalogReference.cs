using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;
public partial class MainWindow
{
    private sealed record GameLibraryCardModel(GameProfile Game,string Name,string State,BitmapImage? Cover);
    private GameProfile[]? renderedGameCards;
    private string? renderedFilter;
    private bool renderedHighContrast;
    private bool renderedGameCardEnglish;
    private readonly Dictionary<string,BitmapImage> gameCardIllustrations=new();
    private void FilterGameCards(object sender,TextChangedEventArgs e){if(ready)RenderGameCards();}
    private void RenderGameCards()
    {
        if(!GamingPage.IsVisible||GameCardList==null)return;
        string query=GameCardSearch.Text.Trim();
        if(ReferenceEquals(renderedGameCards,gameLibrary.Games)&&renderedFilter==query&&renderedHighContrast==SystemParameters.HighContrast&&renderedGameCardEnglish==studioOptions.English)return;
        renderedGameCards=gameLibrary.Games;renderedFilter=query;renderedHighContrast=SystemParameters.HighContrast;renderedGameCardEnglish=studioOptions.English;
        string[] styles=["ember","ocean","obsidian","aurora","sakura","pure"];
        var rows=gameLibrary.Games.Select((g,i)=>(Game:g,Cover:styles[i%styles.Length])).Where(x=>x.Game.Name.Contains(query,StringComparison.OrdinalIgnoreCase)).Select(x=>{
            BitmapImage? picture=null;
            if(!SystemParameters.HighContrast&&!gameCardIllustrations.TryGetValue(x.Cover,out picture))gameCardIllustrations[x.Cover]=picture=LoadTemplateArt(x.Cover,440);
            return new GameLibraryCardModel(x.Game,x.Game.Name,TranslateStudio(x.Game.Auto?"Автоматически":"Вручную"),picture);
        }).ToArray();
        GameCardList.ItemsSource=rows;GameCardsEmpty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        GameCardsEmpty.Text=TranslateStudio(gameLibraryReadOnly?"Список недоступен. Исходные профили не изменены.":gameLibrary.Games.Length==0?"Пока нет сохранённых игр. Добавь игру для настройки профиля.":"Нет игр по этому запросу.");
    }
    private void OpenSavedGameCard(object sender,RoutedEventArgs e)
    {
        if(!GamingPage.IsVisible||sender is not Button {Tag:GameProfile selected}||!gameLibrary.Games.Contains(selected))return;
        GamePicker.SelectedItem=selected;ShowGameRoute(true);GameTab26.Focus();
    }
    private void OpenGameRoute(object sender,RoutedEventArgs e)
    {
        if(GamingPage.IsVisible && sender is Button {Tag:string id} && id is "25" or "26")ShowGameRoute(id=="26");
    }
    private void ShowGameRoute(bool profile)
    {
        if(!GamingPage.IsVisible)return;
        GameCollectionPane.Visibility=profile?Visibility.Collapsed:Visibility.Visible;
        GameProfilePane.Visibility=profile?Visibility.Visible:Visibility.Collapsed;
        if(!profile)GameAdditionalOptions.IsExpanded=false;
        PageTitle.Text=TranslateStudio(profile?"Профиль игры":"Игровая библиотека");
        PageSubtitle.Text=TranslateStudio(profile?"Явные правила для выбранной игры.":"Сохранённые локальные игры. Выбор карточки не запускает игру.");
        foreach(var b in new[]{GameTab25,GameTab26})
        {
            bool selected=(b==GameTab26)==profile;
            b.SetResourceReference(ForegroundProperty,selected?"Ink":"Muted");b.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
            if(selected)b.SetResourceReference(BorderBrushProperty,"Accent");else b.BorderBrush=System.Windows.Media.Brushes.Transparent;
        }
        GameGlobalRestore.Visibility=gaming?Visibility.Visible:Visibility.Collapsed;
        PageScroll.ScrollToTop();
    }
    private void OpenGameDetails(object sender,RoutedEventArgs e)
    {
        if(!GameProfilePane.IsVisible)return;
        GameAdditionalOptions.IsExpanded=true;GamePicker.BringIntoView();GamePicker.Focus();
    }
    private void StopGameFromLibrary(object sender,RoutedEventArgs e)
    {
        if(gaming && GameGlobalRestore.IsVisible && GamingButton.IsEnabled)ToggleGaming(GamingButton,e);
    }
    private void OpenCleanupHistoryView(object sender,RoutedEventArgs e)
    {
        if(!SystemCarePage.IsVisible)return;
        SelectCareRoute(32);if(CareHistoryPane.IsVisible)CareTab32.Focus();
    }
    private void OpenLocalWorkshopRoute(object sender,RoutedEventArgs e)
    {
        if(!WorkshopPage.IsVisible||sender is not Button b)return;
        switch(b.Tag){case "media":WallpaperNav.IsChecked=true;GalleryTab(AllMedia,e);break;case "widgets":WidgetsNav.IsChecked=true;break;case "themes":LooksNav.IsChecked=true;break;case "effects":EffectsNav.IsChecked=true;break;}
    }
}
