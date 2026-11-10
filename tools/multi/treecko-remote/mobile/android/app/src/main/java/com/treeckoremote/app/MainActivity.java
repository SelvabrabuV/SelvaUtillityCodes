package com.treeckoremote.app;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.net.Uri;
import android.net.http.SslError;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.webkit.PermissionRequest;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.SslErrorHandler;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.window.OnBackInvokedDispatcher;

import java.util.Locale;

/**
 * Android shell for the Treecko Remote phone app.
 *
 * The phone UI is the same web app the Windows agent serves (pairing, viewer, keyboard, AI).
 * This activity asks once for the PC's Tailscale address, then shows that page full screen in a
 * WebView. Device keys stay in the WebView's IndexedDB as non-extractable WebCrypto keys, exactly
 * as in the browser. Navigation is locked to the PC's origin; other links open in the browser.
 */
public class MainActivity extends Activity {
    private static final String PREFS = "treecko-remote";
    private static final String KEY_URL = "pcUrl";
    private static final int BG = 0xFF0F1115;
    private static final int FG = 0xFFE6E8EE;
    private static final int MUTED = 0xFF9AA0AA;
    private static final int ACCENT = 0xFF3FB950;
    private static final int ERROR = 0xFFF85149;

    private FrameLayout root;
    private WebView web;
    private View overlay;
    private String origin;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        root = new FrameLayout(this);
        root.setBackgroundColor(BG);
        setContentView(root);
        applyInsets();

