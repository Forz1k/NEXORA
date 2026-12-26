namespace Nexora.Connect;

/// <summary>Trusted constants only; never inject any address, device input, certificate name or other untrusted text.</summary>
internal static class ConnectPage
{
    internal static string Render(string template,bool privateLan)
    {
        var replacements=new (string token,string value)[]{
            ("{{CONNECT_MODE}}",privateLan?"HTTPS · частная сеть":"HTTPS · локально"),
            ("{{CONNECT_LEAD}}",privateLan?
                "Экспериментальный пульт в выбранной частной подсети. Доступ — только после подтверждения владельца. Не игнорируй предупреждения сертификата.":
                "Этот пульт работает на компьютере. Подключение с телефона по Wi-Fi пока недоступно."),
            ("{{CONNECT_FIGCAP}}",privateLan?"Пульт в подсети":"Локальная сессия"),
            ("{{CONNECT_CHANNEL}}",privateLan?"HTTPS / Private LAN":"HTTPS / Loopback")
        };
        foreach(var (token,value) in replacements){
            int i=template.IndexOf(token,StringComparison.Ordinal);
            if(i<0||template.IndexOf(token,i+token.Length,StringComparison.Ordinal)>=0)
                throw new InvalidOperationException("Connect page mode placeholder invalid");
            template=template.Replace(token,value,StringComparison.Ordinal);
        }
        return template;
    }
}
