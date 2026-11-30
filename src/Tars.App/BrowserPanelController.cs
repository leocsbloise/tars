using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tars.Protocol;

namespace Tars.App;

/// <summary>WebView2 portal na malha — criação lazy; posição via Canvas.Left/Top.</summary>
internal sealed class BrowserPanelController
{
    private readonly Grid _host;
    private readonly FrameworkElement _layer;
    private readonly FrameworkElement _portal;
    private readonly Button _closeButton;
    private readonly Action _onVisibilityChanged;
    private readonly Func<float, float, (float Width, float Height)> _resizeEntity;
    private WebView2? _webView;
    private bool _initialized;
    private Task? _initTask;
    private Task? _shutdownTask;
    private int _visible;
    private double _placedLeft = double.NaN;
    private double _placedTop = double.NaN;
    private double _placedW = double.NaN;
    private double _placedH = double.NaN;

    public BrowserPanelController(
        Grid host,
        FrameworkElement layer,
        FrameworkElement portal,
        Button closeButton,
        Action onVisibilityChanged,
        Func<float, float, (float Width, float Height)> resizeEntity)
    {
        _host = host;
        _layer = layer;
        _portal = portal;
        _closeButton = closeButton;
        _onVisibilityChanged = onVisibilityChanged;
        _resizeEntity = resizeEntity;
        _closeButton.Click += (_, _) => _ = ShutdownAsync();
    }

    /// <summary>Thread-safe (OnDraw / UI). Não ler DependencyObject fora da UI thread.</summary>
    public bool IsVisible => Volatile.Read(ref _visible) != 0;

    public FrameworkElement Portal => _portal;

    public void SetVisible(bool visible)
    {
        if (!visible)
        {
            _ = ShutdownAsync();
            return;
        }

        Interlocked.Exchange(ref _visible, 1);
        _layer.Visibility = Visibility.Visible;
        // WebView2 só sob Show/Goto (EnsureInitialized em ExecuteAsync), não no toggle visual.
        _onVisibilityChanged();
    }

    /// <summary>
    /// Fecha de verdade: para mídia, navega para blank e destrói o WebView2.
    /// Reabrir custa EnsureCoreWebView2 de novo — intencional.
    /// </summary>
    public Task ShutdownAsync()
    {
        _shutdownTask ??= ShutdownCoreAsync();
        return _shutdownTask;
    }

