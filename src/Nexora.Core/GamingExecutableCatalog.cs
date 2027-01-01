namespace Nexora.Core;

/// <summary>Negative catalog, not proof that an arbitrary executable is a game. Positive activation still
/// requires a user-confirmed exact image plus the existing same-user, same-session generation checks.</summary>
internal static class GamingExecutableCatalog
{
    private static readonly HashSet<string> Infrastructure = new(StringComparer.OrdinalIgnoreCase) {
        "steam.exe","steamwebhelper.exe","steamservice.exe","gameoverlayui.exe","steamerrorreporter.exe",
        "epicgameslauncher.exe","epicwebhelper.exe","epiconlineservices.exe","eosoverlayrenderer-win64-shipping.exe",
        "riotclientservices.exe","riotclientux.exe","riotclientuxrender.exe","riotclientcrashhandler.exe",
        "valorant.exe","vgc.exe","vgtray.exe","vgm.exe","easyanticheat.exe","easyanticheat_eos.exe",
        "start_protected_game.exe","beservice.exe","beservice_x64.exe","battle.net.exe","galaxyclient.exe",
        "galaxyclient helper.exe","galaxyclienthelper.exe","galaxycommunication.exe","galaxyclientservice.exe",
        "xboxpcapp.exe","gamingservices.exe","gamingservicesnet.exe","gamelaunchhelper.exe","gamebar.exe",
        "eadesktop.exe","ealauncher.exe","eabackgroundservice.exe","eacefsubprocess.exe","ealink.exe",
        "ubisoftconnect.exe","ubisoftgamelauncher.exe","upc.exe","uplaywebcore.exe","uplay.exe",
        "crashreportclient.exe","crashpad_handler.exe","launcher.exe","setup.exe","install.exe","uninstall.exe","unins000.exe"
    };
    internal static bool IsInfrastructure(string path)=>Infrastructure.Contains(path.Split('\\','/')[^1]);
}
