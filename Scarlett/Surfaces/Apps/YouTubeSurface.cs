using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The YouTube app: YouTube's TV site in a WebView2 over the shell, driven by the pad (<see cref="YouTubeRules.KeyFor"/>
    /// turns each button into the key the site reads, sent through DevTools so the page needs no focus). The web view keeps
    /// the app's own sign-in between runs, so a Google account linked once stays. It only goes to YouTube's and Google's
    /// sites (<see cref="YouTubeRules.Allowed"/>); a link that would open a new window opens in the same view or is dropped.
    /// View closes it.
    /// </summary>
    internal sealed class YouTubeSurface : ISurface
    {
        private readonly IShellHost _host;
        private readonly Grid _viewer;
        private WebView2? _web;
        private string? _pending;
        private bool _ready;

        public YouTubeSurface(IShellHost host, Grid viewer)
        {
            _host = host;
            _viewer = viewer;
        }

        public string Id => "youtube";
        public FrameworkElement View => _viewer;
        public string? FocusId => IsOpen ? "youtube" : null;
        public bool IsOpen { get; private set; }

        public void Activate() { }
        public void Deactivate() { }
        public void RefreshFocus() { }

        public void AddHints(List<(string Glyph, string Label)> hints) { }

        /// <summary>Opens the app on its home page, or on the search for <paramref name="search"/> when there is one.</summary>
        public void Open(string? search = null)
        {
            string target = YouTubeRules.SearchUri(search);
            if (!IsOpen)
            {
                IsOpen = true;
                _host.OpenOverlay(this);
                _viewer.IsHitTestVisible = true;
                _viewer.Opacity = 1;
            }
            _ = NavigateAsync(target);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            _viewer.Opacity = 0;
            _viewer.IsHitTestVisible = false;
            _host.CloseOverlay(this);
            // The page stops playing when the app closes: it goes blank, and starts again from Open.
            try { _web?.CoreWebView2?.Navigate("about:blank"); } catch { }
        }

        public bool HandleInput(PadButton b)
        {
            if (b == PadButton.View) { Close(); return true; }
            var key = YouTubeRules.KeyFor(b.ToString());
            if (key is { } k) _ = SendKeyAsync(k);
            return true; // the app keeps the whole pad while it is up
        }

        private async Task NavigateAsync(string uri)
        {
            try
            {
                if (_web == null) Create();
                if (!_ready) { _pending = uri; await EnsureAsync(); return; }
                _web!.CoreWebView2.Navigate(uri);
            }
            catch (Exception ex) { DebugLogger.Log($"[YouTube] open failed: {ex.GetType().Name}: {ex.Message}"); }
        }

        private void Create()
        {
            _web = new WebView2 { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            _viewer.Children.Add(_web);
        }

        private async Task EnsureAsync()
        {
            var web = _web!;
            await web.EnsureCoreWebView2Async();
            var core = web.CoreWebView2;
            core.Settings.UserAgent = YouTubeRules.TvUserAgent;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = true;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeRules.PageScript);
            core.NavigationStarting += (_, args) =>
            {
                if (!YouTubeRules.Allowed(args.Uri)) args.Cancel = true;
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (YouTubeRules.Allowed(args.Uri)) core.Navigate(args.Uri);
            };
            _ready = true;
            if (_pending != null) { core.Navigate(_pending); _pending = null; }
        }

        private async Task SendKeyAsync(YouTubeRules.Key key)
        {
            var core = _web?.CoreWebView2;
            if (core == null || !_ready) return;
            try
            {
                foreach (var json in YouTubeRules.KeyEvents(key))
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", json);
            }
            catch (Exception ex) { DebugLogger.Log($"[YouTube] key failed: {ex.GetType().Name}"); }
        }
    }
}