        if (BuildConfig.DEBUG) WebView.setWebContentsDebuggingEnabled(true);

        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                    OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::handleBack);
        }

        String saved = prefs().getString(KEY_URL, null);
        if (saved != null) openPc(saved);
        else showSetup(null);
    }

    // ---- Layout: draw edge to edge and pad for the status bar, navigation bar, cutout, and keyboard.

    private void applyInsets() {
        if (Build.VERSION.SDK_INT < 30) return; // older Android resizes the window for us (adjustResize)
        getWindow().setDecorFitsSystemWindows(false);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            Insets i = insets.getInsets(WindowInsets.Type.systemBars()
                    | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
            v.setPadding(i.left, i.top, i.right, i.bottom);
            return WindowInsets.CONSUMED;
        });
    }

    // ---- First run and "Change PC".

    private void showSetup(String error) {
        hideOverlay();
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(BG);
        scroll.setFillViewport(true);
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER_VERTICAL);
        scroll.addView(box);

        box.addView(text("Treecko Remote", 26, FG, true));
        box.addView(space(8));
        box.addView(text("Enter your PC's Tailscale address. Find it in the tray icon's Diagnostics "
                + "window on the PC, or run \"tailscale serve status\" there.", 15, MUTED, false));
        box.addView(space(20));

        EditText input = new EditText(this);
        input.setSingleLine(true);
        input.setHint("https://my-pc.tail1234.ts.net");
        input.setHintTextColor(0xFF5C626C);
        input.setTextColor(FG);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        input.setImeOptions(EditorInfo.IME_ACTION_GO);
        String saved = prefs().getString(KEY_URL, null);
        if (saved != null) input.setText(saved);
        box.addView(input, matchWidth());

        TextView err = text(error == null ? "" : error, 14, ERROR, false);
        err.setVisibility(error == null ? View.GONE : View.VISIBLE);
        box.addView(err);
        box.addView(space(16));

        Button connect = button("Connect", true);
        Runnable go = () -> {
            String url = normalize(input.getText().toString());
            if (url == null) {
                err.setText("Use the https:// address of your PC, for example https://my-pc.tail1234.ts.net");
                err.setVisibility(View.VISIBLE);
                return;
            }
            prefs().edit().putString(KEY_URL, url).apply();
            openPc(url);
        };
        connect.setOnClickListener(v -> go.run());
        input.setOnEditorActionListener((v, actionId, event) -> {
            if (actionId == EditorInfo.IME_ACTION_GO
                    || (event != null && event.getKeyCode() == KeyEvent.KEYCODE_ENTER)) {
                go.run();
                return true;
            }
            return false;
        });
        box.addView(connect, matchWidth());

        if (web != null) {
            box.addView(space(8));
            Button cancel = button("Cancel", false);
            cancel.setOnClickListener(v -> hideOverlay());
            box.addView(cancel, matchWidth());
        }

        box.addView(space(24));
        box.addView(text("You need the Tailscale app on this phone, signed in to the same tailnet as "
                + "the PC, and the Treecko Remote agent running on the PC.", 13, MUTED, false));

        showOverlay(scroll);
    }

    /** Accepts "my-pc.tail1234.ts.net" or a full URL; returns "https://host[:port]/" or null. */
    static String normalize(String raw) {
        String s = raw == null ? "" : raw.trim();
        if (s.isEmpty()) return null;
        if (!s.contains("://")) s = "https://" + s;
        Uri u = Uri.parse(s);
        String scheme = u.getScheme() == null ? "" : u.getScheme().toLowerCase(Locale.ROOT);
        String host = u.getHost() == null ? "" : u.getHost().toLowerCase(Locale.ROOT);
        if (host.isEmpty()) return null;
        boolean local = host.equals("localhost") || host.equals("127.0.0.1");
        // The web app needs a secure context (WebCrypto keys): HTTPS, or localhost for development.
        if (!scheme.equals("https") && !(scheme.equals("http") && local)) return null;
        int port = u.getPort();
        return scheme + "://" + host + (port > 0 ? ":" + port : "") + "/";
    }

    // ---- The remote-control page.

    /** The web app is built for ES2022 and uses WebCodecs, which need Chromium 94 or newer. */
    static final int MIN_WEBVIEW_MAJOR = 94;

    /** Major version of the installed Android System WebView, or -1 if unknown. */
    private static int webViewMajor() {
        android.content.pm.PackageInfo p = WebView.getCurrentWebViewPackage();
        if (p == null || p.versionName == null) return -1;
        try {
            return Integer.parseInt(p.versionName.split("\\.")[0]);
        } catch (NumberFormatException e) {
            return -1;
        }
    }

    private boolean showUpdateWebViewIfNeeded() {
        int major = webViewMajor();
        if (major < 0 || major >= MIN_WEBVIEW_MAJOR) return false;
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER);
        box.setBackgroundColor(BG);
        box.addView(text("Update Android System WebView", 22, FG, true));
        box.addView(space(8));
        box.addView(text("This phone's WebView is version " + major + ". Treecko Remote needs version "
                + MIN_WEBVIEW_MAJOR + " or newer. Update \"Android System WebView\" and Chrome in the "
                + "Play Store, then open the app again.", 15, MUTED, false));
        box.addView(space(20));
        Button store = button("Open Play Store", true);
        store.setOnClickListener(v -> {
            try {
                startActivity(new Intent(Intent.ACTION_VIEW,
                        Uri.parse("market://details?id=com.google.android.webview")));
            } catch (Exception e) {
                startActivity(new Intent(Intent.ACTION_VIEW,
                        Uri.parse("https://play.google.com/store/apps/details?id=com.google.android.webview")));
            }
        });
        box.addView(store, matchWidth());
        showOverlay(box);
        return true;
    }

    @SuppressLint("SetJavaScriptEnabled")
    private void openPc(String url) {
        if (showUpdateWebViewIfNeeded()) return;
        hideOverlay();
        Uri u = Uri.parse(url);
        origin = u.getScheme() + "://" + u.getAuthority();
        if (web == null) {
            web = new WebView(this);
            web.setBackgroundColor(BG);
            WebSettings s = web.getSettings();
            s.setJavaScriptEnabled(true);
            s.setDomStorageEnabled(true);
            s.setMediaPlaybackRequiresUserGesture(false);
            s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
            s.setAllowFileAccess(false);
            s.setAllowContentAccess(false);
            s.setSupportZoom(false); // the app has its own pinch-zoom on the remote screen
            s.setBuiltInZoomControls(false);
            s.setTextZoom(100);
            s.setUserAgentString(s.getUserAgentString() + " TreeckoRemoteAndroid/" + BuildConfig.VERSION_NAME);
            web.setWebViewClient(new Client());
            web.setWebChromeClient(new WebChromeClient() {
                @Override
                public void onPermissionRequest(PermissionRequest request) {
                    request.deny(); // the app only receives video; it never needs the camera or microphone
                }
            });
            root.addView(web, 0, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        }
        web.loadUrl(url);
    }

    private boolean sameOrigin(Uri u) {
        return origin != null && origin.equalsIgnoreCase(u.getScheme() + "://" + u.getAuthority());
    }

    private final class Client extends WebViewClient {
        @Override
        public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
            Uri u = request.getUrl();
            if (sameOrigin(u)) return false;
            try {
                startActivity(new Intent(Intent.ACTION_VIEW, u));
            } catch (Exception ignored) {
                // no app can open it
            }
            return true;
        }

        @Override
        public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
            if (request.isForMainFrame()) showError("Cannot reach the PC (" + error.getDescription() + ").");
        }

        @Override
        public void onReceivedHttpError(WebView view, WebResourceRequest request, WebResourceResponse response) {
            if (request.isForMainFrame() && response.getStatusCode() >= 500) {
                showError("The PC answered with error " + response.getStatusCode()
                        + ". Is the Treecko Remote agent running?");
            }
        }

        @SuppressLint("WebViewClientOnReceivedSslError")
        @Override
        public void onReceivedSslError(WebView view, SslErrorHandler handler, SslError error) {
            handler.cancel(); // never accept a bad certificate
            showError("The PC's HTTPS certificate is not valid. Use the https://…ts.net address from Tailscale Serve.");
        }

        @Override
        public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
            // Recover instead of crashing the app; the web app reconnects on load.
            root.removeView(web);
            web.destroy();
            web = null;
            String saved = prefs().getString(KEY_URL, null);
            if (saved != null) openPc(saved);
            else showSetup(null);
            return true;
        }
    }

    private void showError(String message) {
        LinearLayout box = column();
        box.setGravity(Gravity.CENTER);
        box.setBackgroundColor(BG);
        box.addView(text("Cannot connect", 22, FG, true));
        box.addView(space(8));
        box.addView(text(message, 15, MUTED, false));
        box.addView(space(8));
        box.addView(text("Check that Tailscale is on, on this phone and on the PC, and that the agent is running "
                + "(start.bat on the PC).", 14, MUTED, false));
        box.addView(space(20));
        Button retry = button("Retry", true);
        retry.setOnClickListener(v -> {
            hideOverlay();
            if (web != null) web.reload();
        });
        box.addView(retry, matchWidth());
        box.addView(space(8));
        Button change = button("Change PC", false);
        change.setOnClickListener(v -> showSetup(null));
        box.addView(change, matchWidth());
        showOverlay(box);
    }

    // ---- Back: leave the setup screen, go back in the page, or ask what to do.

    private void handleBack() {
        if (overlay != null && web != null) {
            hideOverlay();
        } else if (web != null && web.canGoBack()) {
            web.goBack();
        } else if (web != null) {
            new AlertDialog.Builder(this)
                    .setTitle("Treecko Remote")
                    .setItems(new CharSequence[]{"Change PC", "Exit"}, (d, which) -> {
                        if (which == 0) showSetup(null);
                        else finish();
                    })
                    .setNegativeButton("Cancel", null)
                    .show();
        } else {
            finish();
        }
    }

    @SuppressWarnings("deprecation")
    @Override
    public void onBackPressed() {
        handleBack(); // Android 12 and older; newer versions use the OnBackInvokedCallback
    }

    @Override
    protected void onPause() {
        super.onPause();
        if (web != null) web.onPause();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (web != null) web.onResume();
    }

    @Override
    protected void onDestroy() {
        if (web != null) {
            root.removeView(web);
            web.destroy();
            web = null;
        }
        super.onDestroy();
    }

    // ---- Small view helpers (no AndroidX needed).

    private SharedPreferences prefs() {
        return getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    private void showOverlay(View v) {
        hideOverlay();
        overlay = v;
        root.addView(v, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
    }

    private void hideOverlay() {
        if (overlay != null) {
            root.removeView(overlay);
            overlay = null;
        }
    }

    private int dp(int v) {
        return Math.round(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics()));
    }

    private LinearLayout column() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(24), dp(24), dp(24), dp(24));
        return l;
    }

    private TextView text(String s, int sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    private Button button(String label, boolean primary) {
        Button b = new Button(this);
        b.setText(label);
        b.setAllCaps(false);
        b.setTextColor(primary ? Color.BLACK : FG);
        b.setBackgroundTintList(android.content.res.ColorStateList.valueOf(primary ? ACCENT : 0xFF272B33));
        return b;
    }

    private View space(int heightDp) {
        View v = new View(this);
        v.setLayoutParams(new LinearLayout.LayoutParams(1, dp(heightDp)));
        return v;
    }

    private static LinearLayout.LayoutParams matchWidth() {
        return new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
    }
}
