using System.ComponentModel;
using Tars.Protocol;

namespace Tars.Browser;

internal static class BrowserTools
{
    private static BrowserPipeBridge? _bridge;

    public static void Attach(BrowserPipeBridge bridge) => _bridge = bridge;

    private static BrowserPipeBridge Bridge =>
        _bridge ?? throw new InvalidOperationException("BrowserPipeBridge nao inicializado.");

    [Description("Mostra o painel do browser embutido no Tars.")]
    public static Task<string> ShowAsync(CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.Show, cancellationToken: cancellationToken);

    [Description("Fecha de verdade o browser embutido (para midia e destroi o WebView2). Reabrir custa inicializar de novo.")]
    public static Task<string> HideAsync(CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.Hide, cancellationToken: cancellationToken);

    [Description("Navega o browser embutido (http/https). YouTube sem titulo escolhido: use https://www.youtube.com/results?search_query=termos (nao abra /watch direto). Mostra o painel automaticamente.")]
    public static Task<string> GotoAsync(
        [Description("URL completa, ex.: https://www.youtube.com/results?search_query=lofi")] string url,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.Goto, text: url, cancellationToken: cancellationToken);

    [Description("Le a pagina: URL, titulo, Resultados (titulos+urls numerados), Controles e texto. Em buscas YouTube, liste Resultados ao usuario e espere a escolha antes de abrir um video.")]
    public static Task<string> SnapshotAsync(CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.Snapshot, cancellationToken: cancellationToken);

    [Description("Clica em um elemento com gesto real (CDP). Passe seletor CSS, aria-label ou texto visivel (ex.: Full screen, Tela cheia).")]
    public static Task<string> ClickAsync(
        [Description("Seletor CSS, aria-label ou texto visivel do controle")] string target,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.Click, text: target, cancellationToken: cancellationToken);

    [Description("Envia uma tecla ao browser (gesto real). No YouTube: f=fullscreen, k=play/pause, m=mute, Escape=sair do fullscreen. Prefira 'f' para tela cheia do video — browser_resize so muda o portal do Tars.")]
    public static Task<string> PressKeyAsync(
        [Description("Tecla: f, k, m, Escape, Enter, Space, ou uma letra")] string key,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.PressKey, text: key, cancellationToken: cancellationToken);

    [Description("Preenche um campo de formulario. Seletor CSS do input e o valor.")]
    public static Task<string> FillAsync(
        [Description("Seletor CSS do campo")] string selector,
        [Description("Valor a preencher")] string value,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.Fill, text: selector, message: value, cancellationToken: cancellationToken);

    [Description("Retorna URL, titulo e um resumo de texto da pagina atual.")]
    public static Task<string> GetTextAsync(CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(WireBrowserAction.GetText, cancellationToken: cancellationToken);

    [Description("Redimensiona a janela/portal do browser embutido (pixels). Mostra o portal se estiver oculto.")]
    public static Task<string> ResizeAsync(
        [Description("Largura em pixels (ex.: 900)")] float width,
        [Description("Altura em pixels (ex.: 700)")] float height,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(
            WireBrowserAction.Resize,
            width: width,
            height: height,
            cancellationToken: cancellationToken);

    [Description("Rola a pagina do browser. Direcao: up/down (ou top). amount opcional em pixels.")]
    public static Task<string> ScrollAsync(
        [Description("Direcao: down ou up")] string direction = "down",
        [Description("Pixels a rolar (padrao ~600)")] float amount = 600,
        CancellationToken cancellationToken = default) =>
        Bridge.ExecuteAsync(
            WireBrowserAction.Scroll,
            text: direction,
            value: amount,
            cancellationToken: cancellationToken);
}