    private async Task ShutdownCoreAsync()
    {
        try
        {
            _placedLeft = double.NaN;
            _placedTop = double.NaN;
            _placedW = double.NaN;
            _placedH = double.NaN;
            Interlocked.Exchange(ref _visible, 0);
            _layer.Visibility = Visibility.Collapsed;
            _onVisibilityChanged();

            var webView = _webView;
            if (webView is null)
                return;

            try
            {
                if (webView.CoreWebView2 is not null)
                {
                    // Para vídeo/áudio antes de destruir (YouTube etc. no background).
                    try
                    {
                        await webView.ExecuteScriptAsync(
                            """
                            (() => {
                              try {
                                document.querySelectorAll('video,audio').forEach(el => {
                                  try { el.pause(); } catch (_) {}
                                  try { el.src = ''; el.removeAttribute('src'); el.load?.(); } catch (_) {}
                                });
                                if (window.speechSynthesis) speechSynthesis.cancel();
                              } catch (_) {}
                              return true;
                            })()
                            """);
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        webView.CoreWebView2.Stop();
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        webView.CoreWebView2.Navigate("about:blank");
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
            catch
            {
                // ignore
            }

            _host.Children.Clear();
            try
            {
                webView.Close();
            }
            catch
            {
                // ignore
            }

            _webView = null;
            _initialized = false;
            _initTask = null;
        }
        finally
        {
            _shutdownTask = null;
        }
    }

    /// <summary>Posiciona o portal na tela (Canvas), só se mudou de verdade.</summary>
    public void PlaceAtScreen(float left, float top, float width, float height)
    {
        if (width < 8 || height < 8)
            return;

        const double eps = 0.75;
        if (double.IsNaN(_placedW) || Math.Abs(_placedW - width) > eps)
        {
            _portal.Width = width;
            _placedW = width;
        }

        if (double.IsNaN(_placedH) || Math.Abs(_placedH - height) > eps)
        {
            _portal.Height = height;
            _placedH = height;
        }

        if (double.IsNaN(_placedLeft)
            || double.IsNaN(_placedTop)
            || Math.Abs(_placedLeft - left) > eps
            || Math.Abs(_placedTop - top) > eps)
        {
            _placedLeft = left;
            _placedTop = top;
            Canvas.SetLeft(_portal, left);
            Canvas.SetTop(_portal, top);
        }
    }

    public async Task EnsureInitializedAsync()
    {
        if (_shutdownTask is not null)
            await _shutdownTask;

        if (_initialized && _webView?.CoreWebView2 is not null)
            return;

        _initialized = false;
        _initTask ??= InitializeCoreAsync();
        try
        {
            await _initTask;
        }
        finally
        {
            if (!_initialized)
                _initTask = null;
        }
    }

    public async Task<WireMessage> ExecuteAsync(WireMessage command)
    {
        var requestId = command.RequestId ?? "";
        try
        {
            // Tools do host ligam o browser automaticamente.
            if (!BrowserSettingsStore.Load().Enabled
                && !string.Equals(command.Action, WireBrowserAction.Hide, StringComparison.OrdinalIgnoreCase))
            {
                BrowserSettingsStore.Save(new BrowserSettings { Enabled = true });
            }

            var action = command.Action ?? "";
            if (!string.Equals(action, WireBrowserAction.Hide, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(action, WireBrowserAction.Resize, StringComparison.OrdinalIgnoreCase))
            {
                await EnsureInitializedAsync();
            }

            return action switch
            {
                WireBrowserAction.Show => Show(requestId),
                WireBrowserAction.Hide => await HideAsync(requestId),
                WireBrowserAction.Resize => Resize(requestId, command.Width, command.Height, command.Text, command.Message),
                WireBrowserAction.Goto => await GotoAsync(requestId, command.Text),
                WireBrowserAction.Snapshot => await SnapshotAsync(requestId),
                WireBrowserAction.GetText => await SnapshotAsync(requestId),
                WireBrowserAction.Click => await ClickAsync(requestId, command.Text),
                WireBrowserAction.Fill => await FillAsync(requestId, command.Text, command.Message),
                WireBrowserAction.Scroll => await ScrollAsync(requestId, command.Text, command.Value),
                WireBrowserAction.PressKey => await PressKeyAsync(requestId, command.Text),
                _ => Fail(requestId, $"Acao de browser desconhecida: {action}")
            };
        }
        catch (Exception ex)
        {
            return Fail(requestId, ex.Message);
        }
    }

    private async Task InitializeCoreAsync()
    {
        if (_webView is null)
        {
            _webView = new WebView2();
            _host.Children.Clear();
            _host.Children.Add(_webView);
        }

        var userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tars",
            "WebView2");
        Directory.CreateDirectory(userData);

        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", userData);
        await _webView.EnsureCoreWebView2Async();
        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _initialized = true;
    }

    private WireMessage Show(string requestId)
    {
        SetVisible(true);
        return Ok(requestId, "Browser visivel.");
    }

    private async Task<WireMessage> HideAsync(string requestId)
    {
        await ShutdownAsync();
        return Ok(requestId, "Browser fechado (WebView destruido).");
    }

    private WireMessage Resize(string requestId, float? width, float? height, string? text, string? message)
    {
        var w = width ?? (float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var tw) ? tw : 0f);
        var h = height ?? (float.TryParse(message, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var th) ? th : 0f);
        if (w < 80 || h < 80)
            return Fail(requestId, "Informe width e height (minimo 80).");

        SetVisible(true);
        var applied = _resizeEntity(w, h);
        _onVisibilityChanged();
        return Ok(requestId, $"Portal redimensionado para {applied.Width:0}x{applied.Height:0}.");
    }

    private async Task<WireMessage> ScrollAsync(string requestId, string? direction, float? amount)
    {
        SetVisible(true);
        await EnsureInitializedAsync();
        var dir = (direction ?? "down").Trim().ToLowerInvariant();
        var delta = amount is > 0 ? amount.Value : 600f;
        if (dir is "up" or "esquerda" or "left" or "top")
            delta = -Math.Abs(delta);
        else
            delta = Math.Abs(delta);

        var script =
            $$"""
            (() => {
              const dy = {{delta.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
              window.scrollBy({ top: dy, left: 0, behavior: 'instant' });
              return JSON.stringify({ ok: true, y: window.scrollY || 0 });
            })()
            """;

        var raw = await WebView.ExecuteScriptAsync(script);
        var json = UnquoteJson(raw);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{\"ok\":false}" : json);
        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean())
        {
            var y = doc.RootElement.TryGetProperty("y", out var yEl) ? yEl.GetDouble() : 0;
            return Ok(requestId, $"Scroll ok (y={y:0}).");
        }

        return Fail(requestId, "Scroll falhou.");
    }

    private WebView2 WebView =>
        _webView ?? throw new InvalidOperationException("WebView2 nao inicializado.");

    private async Task<WireMessage> GotoAsync(string requestId, string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return Fail(requestId, "URL vazia.");

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Fail(requestId, "URL invalida. Use http:// ou https://");
        }

        SetVisible(true);
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void Handler(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
        {
            WebView.CoreWebView2.NavigationCompleted -= Handler;
            if (e.IsSuccess)
                tcs.TrySetResult();
            else
                tcs.TrySetException(new InvalidOperationException($"Navegacao falhou ({e.WebErrorStatus})."));
        }

        WebView.CoreWebView2.NavigationCompleted += Handler;
        WebView.CoreWebView2.Navigate(uri.ToString());

        try
        {
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            WebView.CoreWebView2.NavigationCompleted -= Handler;
            return Fail(requestId, "Timeout na navegacao.");
        }

        var title = WebView.CoreWebView2.DocumentTitle;
        var current = WebView.CoreWebView2.Source;
        return Ok(requestId, $"Navegou para {current} (titulo: {title}).");
    }

    private async Task<WireMessage> SnapshotAsync(string requestId)
    {
        SetVisible(true);
        const string script =
            """
            (() => {
              const clean = (s) => ((s || '') + '').replace(/\s+/g, ' ').trim();
              const labelOf = (n) => clean(n.getAttribute('aria-label') || n.title || n.innerText || n.value || n.getAttribute('data-title') || '').slice(0, 100);

              const results = [];
              const seen = new Set();
              const pushResult = (title, href) => {
                title = clean(title).slice(0, 120);
                href = clean(href);
                if (!title || title.length < 3) return;
                if (!href) return;
                try {
                  const u = new URL(href, location.href);
                  href = u.href;
                } catch (_) { return; }
                const key = title.toLowerCase() + '|' + href;
                if (seen.has(key)) return;
                seen.add(key);
                results.push({ title, url: href });
              };

              // YouTube search / home shelves
              document.querySelectorAll('a#video-title, a#video-title-link, ytd-video-renderer a#video-title').forEach(a => {
                pushResult(a.getAttribute('title') || a.textContent, a.href);
              });
              if (results.length < 3) {
                document.querySelectorAll('a[href*="/watch?v="]').forEach(a => {
                  const t = a.getAttribute('title') || a.getAttribute('aria-label') || a.textContent;
                  pushResult(t, a.href);
                });
              }
              // Generic search-ish links (DuckDuckGo/Google-like)
              if (results.length < 3) {
                document.querySelectorAll('a[href^="http"]').forEach(a => {
                  if (results.length >= 12) return;
                  const t = clean(a.textContent);
                  if (t.length < 12 || t.length > 140) return;
                  if (/^(https?:|www\.|http)/i.test(t)) return;
                  pushResult(t, a.href);
                });
              }

              const nodes = Array.from(document.querySelectorAll(
                'a,button,input,summary,[role="button"],[role="link"],.ytp-button,[aria-label]'
              )).slice(0, 80);
              const controls = [];
              for (const n of nodes) {
                const label = labelOf(n);
                if (!label) continue;
                controls.push({ tag: n.tagName, label, role: n.getAttribute('role') || '' });
                if (controls.length >= 40) break;
              }
              const text = document.body ? (document.body.innerText || '') : '';
              return JSON.stringify({
                title: document.title || '',
                url: location.href || '',
                results: results.slice(0, 12),
                controls,
                text: text.slice(0, 6000)
              });
            })()
            """;

        var raw = await WebView.ExecuteScriptAsync(script);
        var json = UnquoteJson(raw);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = doc.RootElement;
        var title = root.TryGetProperty("title", out var t) ? t.GetString() : "";
        var url = root.TryGetProperty("url", out var u) ? u.GetString() : WebView.CoreWebView2?.Source;
        var text = root.TryGetProperty("text", out var x) ? x.GetString() : "";
        var sb = new System.Text.StringBuilder();
        if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
        {
            sb.AppendLine("Resultados:");
            var i = 1;
            foreach (var item in results.EnumerateArray())
            {
                var rt = item.TryGetProperty("title", out var rtEl) ? rtEl.GetString() : "";
                var ru = item.TryGetProperty("url", out var ruEl) ? ruEl.GetString() : "";
                if (string.IsNullOrWhiteSpace(rt))
                    continue;
                sb.AppendLine($"{i}. {rt}");
                if (!string.IsNullOrWhiteSpace(ru))
                    sb.AppendLine($"   {ru}");
                i++;
            }
        }

        if (root.TryGetProperty("controls", out var c) && c.ValueKind == JsonValueKind.Array)
        {
            sb.AppendLine("Controles:");
            foreach (var item in c.EnumerateArray())
            {
                var label = item.TryGetProperty("label", out var l) ? l.GetString() : "";
                if (string.IsNullOrWhiteSpace(label))
                    continue;
                sb.AppendLine($"- {label}");
            }
        }

        return Ok(requestId, $"URL: {url}\nTitulo: {title}\n{sb}---\n{text}");
    }

    private async Task<WireMessage> ClickAsync(string requestId, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return Fail(requestId, "Alvo de click vazio.");

        SetVisible(true);
        await EnsureInitializedAsync();
        var escaped = JsonSerializer.Serialize(target.Trim());
        // Localiza o alvo, scrollIntoView, devolve centro em coords de viewport (para CDP).
        var script =
            $$"""
            (() => {
              const target = {{escaped}};
              const needle = target.toLowerCase();
              const labelOf = (n) => ((n.getAttribute('aria-label') || n.title || n.innerText || n.value || n.getAttribute('data-title') || '') + '')
                .replace(/\s+/g, ' ').trim();
              let el = null;
              try { el = document.querySelector(target); } catch (_) {}
              if (!el) {
                const nodes = Array.from(document.querySelectorAll(
                  'a,button,input,summary,[role="button"],[role="link"],.ytp-button,[aria-label],video'
                ));
                el = nodes.find(n => labelOf(n).toLowerCase().includes(needle))
                  || nodes.find(n => (n.id || '').toLowerCase() === needle);
              }
              if (!el) return JSON.stringify({ ok: false, error: 'Elemento nao encontrado: ' + target });
              el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
              const r = el.getBoundingClientRect();
              if (r.width < 1 || r.height < 1)
                return JSON.stringify({ ok: false, error: 'Elemento sem area clicavel' });
              return JSON.stringify({
                ok: true,
                tag: el.tagName,
                label: labelOf(el).slice(0, 80),
                x: r.left + r.width / 2,
                y: r.top + r.height / 2
              });
            })()
            """;

        var raw = await WebView.ExecuteScriptAsync(script);
        var json = UnquoteJson(raw);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{\"ok\":false}" : json);
        if (!doc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "Click falhou.";
            return Fail(requestId, err ?? "Click falhou.");
        }

        var x = doc.RootElement.GetProperty("x").GetDouble();
        var y = doc.RootElement.GetProperty("y").GetDouble();
        var label = doc.RootElement.TryGetProperty("label", out var lb) ? lb.GetString() : "";

        // Clique real via CDP (gesto confiavel) — necessario p/ fullscreen HTML5 / YouTube.
        await DispatchMouseClickAsync(x, y);
        return Ok(requestId, string.IsNullOrWhiteSpace(label) ? "Click ok (CDP)." : $"Click ok: {label}");
    }

    private async Task DispatchMouseClickAsync(double x, double y)
    {
        var core = WebView.CoreWebView2;
        var move = JsonSerializer.Serialize(new
        {
            type = "mouseMoved",
            x,
            y
        });
        var down = JsonSerializer.Serialize(new
        {
            type = "mousePressed",
            x,
            y,
            button = "left",
            buttons = 1,
            clickCount = 1
        });
        var up = JsonSerializer.Serialize(new
        {
            type = "mouseReleased",
            x,
            y,
            button = "left",
            buttons = 0,
            clickCount = 1
        });

        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", move);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", down);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", up);
    }

    private async Task<WireMessage> PressKeyAsync(string requestId, string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return Fail(requestId, "Tecla vazia.");

        SetVisible(true);
        await EnsureInitializedAsync();

        var k = key.Trim();
        // Atalhos comuns: f = fullscreen no YouTube; k = play/pause; m = mute; Esc = sair fullscreen.
        var (code, keyCode, text) = NormalizeKey(k);
        var core = WebView.CoreWebView2;
        var textJson = JsonSerializer.Serialize(text.Length == 1 ? text : "");
        var keyJson = JsonSerializer.Serialize(text);
        var codeJson = JsonSerializer.Serialize(code);

        var down =
            $$"""{"type":"keyDown","windowsVirtualKeyCode":{{keyCode}},"nativeVirtualKeyCode":{{keyCode}},"code":{{codeJson}},"key":{{keyJson}},"text":{{textJson}},"unmodifiedText":{{textJson}}}""";
        var up =
            $$"""{"type":"keyUp","windowsVirtualKeyCode":{{keyCode}},"nativeVirtualKeyCode":{{keyCode}},"code":{{codeJson}},"key":{{keyJson}}}""";

        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", down);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", up);
        return Ok(requestId, $"Tecla '{k}' enviada.");
    }

    private static (string Code, int KeyCode, string Text) NormalizeKey(string key)
    {
        if (key.Equals("esc", StringComparison.OrdinalIgnoreCase)
            || key.Equals("escape", StringComparison.OrdinalIgnoreCase))
            return ("Escape", 27, "Escape");
        if (key.Equals("enter", StringComparison.OrdinalIgnoreCase)
            || key.Equals("return", StringComparison.OrdinalIgnoreCase))
            return ("Enter", 13, "Enter");
        if (key.Equals("space", StringComparison.OrdinalIgnoreCase))
            return ("Space", 32, " ");
        if (key.Length == 1)
        {
            var ch = key[0];
            var upper = char.ToUpperInvariant(ch);
            if (upper is >= 'A' and <= 'Z')
                return ($"Key{upper}", upper, char.ToLowerInvariant(ch).ToString());
            if (ch is >= '0' and <= '9')
                return ($"Digit{ch}", ch, ch.ToString());
        }

        return ("Key" + key.ToUpperInvariant(), 0, key);
    }

    private async Task<WireMessage> FillAsync(string requestId, string? selector, string? value)
    {
        if (string.IsNullOrWhiteSpace(selector))
            return Fail(requestId, "Seletor vazio.");

        SetVisible(true);
        var sel = JsonSerializer.Serialize(selector.Trim());
        var val = JsonSerializer.Serialize(value ?? "");
        var script =
            $$"""
            (() => {
              const selector = {{sel}};
              const value = {{val}};
              let el = null;
              try { el = document.querySelector(selector); } catch (_) {}
              if (!el) return JSON.stringify({ ok: false, error: 'Campo nao encontrado' });
              el.focus();
              el.value = value;
              el.dispatchEvent(new Event('input', { bubbles: true }));
              el.dispatchEvent(new Event('change', { bubbles: true }));
              return JSON.stringify({ ok: true });
            })()
            """;

        var raw = await WebView.ExecuteScriptAsync(script);
        var json = UnquoteJson(raw);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{\"ok\":false}" : json);
        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean())
            return Ok(requestId, "Campo preenchido.");
        var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "Fill falhou.";
        return Fail(requestId, err ?? "Fill falhou.");
    }

    private static string UnquoteJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "null")
            return "{}";
        try
        {
            return JsonSerializer.Deserialize<string>(raw) ?? raw;
        }
        catch
        {
            return raw;
        }
    }

    private static WireMessage Ok(string requestId, string message) => new()
    {
        Type = WireMessageType.BrowserResult,
        RequestId = requestId,
        Ok = true,
        Message = message
    };

    private static WireMessage Fail(string requestId, string message) => new()
    {
        Type = WireMessageType.BrowserResult,
        RequestId = requestId,
        Ok = false,
        Message = message
    };
}
